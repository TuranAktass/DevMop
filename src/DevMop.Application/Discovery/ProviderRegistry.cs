using System.Collections.Immutable;
using DevMop.Application.Contracts;

namespace DevMop.Application.Discovery;

public sealed record ProviderPathRule(string ProviderId, string Id, string RelativePath, FileSystemEntryKind Kind);

/// <summary>Registers ecosystem providers and resolves their literal, read-only project path rules.</summary>
public sealed class ProviderRegistry
{
    private readonly ImmutableDictionary<string, IEcosystemProvider> _providers;
    private readonly ImmutableDictionary<string, ImmutableDictionary<string, ProviderPathRule>> _rules;

    private ProviderRegistry(ImmutableDictionary<string, IEcosystemProvider> providers,
        ImmutableDictionary<string, ImmutableDictionary<string, ProviderPathRule>> rules)
    {
        _providers = providers;
        _rules = rules;
    }

    public ImmutableArray<IEcosystemProvider> Providers =>
        _providers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => pair.Value).ToImmutableArray();

    public static Outcome<ProviderRegistry> Create(IEnumerable<IEcosystemProvider> providers,
        IEnumerable<ProviderPathRule> rules, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(rules);
        cancellationToken.ThrowIfCancellationRequested();

        var registered = ImmutableDictionary.CreateBuilder<string, IEcosystemProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = provider?.Id;
            if (!IsValidId(id)) return Outcome<ProviderRegistry>.Failure(ApplicationErrorCode.InvalidInput);
            if (!registered.TryAdd(id!, provider!))
                return Outcome<ProviderRegistry>.Failure(ApplicationErrorCode.Conflict);
        }

        var byProvider = new Dictionary<string, ImmutableDictionary<string, ProviderPathRule>.Builder>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rule is null || !IsValidId(rule.Id) || !IsValidId(rule.ProviderId) ||
                !registered.ContainsKey(rule.ProviderId) || !Enum.IsDefined(rule.Kind) ||
                !ProjectPathResolver.TryNormalizeRelativePath(rule.RelativePath, out var relative))
                return Outcome<ProviderRegistry>.Failure(ApplicationErrorCode.InvalidInput);

            if (!byProvider.TryGetValue(rule.ProviderId, out var providerRules))
            {
                providerRules = ImmutableDictionary.CreateBuilder<string, ProviderPathRule>(StringComparer.OrdinalIgnoreCase);
                byProvider.Add(rule.ProviderId, providerRules);
            }
            if (!providerRules.TryAdd(rule.Id, rule with { RelativePath = relative }))
                return Outcome<ProviderRegistry>.Failure(ApplicationErrorCode.Conflict);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Outcome<ProviderRegistry>.Success(new ProviderRegistry(registered.ToImmutable(),
            byProvider.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.ToImmutable(),
                StringComparer.OrdinalIgnoreCase)));
    }

    public Outcome<IEcosystemProvider> GetProvider(string id)
    {
        if (!IsValidId(id)) return Outcome<IEcosystemProvider>.Failure(ApplicationErrorCode.InvalidInput);
        return _providers.TryGetValue(id, out var provider)
            ? Outcome<IEcosystemProvider>.Success(provider)
            : Outcome<IEcosystemProvider>.Failure(ApplicationErrorCode.Unavailable);
    }

    public ValueTask<Outcome<FileSystemEntry>> ResolveRuleAsync(string providerId, string ruleId,
        ProjectDescriptor project, ScanScope scope, IReadOnlyFileSystem fileSystem,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(fileSystem);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidId(providerId) || !IsValidId(ruleId) || project is null || project.Id == Guid.Empty ||
            !ProjectPathResolver.TryNormalizeProjectPath(project.Path, out var projectPath))
            return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.InvalidInput));
        if (!_rules.TryGetValue(providerId, out var providerRules) || !providerRules.TryGetValue(ruleId, out var rule))
            return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.Unavailable));

        return new ProjectPathResolver(scope, fileSystem)
            .ResolveAsync(projectPath, rule.RelativePath, rule.Kind, cancellationToken);
    }

    private static bool IsValidId(string? id) =>
        !string.IsNullOrEmpty(id) && id.All(character => char.IsAsciiLetterOrDigit(character) ||
            character is '.' or '-' or '_');
}
