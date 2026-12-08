namespace DevMop.Domain;

public enum ArtifactKind { BuildOutput, DependencyCache, ToolCache, Model, LargeFile, Unknown }
public enum Recoverability { Unknown, Regenerable, VerifiedSource, Irrecoverable }
public enum RiskLevel { Low, Medium, High, Critical }
public enum SafetyDisposition { Eligible, ReportOnly, Blocked }
public enum ScanStatus { Pending, Running, Completed, Partial, Failed, Cancelled }
public enum CleanupPlanStatus { Proposed, Approved, Expired, Cancelled }
public enum OperationStatus { Pending, Running, Completed, Partial, Failed, Cancelled, Interrupted }
public enum OperationItemStatus { Pending, Succeeded, Failed, Skipped, Cancelled, Unknown }
public enum RecoveryVerificationStatus { Unverified, MetadataVerified, ContentVerified, Failed }
public enum ProjectLifecycleStatus { Active, Hibernating, Hibernated, Waking, Partial }
public enum LifecycleOperationKind { Hibernate, WakeUp }
public enum ExclusionScope { Scan, Cleanup, Both }
public enum RecoveryRecipeKind { Manual, DownloadVerifiedSource, RegenerateDependencies }

internal static class DomainGuard
{
    public static string Required(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Value is required.", name);
        return value;
    }

    public static Guid Id(Guid value, string name)
    {
        if (value == Guid.Empty) throw new ArgumentException("Identifier is required.", name);
        return value;
    }

    public static long NonNegative(long value, string name)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(name);
        return value;
    }

    public static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();
}
