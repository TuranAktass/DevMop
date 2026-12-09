using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class CleanupSafetyEvaluatorTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();

    [Theory]
    [InlineData("output/deep/.env.local", "protectedDescendant")]
    [InlineData("output/deep/session.sqlite-wal", "protectedDescendant")]
    [InlineData("output/backups/copy.txt", "protectedDescendant")]
    [InlineData("output/deep/package.json", "nestedProject")]
    public async Task OneProtectedDescendantBlocksTheWholeDirectory(string file, string code)
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("output/result.txt", "generated");
        sandbox.WriteFile(file, "keep");
        var evaluator = Evaluator(sandbox);
        var proposal = await ProposalAsync(sandbox.Resolve("output"), Recoverability.Unknown);

        var result = await evaluator.AssessAsync(proposal, CancellationToken.None);

        Assert.Equal(SafetyDisposition.Blocked, result.Value!.Disposition);
        Assert.Contains(result.Value.Findings, finding => finding.Code == code);
        Assert.Contains(result.Value.Findings, finding => finding.Disposition == SafetyDisposition.ReportOnly);
    }

    [Fact]
    public async Task CleanupExclusionsCoverBothAncestorsAndDescendants()
    {
        using var sandbox = new TempSandbox();
        var keep = sandbox.WriteFile("output/keep/item.txt", "keep");
        var excluded = new ExclusionRule(Guid.NewGuid(), sandbox.Resolve("output/keep"), ExclusionScope.Cleanup);
        var evaluator = Evaluator(sandbox, excluded);

        foreach (var path in new[] { sandbox.Resolve("output"), keep })
        {
            var result = await evaluator.AssessAsync(await ProposalAsync(path), CancellationToken.None);
            Assert.Equal("cleanupExclusion", Assert.Single(result.Value!.Findings).Code);
        }
    }

    [Fact]
    public async Task UnknownGitStatusBlocksEvenWithoutProtectedDescendants()
    {
        using var sandbox = new TempSandbox();
        sandbox.CreateDirectory(".git");
        var output = sandbox.CreateDirectory("output");

        var result = await Evaluator(sandbox).AssessAsync(await ProposalAsync(output), CancellationToken.None);

        Assert.Equal(SafetyDisposition.Blocked, result.Value!.Disposition);
        Assert.Contains(result.Value.Findings, finding => finding.Code == "gitStatusUnknown.MissingPath");
    }

    [Fact]
    public async Task RegenerableUnprotectedOutputIsEligibleAndUnknownRecoverabilityIsReportOnly()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("output/generated.txt", "generated");
        var evaluator = Evaluator(sandbox);
        var proposal = await ProposalAsync(sandbox.Resolve("output"));

        var clear = await evaluator.AssessAsync(proposal, CancellationToken.None);
        var unknown = await evaluator.AssessAsync(proposal with { Recoverability = Recoverability.Unknown },
            CancellationToken.None);

        Assert.Equal(SafetyDisposition.Eligible, clear.Value!.Disposition);
        Assert.Equal(SafetyDisposition.ReportOnly, unknown.Value!.Disposition);
        Assert.Empty(clear.Value.Findings);
    }

    [Fact]
    public async Task DescendantJunctionMakesTheScopeUncertain()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        var output = sandbox.CreateDirectory("output");
        WindowsJunctionFixture.Create(sandbox, "output/link", target);

        var result = await Evaluator(sandbox).AssessAsync(await ProposalAsync(output), CancellationToken.None);

        Assert.Equal(SafetyDisposition.Blocked, result.Value!.Disposition);
        Assert.Contains(result.Value.Findings, finding => finding.Code == "protectedScopeUnknown.SafetyBlocked");
    }

    private static CleanupSafetyEvaluator Evaluator(TempSandbox sandbox, params ExclusionRule[] exclusions) =>
        new(CleanupPathBoundary.Create([sandbox.Root]).Value!, new CleanupIdentityValidator(FileSystem),
            new GitIndexProtection(FileSystem, FileSystem), ProtectedDescendantPolicy.Create(FileSystem, exclusions).Value!);

    private static async Task<ArtifactProposal> ProposalAsync(string path, Recoverability recoverability = Recoverability.Regenerable)
    {
        var result = await FileSystem.GetEntryAsync(path, CancellationToken.None);
        var entry = result.Value!;
        return new ArtifactProposal(Guid.NewGuid(), path, ArtifactKind.BuildOutput, recoverability,
            entry.Size, null, RiskLevel.Low, new DetectionEvidence(path, "fixture"), entry.Fingerprint!);
    }
}
