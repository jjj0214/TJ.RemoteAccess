// SPDX-License-Identifier: GPL-2.0-or-later
using TJ.RemoteAccess.M4;
using Xunit;

public sealed class M4ElevatedAccessPolicyTests
{
    private static readonly string Host = new('A', 64);
    private static readonly string Viewer = new('B', 64);
    private const string Sid = "S-1-5-21-100-200-300-1001";
    private long now = 10_000;
    private ElevatedAccessGate Gate() => new(() => now);
    private static ElevatedAccessPolicy Policy() =>
        new(1, true, "UacConsentOnly", Host, Viewer, Sid, 30);
    private static ElevatedAccessContext Context(ElevatedAccessGate gate) =>
        new(gate.Generation, Guid.NewGuid(), 2, 1, Sid, Host, Viewer,
            ElevatedAuthentication.VerifiedClientCertificate, true, true,
            ElevatedDesktopKind.UacConsent, true, Guid.NewGuid());
    private ElevatedLocalApproval Approval(ElevatedAccessGate gate, ElevatedAccessContext ctx) =>
        new(Guid.NewGuid(), ctx.ServiceGeneration, gate.PolicyRevision, ctx.ConnectionId, ctx.ConsoleSessionId,
            ctx.DesktopGeneration, ctx.OwnerSid, ctx.ViewerCertificateSha256, now + 60_000, true, ctx.ConsentPromptInstance);

    [Fact]
    public void DefaultDenyThenExplicitPolicyAndLocalAdministratorApproval()
    {
        var gate = Gate();
        var ctx = Context(gate);
        Assert.False(gate.TryGrant(ctx, Approval(gate, ctx)));
        Assert.False(gate.IsAllowed(ctx, ElevatedOperation.ViewConsent));
        gate.ReplacePolicy(Policy());
        Assert.False(gate.TryGrant(ctx, null));
        Assert.True(gate.TryGrant(ctx, Approval(gate, ctx)));
        Assert.True(gate.IsAllowed(ctx, ElevatedOperation.ViewConsent));
        Assert.True(gate.IsAllowed(ctx, ElevatedOperation.ControlConsent));
        Assert.False(gate.IsAllowed(ctx, (ElevatedOperation)255));
    }

