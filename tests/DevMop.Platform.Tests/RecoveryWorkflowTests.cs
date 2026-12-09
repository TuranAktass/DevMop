using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Recovery;
using DevMop.Application.Safety;
using DevMop.Cli;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;
using DevMop.Platform.Windows;
using DevMop.Providers.Recovery;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class RecoveryWorkflowTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();
    private static readonly Uri Repository = new("https://huggingface.co/test/model");
    private static readonly string Commit = new('c', 40);
    private static readonly byte[] Content = "verified model bytes"u8.ToArray();
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Content)).ToLowerInvariant();

    [Fact]
    public void ManifestRoundTripRejectsEscapingDestinationsAndUnknownSecretFields()
    {
        var manifest = Manifest(@"models\weights.bin");
        var encoded = RecoveryManifestCodec.Encode(manifest);
        Assert.True(encoded.IsSuccess);
        var decoded = RecoveryManifestCodec.Decode(encoded.Value!).Value!;
        Assert.Equal("models/weights.bin", Assert.Single(decoded.Artifacts).RelativeDestination);
        Assert.Equal(Digest, decoded.Artifacts[0].Sha256);
        Assert.Equal(ApplicationErrorCode.InvalidInput, RecoveryManifestCodec.Encode(Manifest("../weights.bin")).Error?.Code);
        var json = Encoding.UTF8.GetString(encoded.Value!);
        Assert.Equal(ApplicationErrorCode.InvalidInput,
            RecoveryManifestCodec.Decode(Encoding.UTF8.GetBytes(json.Insert(1, "\"token\":\"fixture-secret\","))).Error?.Code);
        foreach (var format in Enum.GetValues<RestoreScriptFormat>())
        {
            var script = RestoreScriptGenerator.Generate(decoded, format);
            Assert.True(script.IsSuccess);
            Assert.Contains("sha256", script.Value!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("__MANIFEST__", script.Value!);
        }
    }

    [Fact]
    public async Task ModelDiscoveryNeedsExplicitSourceEvidence()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("weights.bin", "same filename only");
        var scope = await new ScanRootResolver(FileSystem).ResolveAsync(
            [new ScanRoot(Guid.NewGuid(), sandbox.Root, DateTimeOffset.UtcNow)], [], CancellationToken.None);
        var descriptor = new ProjectDescriptor(Guid.NewGuid(), sandbox.Root);
        var discovery = new ModelSourceDiscovery();
        Assert.Empty((await discovery.DiscoverAsync(descriptor, scope.Value!, FileSystem)).Value);
        sandbox.WriteFile(ModelSourceDiscovery.ConfigurationFile,
            """{"models":[{"relativeDestination":"weights.bin","repository":"test/model","revision":"main","remoteFileName":"weights.bin"}]}""");
        var result = await discovery.DiscoverAsync(descriptor, scope.Value!, FileSystem);
        Assert.Equal(Repository, Assert.Single(result.Value).Reference.Repository);
        Assert.False(ModelSourceDiscovery.Manual("weights.bin", "https://huggingface.co/test/model?token=secret",
            "main", "weights.bin").IsSuccess);
    }

    [Fact]
    public async Task HuggingFaceAccessAndMissingHashHaveDistinctOutcomes()
    {
        using var http = new HttpClient(new FixtureHttp(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("private.bin", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) };
            response.Headers.Add("X-Repo-Commit", Commit);
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"" + Commit + "\"");
            return response;
        }));
        var client = new HuggingFaceClient(http);
        var noHash = await client.ResolveAsync(Source(), CancellationToken.None);
        Assert.True(noHash.IsSuccess);
        Assert.Null(noHash.Value!.Sha256);
        Assert.Equal(Commit, noHash.Value.Revision);
        var denied = await client.ResolveAsync(Source() with { RemoteFileName = "private.bin" }, CancellationToken.None);
        Assert.Equal(ApplicationErrorCode.AccessDenied, denied.Error?.Code);
    }

    [Fact]
    public async Task DownloadDoesNotForwardTheTokenAcrossAnAuthorizedRedirect()
    {
        var requests = 0;
        using var http = new HttpClient(new FixtureHttp(request =>
        {
            requests++;
            if (request.RequestUri!.Host == "huggingface.co")
            {
                Assert.Equal("hf_test", request.Headers.Authorization!.Parameter);
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("https://cdn-lfs.hf.co/model?signature=fixture");
                return redirect;
            }
            Assert.Null(request.Headers.Authorization);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) };
        }));
        var client = new HuggingFaceClient(http, () => "hf_test");
        var response = await client.OpenDownloadAsync(Source(), CancellationToken.None);
        Assert.True(response.IsSuccess);
        await using var input = response.Value!;
        Assert.True(RecoveryHash.Equal((await RecoveryHash.MeasureAsync(input, Content.Length)).Value!, Digest));
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task LocalContentMustMatchAndDurableLocationMustStayOutsideCleanup()
    {
        using var sandbox = new TempSandbox();
        var project = sandbox.CreateDirectory("project");
        var state = sandbox.CreateDirectory("state");
        var path = sandbox.Resolve("project/weights.bin");
        File.WriteAllBytes(path, Content);
        var repo = new FixtureRepository();
        var verifier = new ModelVerifier(repo, new CleanupIdentityValidator(FileSystem), new WindowsVerifiedFileReader());
        var verified = await verifier.VerifyAsync(project, Source());
        Assert.True(verified.IsSuccess, verified.Error?.Code.ToString());
        Assert.Equal(RecoveryVerificationStatus.ContentVerified, verified.Value!.Artifact.VerificationStatus);
        var manifest = new RecoveryManifest(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, [verified.Value.Artifact]);
        var store = new SqliteStore(state);
        Assert.True((await store.InitializeAsync()).IsSuccess);
        Assert.True((await new DurableRecoveryStore(store, FileSystem, state).SaveAsync(manifest, [project])).IsSuccess);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked,
            (await new DurableRecoveryStore(store, FileSystem, state).SaveAsync(manifest, [sandbox.Root])).Error?.Code);
        File.WriteAllBytes(path, new byte[Content.Length]);
        Assert.Equal(ApplicationErrorCode.StaleState, (await verifier.VerifyAsync(project, Source())).Error?.Code);
    }

    [Fact]
    public async Task RestoreRejectsWrongBytesAndExistingDestinationAndCanCommitAValidPlan()
    {
        using var sandbox = new TempSandbox();
        var project = sandbox.CreateDirectory("project");
        var state = sandbox.CreateDirectory("state");
        var journal = new SqliteStore(state);
        Assert.True((await journal.InitializeAsync()).IsSuccess);
        var durable = (await new DurableRecoveryStore(journal, FileSystem, state)
            .SaveAsync(Manifest("weights.bin"), [project])).Value!;
        var builder = new RestorePlanBuilder(FileSystem, TimeProvider.System);
        var repo = new FixtureRepository { Download = new byte[Content.Length] };
        var executor = new RestoreExecutor(new WindowsOperationLock(state), journal, builder,
            repo, new WindowsRestoreStager(), TimeProvider.System);
        var first = (await builder.PrepareAsync(durable, project)).Value!;

        Assert.Equal(ApplicationErrorCode.Conflict, (await executor.ExecuteAsync(first, first.Id, "wrong")).Error?.Code);
        var bad = await executor.ExecuteAsync(first, first.Id, first.ContentHash);
        Assert.Equal(OperationStatus.Failed, bad.Value!.Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(project));

        var second = (await builder.PrepareAsync(durable, project)).Value!;
        var path = sandbox.WriteFile("project/weights.bin", "existing");
        var conflict = await executor.ExecuteAsync(second, second.Id, second.ContentHash);
        Assert.Equal(ApplicationErrorCode.Conflict, conflict.Error?.Code);
        Assert.Equal("existing", File.ReadAllText(path));
        File.Move(path, sandbox.Resolve("project/retained.bin"));

        repo.Download = Content;
        var third = (await builder.PrepareAsync(durable, project)).Value!;
        var final = await executor.ExecuteAsync(third, third.Id, third.ContentHash);
        Assert.Equal(OperationStatus.Completed, final.Value!.Status);
        Assert.Equal(Content, File.ReadAllBytes(path));
        Assert.Equal("existing", File.ReadAllText(sandbox.Resolve("project/retained.bin")));
    }

    [Fact]
    public async Task ManifestWriteFailureBlocksModelCleanupReview()
    {
        using var sandbox = new TempSandbox();
        var project = sandbox.CreateDirectory("project");
        var state = sandbox.CreateDirectory("state");
        var target = sandbox.Resolve("project/weights.bin");
        File.WriteAllBytes(target, Content);
        // SQLite cannot open a database at a path already occupied by a directory.
        sandbox.CreateDirectory("state/devmop.db");
        var store = new SqliteStore(state);
        var service = new WindowsRecoveryServices(new FixtureRepository(), store, store, state);
        var coordinator = service.CreateModelCleanup(project, []).Value!;

        var review = await coordinator.PrepareAsync(Guid.NewGuid(), project, Source());

        Assert.False(review.IsSuccess);
        Assert.Equal(Content, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task RecoveryCliExportsAndRestoresOnlyTheReviewedFile()
    {
        using var sandbox = new TempSandbox();
        var root = sandbox.CreateDirectory("restore");
        var state = sandbox.CreateDirectory("state");
        var store = new SqliteStore(state);
        var manifest = Manifest("weights.bin");
        Assert.True((await store.SaveDurablyAsync(manifest, CancellationToken.None)).IsSuccess);
        var command = new RecoveryCommand(state, new FixtureRepository());

        var export = await Call("recovery", "export", manifest.Id.ToString(), "--format", "python");
        Assert.Equal(0, export.ExitCode);
        Assert.Contains("def restore", export.Body.GetProperty("script").GetString());
        var plan = await Call("recovery", "restore", "plan", manifest.Id.ToString(), "--root", root);
        Assert.Equal(0, plan.ExitCode);
        var id = plan.Body.GetProperty("id").GetString()!;
        var hash = plan.Body.GetProperty("contentHash").GetString()!;
        Assert.Equal(2, (await Call("recovery", "restore", "apply", id, "--hash", hash)).ExitCode);
        Assert.Equal(5, (await Call("recovery", "restore", "apply", id, "--hash", new string('0', 64), "--yes")).ExitCode);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        var result = await Call("recovery", "restore", "apply", id, "--hash", hash, "--yes");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("completed", result.Body.GetProperty("status").GetString());
        Assert.Equal(Content, File.ReadAllBytes(Path.Combine(root, "weights.bin")));

        async Task<(int ExitCode, JsonElement Body)> Call(params string[] args)
        {
            using var writer = new StringWriter();
            var exitCode = await command.RunAsync(args, writer);
            using var json = JsonDocument.Parse(writer.ToString());
            return (exitCode, json.RootElement.Clone());
        }
    }

    private static ModelSourceReference Source() => new("weights.bin", Repository, Commit, "weights.bin");

    private static RecoveryManifest Manifest(string destination) => new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
        [new RecoveryArtifact(destination, Repository, Commit, "weights.bin", Digest, Content.Length,
            RecoveryVerificationStatus.ContentVerified, RecoveryRecipeKind.DownloadVerifiedSource)]);

    private sealed class FixtureHttp(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(handle(request));
        }
    }

    private sealed class FixtureRepository : IModelRepositoryClient
    {
        public byte[] Download { get; set; } = Content;
        public ValueTask<Outcome<RemoteModelEvidence>> ResolveAsync(ModelSourceReference source, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Outcome<RemoteModelEvidence>.Success(new(Repository, Commit, source.RemoteFileName, Content.Length, Digest)));
        public ValueTask<Outcome<Stream>> OpenDownloadAsync(ModelSourceReference source, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Outcome<Stream>.Success(new MemoryStream(Download, writable: false)));
    }
}
