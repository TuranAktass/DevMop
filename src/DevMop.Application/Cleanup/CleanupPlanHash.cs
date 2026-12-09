using System.Security.Cryptography;
using System.Text;
using DevMop.Domain;

namespace DevMop.Application.Cleanup;

internal static class CleanupPlanHash
{
    public static string Compute(PreparedCleanupPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var algorithm = SHA256.Create();
        using var sink = new CryptoStream(Stream.Null, algorithm, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(sink, Encoding.UTF8, leaveOpen: true);
        writer.Write("DevMop.CleanupPlan.v2");
        writer.Write(plan.Id.ToByteArray());
        writer.Write((int)plan.Action);
        writer.Write(plan.CreatedUtc.UtcTicks);
        writer.Write(plan.ExpiresUtc.UtcTicks);
        writer.Write(plan.RecoveryManifestId.HasValue);
        if (plan.RecoveryManifestId is { } manifest) writer.Write(manifest.ToByteArray());
        writer.Write(plan.Targets.Length);
        foreach (var target in plan.Targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.Write(target.CandidateId.ToByteArray());
            writer.Write(target.ProjectId.ToByteArray());
            writer.Write((int)target.Kind);
            writer.Write((int)target.Recoverability);
            writer.Write((int)target.SuggestedRisk);
            writer.Write((int)target.Safety.Disposition);
            writer.Write((int)target.Safety.MinimumRisk);
            writer.Write(target.Safety.Findings.Length);
            foreach (var finding in target.Safety.Findings)
            {
                writer.Write(finding.Code);
                writer.Write((int)finding.Disposition);
                writer.Write((int)finding.MinimumRisk);
            }
            var snapshot = target.Snapshot;
            writer.Write(snapshot.Authorization.Root);
            writer.Write(snapshot.Authorization.Path);
            writer.Write(snapshot.Entry.Path);
            writer.Write((int)snapshot.Entry.Kind);
            WriteFingerprint(writer, snapshot.Entry.Fingerprint!);
            writer.Write(snapshot.Entry.Size.LogicalBytes);
            writer.Write(snapshot.Entry.Size.AllocatedBytes.HasValue);
            if (snapshot.Entry.Size.AllocatedBytes is { } allocated) writer.Write(allocated);
            writer.Write(snapshot.Ancestors.Length);
            foreach (var ancestor in snapshot.Ancestors)
            {
                writer.Write(ancestor.Path);
                writer.Write(ancestor.Identity);
            }
            writer.Write(target.Descendants.Length);
            foreach (var member in target.Descendants)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.Write(member.Path);
                writer.Write((int)member.Kind);
                WriteFingerprint(writer, member.Fingerprint);
            }
        }
        writer.Flush();
        sink.FlushFinalBlock();
        return Convert.ToHexString(algorithm.Hash!);
    }

    private static void WriteFingerprint(BinaryWriter writer, FileFingerprint fingerprint)
    {
        writer.Write(fingerprint.Identity);
        writer.Write(fingerprint.LengthBytes);
        writer.Write(fingerprint.LastWriteUtc.UtcTicks);
    }
}
