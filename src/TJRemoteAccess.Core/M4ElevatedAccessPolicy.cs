// SPDX-License-Identifier: GPL-2.0-or-later
// Service-side authorization contract for a FUTURE isolated privileged worker.
// Not a transport, UAC implementation, credential broker or operating-system input
// path. Never accept these facts from a Viewer message or a normal user process.
namespace TJ.RemoteAccess.M4;

internal enum ElevatedDesktopKind { Unknown, Default, UacConsent, CredentialPrompt, LockedOrLogon }
internal enum ElevatedAuthentication { Unknown, Password, OwnerApproval, VerifiedClientCertificate }
internal enum ElevatedOperation { ViewConsent, ControlConsent }

internal sealed record ElevatedAccessPolicy(
    int SchemaVersion, bool Enabled, string Mode, string HostCertificateSha256,
    string ControllerCertificateSha256, string OwnerSid, int LeaseSeconds)
{
    // The first milestone is one explicitly enrolled controller and UAC consent
    // only. A Windows credential prompt or logon must never reuse this policy.
    internal bool IsValid => SchemaVersion == 1 && Enabled && Mode == "UacConsentOnly" &&
        IsPin(HostCertificateSha256) && IsPin(ControllerCertificateSha256) &&
        !SamePin(HostCertificateSha256, ControllerCertificateSha256) &&
        IsUserSid(OwnerSid) && LeaseSeconds is >= 15 and <= 120;

    internal static bool IsPin(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    internal static bool SamePin(string? left, string? right) =>
        IsPin(left) && IsPin(right) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal static bool IsUserSid(string? sid)
    {
        // The actual SID must come from a verified Windows session token.
        if (sid is null || sid.Length > 184 || !sid.StartsWith("S-1-5-21-", StringComparison.Ordinal))
            return false;
        var parts = sid.Split('-');
        return parts.Length == 8 && parts.Skip(4).All(p =>
            uint.TryParse(p, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _));
    }
}

// All evidence is service-owned: the real privileged transport and worker
// MUST construct this from authenticated live-channel and kernel observations.
// No existing ID password or user-profile enrollment grants elevated access.
internal sealed record ElevatedAccessContext(
    Guid ServiceGeneration, Guid ConnectionId, uint ConsoleSessionId, long DesktopGeneration,
    string OwnerSid, string HostCertificateSha256, string ViewerCertificateSha256,
    ElevatedAuthentication Authentication, bool IsController, bool VerifiedActiveConsole,
    ElevatedDesktopKind Desktop, bool WorkerVerified);

internal sealed record ElevatedLocalApproval(
    Guid ApprovalId, Guid ServiceGeneration, Guid PolicyRevision, Guid ConnectionId, uint ConsoleSessionId,
    long DesktopGeneration, string OwnerSid, string ViewerCertificateSha256,
    long ExpiresAtMs, bool VerifiedLocalAdministrator);

// In-memory lease only. Never serialized, inherited by a new TLS connection,
// sent to a Viewer, or used as a command token. A real service must revoke at
// desktop/connection/OS session changes before any privileged worker is enabled.
internal sealed class ElevatedAccessGate
{
    private readonly object sync = new();
    private readonly Func<long> monotonicClock;
    private ElevatedAccessPolicy? policy;
    private Guid generation = Guid.NewGuid();
    private Guid policyRevision = Guid.NewGuid();
    private ElevatedAccessContext? grantedContext;
    private long expiresAt;
    private readonly HashSet<Guid> usedApprovals = new();
    private const int MaxApprovalsPerGeneration = 128;

    internal ElevatedAccessGate(Func<long>? monotonicClock = null) =>
        this.monotonicClock = monotonicClock ?? (() => Environment.TickCount64);

    internal Guid Generation { get { lock (sync) return generation; } }
    internal Guid PolicyRevision { get { lock (sync) return policyRevision; } }

    // Service-owned lifetime. Reset on SCM start/stop, console session change,
    // or loss of verified worker identity. Never retain an old approval.
    internal void ResetGeneration()
    {
        lock (sync)
        {
            generation = Guid.NewGuid();
            policy = null;
            usedApprovals.Clear();
            RevokeCore();
        }
    }

    internal void ReplacePolicy(ElevatedAccessPolicy? reviewedPolicy)
    {
        lock (sync)
        {
            // A reload always retires the old lease; it never resurrects it.
            policy = reviewedPolicy is { IsValid: true } ? reviewedPolicy : null;
            RevokeCore();
        }
    }

    internal bool TryGrant(ElevatedAccessContext actual, ElevatedLocalApproval? localApproval)
    {
        lock (sync)
        {
            long now = monotonicClock();
            if (!ContextAllowed(actual) || localApproval is null ||
                localApproval.ApprovalId == Guid.Empty ||
                localApproval.PolicyRevision != policyRevision ||
                !localApproval.VerifiedLocalAdministrator ||
                now < 0 || now > long.MaxValue - 120_000 ||
                localApproval.ExpiresAtMs <= now ||
                localApproval.ExpiresAtMs > now + 120_000 ||
                localApproval.ServiceGeneration != actual.ServiceGeneration ||
                localApproval.ConnectionId != actual.ConnectionId ||
                localApproval.ConsoleSessionId != actual.ConsoleSessionId ||
                localApproval.DesktopGeneration != actual.DesktopGeneration ||
                !string.Equals(localApproval.OwnerSid, actual.OwnerSid, StringComparison.Ordinal) ||
                !ElevatedAccessPolicy.SamePin(localApproval.ViewerCertificateSha256, actual.ViewerCertificateSha256) ||
                usedApprovals.Contains(localApproval.ApprovalId) ||
                usedApprovals.Count >= MaxApprovalsPerGeneration)
                return false;

            // Do not replace a currently authorized controller, even with a
            // second valid approval. Revocation is explicit.
            if (grantedContext is not null && now < expiresAt) return false;
            usedApprovals.Add(localApproval.ApprovalId);
            grantedContext = actual;
            expiresAt = Math.Min(localApproval.ExpiresAtMs, checked(now + policy!.LeaseSeconds * 1000L));
            return true;
        }
    }

    internal bool IsAllowed(ElevatedAccessContext actual, ElevatedOperation operation)
    {
        lock (sync)
        {
            if (grantedContext is null) return false;
            if (monotonicClock() >= expiresAt || !ContextAllowed(actual) ||
                !SameContext(grantedContext, actual))
            {
                // Context loss is irreversible for this approval.
                RevokeCore();
                return false;
            }
            return operation is ElevatedOperation.ViewConsent or ElevatedOperation.ControlConsent;
        }
    }

    internal void Revoke()
    {
        lock (sync) RevokeCore();
    }

    private void RevokeCore()
    {
        grantedContext = null;
        expiresAt = 0;
        // Revocation invalidates pending (not only previously consumed)
        // approvals. A later policy reload cannot resurrect them.
        policyRevision = Guid.NewGuid();
    }

    private bool ContextAllowed(ElevatedAccessContext actual) =>
        policy is { IsValid: true } p &&
        actual.ServiceGeneration == generation && actual.ConnectionId != Guid.Empty &&
        actual.ConsoleSessionId is > 0 and < uint.MaxValue && actual.DesktopGeneration > 0 &&
        actual.VerifiedActiveConsole && actual.WorkerVerified && actual.IsController &&
        actual.Desktop == ElevatedDesktopKind.UacConsent &&
        actual.Authentication == ElevatedAuthentication.VerifiedClientCertificate &&
        string.Equals(actual.OwnerSid, p.OwnerSid, StringComparison.Ordinal) &&
        ElevatedAccessPolicy.SamePin(actual.HostCertificateSha256, p.HostCertificateSha256) &&
        ElevatedAccessPolicy.SamePin(actual.ViewerCertificateSha256, p.ControllerCertificateSha256);

    private static bool SameContext(ElevatedAccessContext old, ElevatedAccessContext current) =>
        old.ServiceGeneration == current.ServiceGeneration &&
        old.ConnectionId == current.ConnectionId &&
        old.ConsoleSessionId == current.ConsoleSessionId &&
        old.DesktopGeneration == current.DesktopGeneration &&
        string.Equals(old.OwnerSid, current.OwnerSid, StringComparison.Ordinal) &&
        ElevatedAccessPolicy.SamePin(old.HostCertificateSha256, current.HostCertificateSha256) &&
        ElevatedAccessPolicy.SamePin(old.ViewerCertificateSha256, current.ViewerCertificateSha256);
}
