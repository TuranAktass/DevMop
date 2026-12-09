using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Infrastructure.Intelligence;

public sealed record LinearModelPayload(string ModelVersion, int FeatureSchemaVersion, int TrainingDatasetVersion,
    string Algorithm, string TrainingConfiguration, string KnownLimitations, string Evaluation,
    FolderClassification[] Labels, float[][] Weights, float[] Bias, float MinimumScore, float MinimumMargin);

public sealed record LinearModelPackage(string Sha256, string Payload);

/// <summary>Optional, data-only CPU scorer. Confidence settings are score cutoffs, without calibration claims.</summary>
public sealed class LinearFolderModel : IFolderSuggestionEngine
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { MaxDepth = 16 };
    private readonly LinearModelPayload _model;
    private LinearFolderModel(LinearModelPayload model) => _model = model;
    public string ModelVersion => _model.ModelVersion;

    public static LinearModelPackage Package(LinearModelPayload payload)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        return new(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json))), json);
    }

    public static async Task<Outcome<LinearFolderModel>> LoadAsync(string path, CancellationToken token = default)
    {
        const int maximumBytes = 256 * 1024;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            if (stream.Length > maximumBytes) return Fail(ApplicationErrorCode.InvalidInput);
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, token);
            var package = JsonSerializer.Deserialize<LinearModelPackage>(bytes, JsonOptions);
            if (package?.Payload is null || PackageHash(package.Payload) != package.Sha256) return Fail(ApplicationErrorCode.InvalidInput);
            var data = JsonSerializer.Deserialize<LinearModelPayload>(package.Payload, JsonOptions);
            if (data?.FeatureSchemaVersion != FolderFeatureSchema.Version) return Fail(ApplicationErrorCode.Unsupported);
            if (!IsValid(data)) return Fail(ApplicationErrorCode.InvalidInput);
            return Outcome<LinearFolderModel>.Success(new(data));
        }
        catch (FileNotFoundException) { return Fail(ApplicationErrorCode.MissingPath); }
        catch (DirectoryNotFoundException) { return Fail(ApplicationErrorCode.MissingPath); }
        catch (UnauthorizedAccessException) { return Fail(ApplicationErrorCode.AccessDenied); }
        catch (JsonException) { return Fail(ApplicationErrorCode.InvalidInput); }
        catch (ArgumentException) { return Fail(ApplicationErrorCode.InvalidInput); }
        catch (IOException) { return Fail(ApplicationErrorCode.IoFailure); }
    }

    public FolderPrediction? Predict(ImmutableArray<float> features)
    {
        if (features.Length != FolderFeatureSchema.Names.Length || features.Any(value => !float.IsFinite(value))) return null;
        Span<double> logits = stackalloc double[_model.Labels.Length];
        int best = 0;
        for (int i = 0; i < logits.Length; i++)
        {
            double score = _model.Bias[i];
            for (int j = 0; j < features.Length; j++) score += (double)_model.Weights[i][j] * features[j];
            logits[i] = score;
            if (score > logits[best]) best = i;
        }
        double total = 0, runnerUp = 0;
        for (int i = 0; i < logits.Length; i++)
        {
            var weight = Math.Exp(logits[i] - logits[best]);
            total += weight;
            if (i != best) runnerUp = Math.Max(runnerUp, weight);
        }
        float top = (float)(1 / total), margin = (float)((1 - runnerUp) / total);
        return top >= _model.MinimumScore && margin >= _model.MinimumMargin
            ? new(_model.Labels[best], top, margin) : null;
    }

    private static bool IsValid(LinearModelPayload data) => !string.IsNullOrWhiteSpace(data.ModelVersion) &&
        data.TrainingDatasetVersion > 0 && data.Algorithm == "multinomial-logistic" &&
        data.Labels is { Length: >= 2 and <= 16 } && data.Labels.Distinct().Count() == data.Labels.Length &&
        data.Labels.All(Enum.IsDefined) && data.Bias?.Length == data.Labels.Length && data.Bias.All(float.IsFinite) &&
        data.Weights?.Length == data.Labels.Length && data.Weights.All(row => row is not null &&
            row.Length == FolderFeatureSchema.Names.Length && row.All(float.IsFinite)) &&
        data.MinimumScore is >= 0 and <= 1 && data.MinimumMargin is > 0 and <= 1;

    private static string PackageHash(string payload) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)));
    private static Outcome<LinearFolderModel> Fail(ApplicationErrorCode code) => Outcome<LinearFolderModel>.Failure(code);
}