    [Fact]
    public void OrdinaryPasswordApprovalViewOnlyAndUnverifiedWorkerNeverGrant()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var ctx = Context(gate);
        foreach (var rejected in new[] {
            ctx with { Authentication = ElevatedAuthentication.Password },
            ctx with { Authentication = ElevatedAuthentication.OwnerApproval },
            ctx with { Authentication = ElevatedAuthentication.Unknown },
            ctx with { IsController = false },
            ctx with { WorkerVerified = false },
            ctx with { VerifiedActiveConsole = false },
            ctx with { ConsoleSessionId = 0 },
            ctx with { ConsoleSessionId = uint.MaxValue },
            ctx with { DesktopGeneration = 0 },
            ctx with { ConsentPromptInstance = Guid.Empty },
            ctx with { ServiceGeneration = Guid.Empty },
            ctx with { ConnectionId = Guid.Empty },
            ctx with { HostCertificateSha256 = Viewer },
            ctx with { ViewerCertificateSha256 = Host },
            ctx with { OwnerSid = "S-1-5-21-100-200-300-1002" }
        })
            Assert.False(gate.TryGrant(rejected, Approval(gate, rejected)));
    }

    [Fact]
    public void CredentialPromptLockLogonAndUnknownDesktopAreDenied()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var ctx = Context(gate);
        foreach (var kind in new[] { ElevatedDesktopKind.Default, ElevatedDesktopKind.Unknown,
            ElevatedDesktopKind.CredentialPrompt, ElevatedDesktopKind.LockedOrLogon })
        {
            var rejected = ctx with { Desktop = kind };
            Assert.False(gate.TryGrant(rejected, Approval(gate, rejected)));
        }
    }

    [Fact]
    public void InvalidPolicyCannotEnableElevatedAccess()
    {
        var gate = Gate();
        var p = Policy();
        var ctx = Context(gate);
        foreach (var rejected in new[] {
            p with { Enabled = false }, p with { SchemaVersion = 2 },
            p with { Mode = "UnattendedSecureDesktop" }, p with { LeaseSeconds = 0 },
            p with { LeaseSeconds = 121 }, p with { HostCertificateSha256 = "short" },
            p with { ControllerCertificateSha256 = new string('Z', 64) },
            p with { ControllerCertificateSha256 = Host },
            p with { OwnerSid = "S-1-5-18" },
            p with { OwnerSid = "S-1-5-21-100-200-300-bad" }
        })
        {
            Assert.False(rejected.IsValid);
            gate.ReplacePolicy(rejected);
            Assert.False(gate.TryGrant(ctx, Approval(gate, ctx)));
        }
    }

    [Fact]
    public void ApprovalMustMatchExactLiveSessionAndVerifiedAdministrator()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var ctx = Context(gate);
        var approval = Approval(gate, ctx);
        foreach (var rejected in new[] {
            approval with { VerifiedLocalAdministrator = false },
            approval with { ApprovalId = Guid.Empty },
            approval with { ServiceGeneration = Guid.NewGuid() },
            approval with { ConnectionId = Guid.NewGuid() },
            approval with { ConsoleSessionId = 3 },
            approval with { DesktopGeneration = 2 },
            approval with { ConsentPromptInstance = Guid.NewGuid() },
            approval with { ConsentPromptInstance = Guid.Empty },
            approval with { OwnerSid = "S-1-5-21-100-200-300-1002" },
            approval with { ViewerCertificateSha256 = Host },
            approval with { ExpiresAtMs = now },
            approval with { ExpiresAtMs = now + 120_001 }
        })
            Assert.False(gate.TryGrant(ctx, rejected));
        Assert.True(gate.TryGrant(ctx, approval));
    }

    [Fact]
    public void ExpirationAndRevocationAreIrreversibleForOldApproval()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var ctx = Context(gate);
        var first = Approval(gate, ctx);
        Assert.True(gate.TryGrant(ctx, first));
        now += 29_999;
        Assert.True(gate.IsAllowed(ctx, ElevatedOperation.ControlConsent));
        now++;
        Assert.False(gate.IsAllowed(ctx, ElevatedOperation.ControlConsent));
        Assert.False(gate.TryGrant(ctx, first));
        var second = Approval(gate, ctx);
        Assert.True(gate.TryGrant(ctx, second));
        gate.Revoke();
        Assert.False(gate.IsAllowed(ctx, ElevatedOperation.ControlConsent));
        Assert.False(gate.TryGrant(ctx, second));
        var third = Approval(gate, ctx);
        Assert.True(gate.TryGrant(ctx, third));
        gate.ReplacePolicy(Policy());
        Assert.False(gate.IsAllowed(ctx, ElevatedOperation.ViewConsent));
        Assert.False(gate.TryGrant(ctx, third));
    }

    [Fact]
    public void TransitionOrNewTransportRevokesOldGrantAndNeverRestoresIt()
    {
        var gate = Gate();
        var ctx = Context(gate);
        foreach (var changed in new[] {
            ctx with { ConnectionId = Guid.NewGuid() },
            ctx with { ServiceGeneration = Guid.NewGuid() },
            ctx with { ConsoleSessionId = 3 },
            ctx with { DesktopGeneration = 2 },
            ctx with { ConsentPromptInstance = Guid.NewGuid() },
            ctx with { Desktop = ElevatedDesktopKind.Default },
            ctx with { WorkerVerified = false },
            ctx with { IsController = false }
        })
        {
            gate.ReplacePolicy(Policy());
            var approval = Approval(gate, ctx);
            Assert.True(gate.TryGrant(ctx, approval));
            Assert.False(gate.IsAllowed(changed, ElevatedOperation.ControlConsent));
            Assert.False(gate.IsAllowed(ctx, ElevatedOperation.ControlConsent));
            Assert.False(gate.TryGrant(ctx, approval));
        }
    }

    [Fact]
    public void SecondControllerCannotReplaceLiveLease()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var first = Context(gate);
        var second = Context(gate);
        Assert.True(gate.TryGrant(first, Approval(gate, first)));
        Assert.False(gate.TryGrant(second, Approval(gate, second)));
        Assert.True(gate.IsAllowed(first, ElevatedOperation.ControlConsent));
    }

    [Fact]
    public void PendingApprovalCannotSurvivePolicyReloadOrServiceRebind()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var ctx = Context(gate);
        var pending = Approval(gate, ctx);
        gate.ReplacePolicy(Policy());
        Assert.False(gate.TryGrant(ctx, pending));
        pending = Approval(gate, ctx);
        gate.Revoke();
        Assert.False(gate.TryGrant(ctx, pending));
        pending = Approval(gate, ctx);
        gate.ResetGeneration();
        gate.ReplacePolicy(Policy());
        Assert.False(gate.TryGrant(ctx, pending));
        Assert.False(gate.TryGrant(ctx, Approval(gate, ctx)));
        var current = Context(gate);
        Assert.True(gate.TryGrant(current, Approval(gate, current)));
    }

    private static ElevatedAccessContext Normal(ElevatedAccessGate gate) =>
        Context(gate) with { Desktop = ElevatedDesktopKind.Default, ConsentPromptInstance = Guid.Empty };

    private static ElevatedAccessContext NextConsent(ElevatedAccessContext normal) =>
        normal with { DesktopGeneration = normal.DesktopGeneration + 1,
            Desktop = ElevatedDesktopKind.UacConsent, ConsentPromptInstance = Guid.NewGuid() };

    [Fact]
    public void LocalApprovalOnNormalDesktopArmsOnlyTheNextVerifiedConsent()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var normal = Normal(gate);
        var approval = Approval(gate, normal);
        var consent = NextConsent(normal);
        Assert.False(gate.TryArmNextConsent(normal, null));
        Assert.True(gate.TryArmNextConsent(normal, approval));
        Assert.False(gate.TryArmNextConsent(normal, approval));
        Assert.False(gate.IsAllowed(normal, ElevatedOperation.ControlConsent));
        Assert.False(gate.TryActivateNextConsent(normal));
        Assert.False(gate.IsAllowed(consent, ElevatedOperation.ControlConsent));
        Assert.False(gate.TryGrant(consent, Approval(gate, consent)));
        Assert.True(gate.TryActivateNextConsent(consent));
        Assert.True(gate.IsAllowed(consent, ElevatedOperation.ViewConsent));
        Assert.True(gate.IsAllowed(consent, ElevatedOperation.ControlConsent));
        Assert.False(gate.TryActivateNextConsent(consent));
        Assert.False(gate.IsAllowed(consent with { ConsentPromptInstance = Guid.NewGuid() }, ElevatedOperation.ControlConsent));
        Assert.False(gate.IsAllowed(consent, ElevatedOperation.ControlConsent));
        Assert.False(gate.TryArmNextConsent(normal, approval));
    }

    [Theory]
    [InlineData((int)ElevatedDesktopKind.Unknown)]
    [InlineData((int)ElevatedDesktopKind.CredentialPrompt)]
    [InlineData((int)ElevatedDesktopKind.LockedOrLogon)]
    [InlineData((int)ElevatedDesktopKind.Default)]
    public void NonConsentTransitionConsumesThePendingApproval(int rejectedValue)
    {
        var rejected = (ElevatedDesktopKind)rejectedValue;
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var normal = Normal(gate);
        var approval = Approval(gate, normal);
        var consent = NextConsent(normal);
        Assert.True(gate.TryArmNextConsent(normal, approval));
        Assert.False(gate.TryActivateNextConsent(consent with { Desktop = rejected }));
        Assert.False(gate.TryActivateNextConsent(consent));
        Assert.False(gate.TryArmNextConsent(normal, approval));
        Assert.False(gate.IsAllowed(consent, ElevatedOperation.ViewConsent));
    }

    [Fact]
    public void ArmedApprovalRevokesOnMissedEpochWrongIdentityAndUnverifiedPrompt()
    {
        var gate = Gate();
        var normal = Normal(gate);
        var consent = NextConsent(normal);
        foreach (var changed in new[] {
            consent with { DesktopGeneration = consent.DesktopGeneration + 1 },
            consent with { ConnectionId = Guid.NewGuid() },
            consent with { ConsoleSessionId = 3 },
            consent with { Authentication = ElevatedAuthentication.Password },
            consent with { VerifiedActiveConsole = false },
            consent with { WorkerVerified = false },
            consent with { ConsentPromptInstance = Guid.Empty },
            consent with { ViewerCertificateSha256 = Host },
            consent with { IsController = false }
        })
        {
            gate.ReplacePolicy(Policy());
            var approval = Approval(gate, normal);
            Assert.True(gate.TryArmNextConsent(normal, approval));
            Assert.False(gate.TryActivateNextConsent(changed));
            Assert.False(gate.TryActivateNextConsent(consent));
            Assert.False(gate.TryArmNextConsent(normal, approval));
        }
    }

    [Fact]
    public void ArmExpiryAndPolicyReloadNeverExtendOrRestoreConsent()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var normal = Normal(gate);
        var consent = NextConsent(normal);
        Assert.True(gate.TryArmNextConsent(normal, Approval(gate, normal)));
        now += 29_000;
        Assert.True(gate.TryActivateNextConsent(consent));
        Assert.True(gate.IsAllowed(consent, ElevatedOperation.ControlConsent));
        now += 1_000;
        Assert.False(gate.IsAllowed(consent, ElevatedOperation.ControlConsent));
        var next = Approval(gate, normal);
        Assert.True(gate.TryArmNextConsent(normal, next));
        gate.ReplacePolicy(Policy());
        Assert.False(gate.TryActivateNextConsent(consent));
        Assert.False(gate.TryArmNextConsent(normal, next));
        Assert.True(gate.TryArmNextConsent(normal, Approval(gate, normal)));
        now += 30_000;
        Assert.False(gate.TryActivateNextConsent(consent));
        Assert.False(gate.IsAllowed(consent, ElevatedOperation.ControlConsent));
        Assert.True(gate.TryArmNextConsent(normal, Approval(gate, normal)));
        gate.ResetGeneration();
        gate.ReplacePolicy(Policy());
        Assert.False(gate.TryActivateNextConsent(consent));
    }

    [Fact]
    public void OrdinaryRemoteAuthenticationCannotArmElevatedAccess()
    {
        var gate = Gate();
        gate.ReplacePolicy(Policy());
        var normal = Normal(gate);
        foreach (var rejected in new[] {
            normal with { Authentication = ElevatedAuthentication.Password },
            normal with { Authentication = ElevatedAuthentication.OwnerApproval },
            normal with { IsController = false },
            normal with { WorkerVerified = false },
            normal with { VerifiedActiveConsole = false },
            normal with { ConsentPromptInstance = Guid.NewGuid() },
            normal with { DesktopGeneration = long.MaxValue }
        })
            Assert.False(gate.TryArmNextConsent(rejected, Approval(gate, rejected)));
        Assert.False(gate.TryArmNextConsent(normal, Approval(gate, normal) with { VerifiedLocalAdministrator = false }));
    }

    [Fact]
    public void StrictPolicyJsonRejectsDuplicateMissingUnknownAndOversizeFields()
    {
        string json = System.Text.Json.JsonSerializer.Serialize(Policy());
        byte[] Encode(string text) => System.Text.Encoding.UTF8.GetBytes(text);
        Assert.Equal(Policy(), ElevatedAccessPolicyStore.Parse(Encode(json)));
        Assert.Equal(Policy(), ElevatedAccessPolicyStore.Parse(new byte[] { 0xef, 0xbb, 0xbf }.Concat(Encode(json)).ToArray()));
        Assert.Null(ElevatedAccessPolicyStore.Parse(Encode(json.Replace("\"Enabled\":true", "\"Enabled\":false"))));
        Assert.Null(ElevatedAccessPolicyStore.Parse(Encode(json.Replace("\"LeaseSeconds\":30", "\"LeaseSeconds\":30,\"LeaseSeconds\":60"))));
        Assert.Null(ElevatedAccessPolicyStore.Parse(Encode(json.Replace("\"LeaseSeconds\":30", "\"Unexpected\":30"))));
        Assert.Null(ElevatedAccessPolicyStore.Parse(Encode(json.Replace(",\"LeaseSeconds\":30", ""))));
        Assert.Null(ElevatedAccessPolicyStore.Parse(Encode(json + new string(' ', 4096))));
        Assert.Null(ElevatedAccessPolicyStore.Parse(Encode("null")));
    }

    [Theory]
    [InlineData("O:BAG:SYD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;BU)", true)]
    [InlineData("O:BAG:SYD:P(A;;FA;;;SY)(A;;FW;;;BU)", false)]
    [InlineData("O:BAG:SYD:P(A;;FA;;;BA)(A;;GA;;;WD)", false)]
    [InlineData("O:BAG:SYD:P(A;;FA;;;SY)(A;;SD;;;AU)", false)]
    [InlineData("O:BUG:SYD:P(A;;FA;;;SY)", false)]
    [InlineData("O:BAG:SY", false)]
    public void StagedPolicyDescriptorMustHaveTrustedOwnerAndNoUnprivilegedWrite(string sddl, bool expected)
    {
        var sd = new System.Security.AccessControl.RawSecurityDescriptor(sddl);
        var bytes = new byte[sd.BinaryLength];
        sd.GetBinaryForm(bytes, 0);
        Assert.Equal(expected, ElevatedAccessPolicyStore.ProtectedDescriptor(bytes));
    }
}
