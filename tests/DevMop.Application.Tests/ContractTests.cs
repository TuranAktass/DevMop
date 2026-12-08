using DevMop.Application.Contracts;
using Xunit;

namespace DevMop.Application.Tests;

public sealed class ContractTests
{
    [Fact]
    public void DiscoveryPortDoesNotExposeMutationOrAuthorization()
    {
        var methods = typeof(IEcosystemProvider).GetMethods().Where(method => !method.IsSpecialName).ToArray();
        Assert.Equal(
            ["CreateRestoreRecipeAsync", "DetectAsync", "DiscoverArtifactsAsync"],
            methods.Select(method => method.Name).OrderBy(name => name).ToArray());
        foreach (var method in methods)
        {
            Assert.Equal(typeof(CancellationToken), method.GetParameters()[^1].ParameterType);
            Assert.DoesNotContain(method.GetParameters(), parameter =>
                parameter.ParameterType.Name.Contains("Plan", StringComparison.Ordinal) ||
                parameter.ParameterType.Name.Contains("Executor", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ProviderFileSystemPortExposesOnlyBoundedReads()
    {
        Assert.Equal(
            ["EnumerateChildrenAsync", "GetEntryAsync", "ReadTextAsync"],
            typeof(IReadOnlyFileSystem).GetMethods().Select(method => method.Name).OrderBy(name => name).ToArray());
        var readText = typeof(IReadOnlyFileSystem).GetMethod("ReadTextAsync")!;
        Assert.Equal(typeof(int), readText.GetParameters()[1].ParameterType);
        Assert.All(typeof(IReadOnlyFileSystem).GetMethods(), method =>
            Assert.Equal(typeof(CancellationToken), method.GetParameters()[^1].ParameterType));
    }

    [Fact]
    public void FailureCarriesTypedErrorWithoutSuccessValue()
    {
        var outcome = Outcome<string>.Failure(ApplicationErrorCode.AccessDenied);
        Assert.False(outcome.IsSuccess);
        Assert.Null(outcome.Value);
        Assert.Equal(ApplicationErrorCode.AccessDenied, outcome.Error?.Code);
    }

    [Fact]
    public void SuccessCannotCarryNull()
    {
        Assert.Throws<ArgumentNullException>(() => Outcome<string>.Success(null!));
    }
}
