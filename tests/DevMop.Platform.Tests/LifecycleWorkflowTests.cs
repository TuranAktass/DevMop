using System.Security.Cryptography;
using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Application.Lifecycle;
using DevMop.Application.Recovery;
using DevMop.Cli;
using DevMop.Desktop;
using DevMop.Desktop.ViewModels;
using DevMop.Domain;
using DevMop.Infrastructure.Persistence;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class LifecycleWorkflowTests
{
    [Fact]
    public async Task VerifiedModelCycleUsesSeparateApprovalsAndPreservesSourceAcrossHosts()
    {
        using var sandbox = new TempSandbox();
        var project = sandbox.CreateDirectory("project");
        var state = sandbox.CreateDirectory("state");
        var source = sandbox.WriteFile("project/Project.csproj", "<Project />");
        var weights = sandbox.WriteFile("project/model.safetensors", "fixture model");
        var id = ProjectDiscovery.IdentityForPath(project);
        var remote = new ModelRepository();
        var hibernate = await Call(state, remote, "hibernate", "plan", "--project", id.ToString(), "--root", project,
            "--destination", "model.safetensors", "--repository", "example/model", "--revision", "main",
            "--remote-file", "model.safetensors");
        Assert.True(hibernate.Code == 0, hibernate.Body.GetRawText());
        var planId = hibernate.Body.GetProperty("id").GetString()!;
        var hash = hibernate.Body.GetProperty("contentHash").GetString()!;
        var manifest = hibernate.Body.GetProperty("review").GetProperty("manifestId").GetGuid();
        Assert.True((await new SqliteStore(state).GetManifestAsync(manifest)).IsSuccess);
        Assert.Equal(2, (await Call(state, remote, "hibernate", "apply", planId, "--hash", hash)).Code);
        Assert.Equal(6, (await Call(state, remote, "hibernate", "apply", planId, "--hash", new string('0', 64), "--yes")).Code);
        remote.Denied = true;
        Assert.Equal(7, (await Call(state, remote, "hibernate", "apply", planId, "--hash", hash, "--yes")).Code);
        Assert.True(File.Exists(weights));
        remote.Denied = false;
        var applied = await Call(state, remote, "hibernate", "apply", planId, "--hash", hash, "--yes");
        Assert.True(applied.Code == 0, applied.Body.GetRawText());
        Assert.False(File.Exists(weights));
        var hibernated = await Call(state, remote, "lifecycle", "status", "--project", id.ToString());
        Assert.Equal("hibernated", hibernated.Body.GetProperty("status").GetString());
        var wake = await Call(state, remote, "restore", "plan", "--project", id.ToString());
        Assert.True(wake.Code == 0, wake.Body.GetRawText());
        var wakeId = wake.Body.GetProperty("id").GetString()!;
        var wakeHash = wake.Body.GetProperty("contentHash").GetString()!;
        Assert.Equal(6, (await Call(state, remote, "restore", "apply", wakeId, "--hash", hash, "--yes")).Code);
        remote.ProvideValidDownload = false;
        Assert.Equal(7, (await Call(state, remote, "restore", "apply", wakeId, "--hash", wakeHash, "--yes")).Code);
        var partial = await Call(state, remote, "lifecycle", "status", "--project", id.ToString());
        Assert.Equal("partial", partial.Body.GetProperty("status").GetString());
        Assert.Equal("failed", partial.Body.GetProperty("lastRestore").GetProperty("operationStatus").GetString());
        Assert.False(File.Exists(weights));
        Assert.Equal("<Project />", File.ReadAllText(source));

        remote.ProvideValidDownload = true;
        wake = await Call(state, remote, "restore", "plan", "--project", id.ToString());
        Assert.True(wake.Code == 0, wake.Body.GetRawText());
        wakeId = wake.Body.GetProperty("id").GetString()!;
        wakeHash = wake.Body.GetProperty("contentHash").GetString()!;
        var restored = await Call(state, remote, "restore", "apply", wakeId, "--hash", wakeHash, "--yes");
        Assert.True(restored.Code == 0, restored.Body.GetRawText());
        Assert.Equal("fixture model", File.ReadAllText(weights));
        Assert.Equal("<Project />", File.ReadAllText(source));
        var active = await Call(state, remote, "lifecycle", "status", "--project", id.ToString());
        Assert.Equal("active", active.Body.GetProperty("status").GetString());
        var restore = active.Body.GetProperty("lastRestore");
        Assert.Equal(Guid.Parse(planId), restore.GetProperty("review").GetProperty("hibernateId").GetGuid());
        Assert.Equal("completed", restore.GetProperty("operationStatus").GetString());
    }

    [Fact]
    public async Task RecipesRemainBestEffortAndChangedLockFilePreventsRemoval()
    {
        using var sandbox = new TempSandbox();
        var project = sandbox.CreateDirectory("project");
        var state = sandbox.CreateDirectory("state");
        sandbox.WriteFile("project/Project.csproj", "<Project />");
        var lockfile = sandbox.WriteFile("project/packages.lock.json", """{"version":1}""");
        var output = sandbox.WriteFile("project/bin/generated.dll", "fixture generated bytes");
        var retained = sandbox.WriteFile("project/notes.txt", "keep");
        var id = ProjectDiscovery.IdentityForPath(project);
        var store = new SqliteStore(state);
        var service = CreateService(state, store, new ModelRepository());
        var review = await service.PlanHibernateAsync(id, project);
        Assert.True(review.IsSuccess, review.Error?.Code.ToString());
        var planned = review.Value!;
        Assert.True(Assert.Single(planned.Recipes).IsBestEffort);
        Assert.Contains(output, planned.ReviewPaths);
        Assert.DoesNotContain(retained, planned.ReviewPaths);
        File.WriteAllText(lockfile, """{"version":2}""");
        Assert.Equal(ApplicationErrorCode.StaleState, (await service.ApplyAsync(planned.Id, planned.ContentHash, planned.Kind)).Error?.Code);
        Assert.True(File.Exists(output));

        planned = (await service.PlanHibernateAsync(id, project)).Value!;
        var operation = await service.ApplyAsync(planned.Id, planned.ContentHash, planned.Kind);
        Assert.Equal(OperationStatus.Completed, operation.Value?.Status);
        Assert.Equal(ProjectLifecycleStatus.Hibernated, (await service.ReadStateAsync(id)).Value?.Status);

        var wake = await Call(state, new ModelRepository(), "restore", "plan", "--project", id.ToString());
        Assert.Equal(7, wake.Code);
        Assert.Equal("manualRequired", wake.Body.GetProperty("status").GetString());
        Assert.Equal("dotnet", wake.Body.GetProperty("toolchains")[0].GetProperty("toolchain").GetString());
        var emptyTools = sandbox.CreateDirectory("empty-tools");
        var missing = Assert.Single(await WindowsDependencyToolchains.CheckAsync(planned.Recipes, [emptyTools]));
        Assert.False(missing.Found);
        Assert.Contains("add its local bin directory to PATH", missing.Guidance);
        sandbox.WriteFile("empty-tools/dotnet.exe", "fixture marker");
        Assert.True(Assert.Single(await WindowsDependencyToolchains.CheckAsync(planned.Recipes, [emptyTools])).Found);

        sandbox.WriteFile("project/bin/generated.dll", "regenerated by developer");
        Assert.Equal(ProjectLifecycleStatus.Active, (await service.ReadStateAsync(id)).Value?.Status);
        Assert.Equal("keep", File.ReadAllText(retained));
    }

    [Fact]
    public async Task InterruptedOperationRemainsPartialAndCannotBeReused()
    {
        using var sandbox = new TempSandbox();
        var project = sandbox.CreateDirectory("project");
        var state = sandbox.CreateDirectory("state");
        sandbox.WriteFile("project/Project.csproj", "<Project />");
        var output = sandbox.WriteFile("project/bin/generated.dll", "fixture");
        var store = new SqliteStore(state);
        var id = ProjectDiscovery.IdentityForPath(project);
        var service = CreateService(state, store, new ModelRepository());
        var review = (await service.PlanHibernateAsync(id, project)).Value!;
        var interrupted = new OperationExecution(Guid.NewGuid(), review.Id, DateTimeOffset.UtcNow);
        interrupted.TransitionTo(OperationStatus.Running, interrupted.CreatedUtc);
        Assert.True((await store.SaveAsync(interrupted, CancellationToken.None)).IsSuccess);
        Assert.True((await store.RecordIntentAsync(interrupted.Id, review.Cleanup!.Selections[0].CandidateId, CancellationToken.None)).IsSuccess);
        Assert.Equal(1, (await store.ReconcileInterruptedAsync(new WindowsOperationLock(state))).Value);
        var status = await CreateService(state, new SqliteStore(state), new ModelRepository()).ReadStateAsync(id);
        Assert.Equal(ProjectLifecycleStatus.Partial, status.Value!.Status);
        Assert.Equal(OperationStatus.Interrupted, status.Value.LastHibernate!.OperationStatus);
        Assert.Equal(ApplicationErrorCode.StaleState, (await service.ApplyAsync(review.Id, review.ContentHash, review.Kind)).Error?.Code);
        Assert.True(File.Exists(output));

        var model = new WorkspaceViewModel(new DesktopWorkspace(state))
        {
            SelectedProject = new Project(id, Guid.NewGuid(), project, "fixture")
        };
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.Busy) && !model.Busy) finished.TrySetResult();
        };
        model.RefreshLifecycleCommand.Execute(null);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("Partial", model.LifecycleSummary);
        Assert.False(model.ApplyLifecycleCommand.CanExecute(null));
    }

    private static WindowsLifecycleServices CreateService(string state, SqliteStore store, IModelRepositoryClient remote) =>
        new(state, store, store, new WindowsRecoveryServices(remote, store, store, state), EcosystemProviderCatalog.Create, store.ListExclusionsAsync);

    private static async Task<(int Code, JsonElement Body)> Call(string state, IModelRepositoryClient remote, params string[] args)
    {
        using var output = new StringWriter();
        var code = await new LifecycleCommand(state, remote).RunAsync(args, output);
        using var json = JsonDocument.Parse(output.ToString());
        return (code, json.RootElement.Clone());
    }

    private sealed class ModelRepository : IModelRepositoryClient
    {
        private static readonly byte[] Bytes = "fixture model"u8.ToArray();
        private static readonly string Sha256 = Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
        public bool Denied { get; set; }
        public bool ProvideValidDownload { get; set; } = true;

        public ValueTask<Outcome<RemoteModelEvidence>> ResolveAsync(ModelSourceReference source, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Denied ? Outcome<RemoteModelEvidence>.Failure(ApplicationErrorCode.AccessDenied)
                : Outcome<RemoteModelEvidence>.Success(new(source.Repository, new string('a', 40), source.RemoteFileName, Bytes.Length, Sha256)));

        public ValueTask<Outcome<Stream>> OpenDownloadAsync(ModelSourceReference source, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Outcome<Stream>.Success(
                new MemoryStream(ProvideValidDownload ? Bytes : new byte[Bytes.Length], writable: false)));
    }
}
