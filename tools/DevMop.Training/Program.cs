using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Discovery;
using DevMop.Infrastructure.Intelligence;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Trainers;
using Microsoft.ML.Trainers.FastTree;
using Microsoft.ML.Trainers.LightGbm;
using Microsoft.ML.Transforms;
using Microsoft.ML.Transforms.Text;

return await TrainingCommand.RunAsync(args);

internal static class TrainingCommand
{
    private const int Seed = 24601;
    private const float MinimumScore = .70f;
    private const float MinimumMargin = .15f;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args is ["label", var dataset, var labels, var labeled])
            {
                var source = Read<FolderSample>(dataset);
                var corrections = Read<LabelEntry>(labels).ToDictionary(item => item.SampleId, StringComparer.Ordinal);
                if (corrections.Values.Any(item => !Enum.IsDefined(item.Label) || item.Provenance is not ("humanVerified" or "syntheticFixture")) ||
                    corrections.Values.Any(item => item.GroupId is not null && !Guid.TryParseExact(item.GroupId, "N", out _)) ||
                    corrections.Keys.Except(source.Select(item => item.SampleId)).Any())
                    throw new InvalidDataException("Labels must reference dataset samples and specify accepted provenance.");
                using var output = new StreamWriter(new FileStream(labeled, FileMode.CreateNew));
                foreach (var row in source)
                    output.WriteLine(JsonSerializer.Serialize(corrections.TryGetValue(row.SampleId, out var label)
                        ? row with { Label = label.Label, Provenance = label.Provenance, GroupId = label.GroupId ?? row.GroupId,
                            LabelVerification = label.Provenance == "humanVerified" ? "verified" : "fixtureExpectation" } : row, Json));
                return 0;
            }
            if (args is ["train", var trainPath, var holdoutPath, var outputFolder])
            {
                await TrainAsync(Read<FolderSample>(trainPath), Read<FolderSample>(holdoutPath), outputFolder);
                return 0;
            }
            Console.Error.WriteLine("Usage: label DATASET LABELS OUTPUT | train TRAIN_DATASET HOLDOUT_DATASET NEW_OUTPUT_DIRECTORY");
            return 2;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException or
            IOException or UnauthorizedAccessException or JsonException or DllNotFoundException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static async Task TrainAsync(FolderSample[] trainingRows, FolderSample[] holdoutRows, string output)
    {
        Validate(trainingRows);
        Validate(holdoutRows);
        if (trainingRows.Select(row => row.GroupId).Intersect(holdoutRows.Select(row => row.GroupId), StringComparer.Ordinal).Any() ||
            trainingRows.Select(row => row.SampleId).Intersect(holdoutRows.Select(row => row.SampleId), StringComparer.Ordinal).Any())
            throw new InvalidDataException("Training and holdout group IDs and sample IDs must be disjoint.");
        var training = trainingRows.Where(IsVerified).OrderBy(row => row.Label)
            .ThenBy(row => string.Join(',', row.Features.Select(value => value.ToString("R", CultureInfo.InvariantCulture))), StringComparer.Ordinal).ToArray();
        var holdout = holdoutRows.Where(IsVerified).ToArray();
        if (training.Select(row => row.Label).Distinct().Count() < 2 || holdout.Length == 0 ||
            holdout.Any(row => !training.Any(item => item.Label == row.Label)) ||
            training.Select(row => row.DatasetVersion).Concat(holdout.Select(row => row.DatasetVersion)).Distinct().Count() != 1)
            throw new InvalidDataException("Use one dataset version and provide labeled training and holdout classes.");
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Choose a new report directory.");
        Directory.CreateDirectory(output);

        var ml = new MLContext(Seed);
        var shape = SchemaDefinition.Create(typeof(TrainingRow));
        shape[nameof(TrainingRow.Features)].ColumnType = new VectorDataViewType(NumberDataViewType.Single, FolderFeatureSchema.Names.Length);
        var trainData = ml.Data.LoadFromEnumerable(training.Select(TrainingRow.From), shape);
        var testData = ml.Data.LoadFromEnumerable(holdout.Select(TrainingRow.From), shape);
        var labelTransform = ml.Transforms.Conversion.MapValueToKey("LabelKey", nameof(TrainingRow.Label),
            keyOrdinality: ValueToKeyMappingEstimator.KeyOrdinality.ByValue).Fit(trainData);
        var train = labelTransform.Transform(trainData);
        var test = labelTransform.Transform(testData);
        VBuffer<ReadOnlyMemory<char>> keyNames = default;
        train.Schema["LabelKey"].Annotations.GetValue("KeyValues", ref keyNames);
        var labels = keyNames.DenseValues().Select(name => Enum.Parse<FolderClassification>(name.Span)).ToArray();

        var reports = new List<object>
        {
            EvaluateLegacy(holdout),
            Evaluate("deterministic-v2", holdout, holdout.Select(row => new Prediction(row.Baseline, null)).ToArray())
        };
        var logistic = ml.MulticlassClassification.Trainers.SdcaMaximumEntropy(new SdcaMaximumEntropyMulticlassTrainer.Options
        {
            LabelColumnName = "LabelKey", MaximumNumberOfIterations = 100, NumberOfThreads = 1
        }).Fit(train);
        var logisticReport = EvaluateModel("sdca-maximum-entropy", logistic);
        reports.Add(logisticReport);
        var textFeatures = ml.Transforms.Text.FeaturizeText("AllowlistedTrigrams", new TextFeaturizingEstimator.Options
        {
            WordFeatureExtractor = null,
            CharFeatureExtractor = new WordBagEstimator.Options
            {
                NgramLength = 3, UseAllLengths = false, Weighting = NgramExtractingEstimator.WeightingCriteria.TfIdf
            }
        }, nameof(TrainingRow.AllowlistedTokens))
            .Append(ml.Transforms.Concatenate("WithTrigrams", nameof(TrainingRow.Features), "AllowlistedTrigrams"))
            .Append(ml.MulticlassClassification.Trainers.SdcaMaximumEntropy(new SdcaMaximumEntropyMulticlassTrainer.Options
            {
                LabelColumnName = "LabelKey", FeatureColumnName = "WithTrigrams", MaximumNumberOfIterations = 100, NumberOfThreads = 1
            })).Fit(train);
        reports.Add(EvaluateModel("sdca-with-allowlisted-character-tfidf", textFeatures));
        var forest = ml.MulticlassClassification.Trainers.OneVersusAll(ml.BinaryClassification.Trainers.FastForest(
            new FastForestBinaryTrainer.Options
            {
                LabelColumnName = "LabelKey", NumberOfTrees = 100, NumberOfLeaves = 12,
                MinimumExampleCountPerLeaf = 2, NumberOfThreads = 1
            }), labelColumnName: "LabelKey").Fit(train);
        reports.Add(EvaluateModel("fastforest-ova", forest));
        var light = ml.MulticlassClassification.Trainers.LightGbm(new LightGbmMulticlassTrainer.Options
        {
            LabelColumnName = "LabelKey", NumberOfIterations = 100, NumberOfLeaves = 12,
            MinimumExampleCountPerLeaf = 2, NumberOfThreads = 1
        }).Fit(train);
        reports.Add(EvaluateModel("lightgbm", light));

        VBuffer<float>[] weights = [];
        logistic.Model.GetWeights(ref weights, out var classCount);
        if (classCount != labels.Length) throw new InvalidDataException("Logistic class count changed during training.");
        var payload = new LinearModelPayload("sdca-v1", FolderFeatureSchema.Version, training[0].DatasetVersion,
            "multinomial-logistic", $"ML.NET 5.0.0, SDCA, seed {Seed}, 100 iterations, one thread, schema v1, fixed cutoffs",
            "Experimental shadow model. Scores are uncalibrated and synthetic evaluations do not establish real-world accuracy.",
            JsonSerializer.Serialize(logisticReport, Json), labels,
            weights.Take(classCount).Select(weight => weight.DenseValues().ToArray()).ToArray(),
            logistic.Model.GetBiases().ToArray(), MinimumScore, MinimumMargin);
        var modelPath = Path.Combine(output, "folder-model.json");
        await File.WriteAllTextAsync(modelPath, JsonSerializer.Serialize(LinearFolderModel.Package(payload), Json));
        using var process = Process.GetCurrentProcess();
        var managedBefore = GC.GetTotalAllocatedBytes();
        long workingSetBefore = process.WorkingSet64;
        var timer = Stopwatch.StartNew();
        var loaded = await LinearFolderModel.LoadAsync(modelPath);
        if (!loaded.IsSuccess) throw new InvalidDataException("The exported runtime model could not be loaded.");
        var loadMilliseconds = timer.Elapsed.TotalMilliseconds;
        var model = loaded.Value!;
        var shadow = holdout.Select(row =>
        {
            var prediction = model.Predict(row.Features);
            return new Prediction(prediction?.Label, prediction?.Score);
        }).ToArray();
        reports.Add(Evaluate("sdca-runtime-shadow", holdout, shadow));
        timer.Restart();
        int suggestions = 0;
        for (int i = 0; i < 1_000; i++) if (model.Predict(holdout[i % holdout.Length].Features) is not null) suggestions++;
        var thousandInferenceMs = timer.Elapsed.TotalMilliseconds;
        process.Refresh();
        var report = new
        {
            featureSchemaVersion = FolderFeatureSchema.Version, seed = Seed,
            train = DescribeDataset(trainingRows, training), holdout = DescribeDataset(holdoutRows, holdout), reports,
            portable = new { modelBytes = new FileInfo(modelPath).Length, loadMilliseconds, thousandInferenceMs, suggestions,
                workingSetDeltaBytes = process.WorkingSet64 - workingSetBefore,
                managedAllocatedBytes = GC.GetTotalAllocatedBytes() - managedBefore },
            environment = new { os = Environment.OSVersion.VersionString, Environment.ProcessorCount, sdkRuntime = Environment.Version.ToString() }
        };
        var serialized = JsonSerializer.Serialize(report, new JsonSerializerOptions(Json) { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(output, "evaluation.json"), serialized);
        Console.WriteLine(serialized);

        object EvaluateModel(string name, ITransformer trained)
        {
            using var modelBytes = new MemoryStream();
            ml.Model.Save(trained, train.Schema, modelBytes);
            modelBytes.Position = 0;
            var start = Stopwatch.GetTimestamp();
            var reloaded = ml.Model.Load(modelBytes, out _);
            var loadTime = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            start = Stopwatch.GetTimestamp();
            var scored = ml.Data.CreateEnumerable<ScoredRow>(reloaded.Transform(test), reuseRowObject: false)
                .Select(row => new Prediction(row.PredictedLabel is > 0 && row.PredictedLabel <= labels.Length
                    ? labels[row.PredictedLabel - 1] : null, row.Score.Length == 0 ? null : row.Score.Max())).ToArray();
            return new { name, fileBytes = modelBytes.Length, loadMilliseconds = loadTime,
                scoringMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds, metrics = Evaluate(name, holdout, scored) };
        }
    }

    private static object DescribeDataset(FolderSample[] all, FolderSample[] included) => new
    {
        rows = all.Length, evaluatedRows = included.Length, groups = included.Select(row => row.GroupId).Distinct().Count(),
        provenance = all.GroupBy(row => row.Provenance).ToDictionary(group => group.Key, group => group.Count())
    };

    private static object EvaluateLegacy(FolderSample[] rows) => new
    {
        name = "legacy-manifest-discovery", projectAccuracy = rows.Count(row => row.LegacyProject == (row.Label == FolderClassification.ProjectRoot)) / (double)rows.Length,
        falseProjectPositives = rows.Count(row => row.LegacyProject && row.Label != FolderClassification.ProjectRoot),
        falseProjectNegatives = rows.Count(row => !row.LegacyProject && row.Label == FolderClassification.ProjectRoot)
    };

    private static object Evaluate(string name, FolderSample[] rows, Prediction[] predictions)
    {
        var comparisons = rows.Zip(predictions, (actual, prediction) => (actual, prediction)).ToArray();
        var perClass = rows.Select(row => row.Label!.Value).Distinct().Select(label =>
        {
            int truePositives = comparisons.Count(pair => pair.actual.Label == label && pair.prediction.Label == label);
            int predicted = comparisons.Count(pair => pair.prediction.Label == label);
            int actual = rows.Count(row => row.Label == label);
            return new { label, support = actual, precision = Divide(truePositives, predicted), recall = Divide(truePositives, actual),
                f1 = Divide(2 * truePositives, actual + predicted) };
        }).ToArray();
        return new
        {
            name, accuracy = Divide(comparisons.Count(pair => pair.actual.Label == pair.prediction.Label), rows.Length),
            macroF1 = perClass.Average(item => item.f1), perClass,
            confusion = comparisons.GroupBy(pair => (pair.actual.Label, Predicted: pair.prediction.Label))
                .Select(group => new { actual = group.Key.Label, predicted = group.Key.Predicted, count = group.Count() }),
            falseProjectPositives = comparisons.Count(pair => pair.prediction.Label == FolderClassification.ProjectRoot && pair.actual.Label != FolderClassification.ProjectRoot),
            falseProjectNegatives = comparisons.Count(pair => pair.actual.Label == FolderClassification.ProjectRoot && pair.prediction.Label != FolderClassification.ProjectRoot),
            generatedBinaryAccuracy = Divide(comparisons.Count(pair => pair.prediction.Label is not null && IsGenerated(pair.prediction.Label) == IsGenerated(pair.actual.Label)), rows.Length),
            abstentionRate = Divide(predictions.Count(prediction => prediction.Label is null), rows.Length),
            scoreByCorrectness = comparisons.Where(pair => pair.prediction.Score is not null).GroupBy(pair => pair.actual.Label == pair.prediction.Label)
                .Select(group => new { correct = group.Key, count = group.Count(), meanRawScore = group.Average(pair => pair.prediction.Score) }),
            errors = comparisons.Where(pair => pair.actual.Label != pair.prediction.Label && pair.prediction.Label is not null).Take(20)
                .Select(pair => new { pair.actual.SampleId, pair.actual.GroupId, actual = pair.actual.Label, predicted = pair.prediction.Label, pair.prediction.Score })
        };
    }

    private static bool IsGenerated(FolderClassification? label) => label is FolderClassification.BuildOutput or FolderClassification.GeneratedOutput or
        FolderClassification.DependencyDirectory or FolderClassification.BenchmarkFixture;
    private static double Divide(int hits, int total) => total == 0 ? 0 : (double)hits / total;
    private static bool IsVerified(FolderSample row) => row.Label is not null &&
        (row.Provenance == "humanVerified" && row.LabelVerification == "verified" ||
            row.Provenance == "syntheticFixture" && row.LabelVerification == "fixtureExpectation");

    private static void Validate(FolderSample[] rows)
    {
        if (rows.Length == 0 || rows.Select(row => row.SampleId).Distinct().Count() != rows.Length || rows.Any(row =>
            row.FeatureSchemaVersion != FolderFeatureSchema.Version || row.Features.Length != FolderFeatureSchema.Names.Length ||
            row.Features.Any(feature => !float.IsFinite(feature)) || !Guid.TryParseExact(row.SampleId, "N", out _) ||
            !Guid.TryParseExact(row.GroupId, "N", out _) || !Enum.IsDefined(row.Baseline) ||
            row.Label is { } label && !Enum.IsDefined(label))) throw new InvalidDataException("Invalid dataset or feature schema.");
    }

    private static T[] Read<T>(string path) where T : class => File.ReadLines(path).Where(line => !string.IsNullOrWhiteSpace(line))
        .Select(line => JsonSerializer.Deserialize<T>(line, Json) ?? throw new JsonException("Null JSONL row.")).ToArray();

    private sealed record LabelEntry(string SampleId, FolderClassification Label, string Provenance, string? GroupId = null);
    private sealed record Prediction(FolderClassification? Label, float? Score);

    private sealed class TrainingRow
    {
        private static readonly (int Index, string Token)[] TokenFeatures = new[]
        {
            ("hasNodeManifest", "node"), ("hasPubspec", "pubspec"), ("hasPythonManifest", "python"),
            ("hasJvmManifest", "jvm"), ("dependencyToken", "dependency"), ("outputToken", "output"),
            ("fixtureToken", "fixture"), ("numberedFolder", "numbered"), ("hasDistributionMarker", "distribution")
        }.Select(pair => (FolderFeatureSchema.Names.IndexOf(pair.Item1), pair.Item2)).ToArray();

        public string Label { get; init; } = "";
        public float[] Features { get; init; } = [];
        public string AllowlistedTokens { get; init; } = "";
        internal static TrainingRow From(FolderSample row) => new()
        {
            Label = row.Label!.Value.ToString(), Features = row.Features.ToArray(),
            AllowlistedTokens = string.Join(' ', TokenFeatures.Where(item => row.Features[item.Index] > 0).Select(item => item.Token))
        };
    }

    private sealed class ScoredRow
    {
        public uint PredictedLabel { get; set; }
        public float[] Score { get; set; } = [];
    }
}
