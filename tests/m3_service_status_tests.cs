// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;
using TJ.RemoteAccess.M3;
using Xunit;

public sealed class M3ServiceStatusTests
{
    [Fact]
    public void DiagnosticIsAtomicBoundedAndNeverGrantsRemoteAccess()
    {
        string folder = Path.Combine(Path.GetTempPath(), "TJRA-M3-StatusTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var status = new M3ServiceStatus(folder);
            status.TryWrite("Starting");
            status.TryWrite("AgentAuthenticated", agentPid: 4321, sessionId: 2);
            using (var json = JsonDocument.Parse(File.ReadAllText(status.StatusPath)))
            {
                var root = json.RootElement;
                Assert.Equal("AgentAuthenticated", root.GetProperty("State").GetString());
                Assert.Equal(4321, root.GetProperty("AgentPid").GetInt32());
                Assert.Equal(2, root.GetProperty("SessionId").GetInt32());
                Assert.True(root.GetProperty("StatusOnly").GetBoolean());
                Assert.False(root.GetProperty("RemoteAccessEnabled").GetBoolean());
                Assert.False(root.ToString().Contains("password", StringComparison.OrdinalIgnoreCase));
            }
            status.TryWrite("SessionRevoked");
            using (var json = JsonDocument.Parse(File.ReadAllText(status.StatusPath)))
            {
                Assert.Equal("SessionRevoked", json.RootElement.GetProperty("State").GetString());
                Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("AgentPid").ValueKind);
            }
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void RejectArbitraryDiagnosticContentsAndFakeAuthenticatedState()
    {
        var status = new M3ServiceStatus(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        Assert.Throws<ArgumentException>(() => status.TryWrite("ControlGranted"));
        Assert.Throws<ArgumentException>(() => status.TryWrite("AgentAuthenticated"));
        Assert.Throws<ArgumentException>(() => status.TryWrite("AgentFailed", diagnostic: "secret path\\file"));
        Assert.Throws<ArgumentException>(() => status.TryWrite("Stopped", agentPid: 123));
    }

    [Fact]
    public void SuspendedHostIsStatusOnlyAndNeverClaimsTransportReady()
    {
        string folder = Path.Combine(Path.GetTempPath(), "TJRA-M3-Suspended-" + Guid.NewGuid().ToString("N"));
        try
        {
            var status = new M3ServiceStatus(folder);
            status.TryWrite("DesktopHostStarted", agentPid: 123, sessionId: 2);
            status.TryWrite("DesktopHostSuspended");
            using var json = JsonDocument.Parse(File.ReadAllText(status.StatusPath));
            Assert.Equal("DesktopHostSuspended", json.RootElement.GetProperty("State").GetString());
            Assert.True(json.RootElement.GetProperty("StatusOnly").GetBoolean());
            Assert.False(json.RootElement.GetProperty("DesktopHostProcessStarted").GetBoolean());
            Assert.False(json.RootElement.GetProperty("RemoteAccessEnabled").GetBoolean());
            Assert.False(json.RootElement.GetProperty("TransportVerified").GetBoolean());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("AgentPid").ValueKind);
            Assert.Throws<ArgumentException>(() => status.TryWrite("DesktopHostSuspended", agentPid: 123));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void DesktopHostStatusHasOnlyThreeFixedNonPrivilegedValues()
    {
        Assert.Equal(M3DesktopHostStatus.NotEnrolled, M3Wire.ParseDesktopHostStatus(new byte[] { 0 }));
        Assert.Equal(M3DesktopHostStatus.Started, M3Wire.ParseDesktopHostStatus(new byte[] { 1 }));
        Assert.Equal(M3DesktopHostStatus.Suspended, M3Wire.ParseDesktopHostStatus(new byte[] { 2 }));
        foreach (byte[] bad in new byte[][] { [], [3], [255], [2, 1] })
            Assert.Throws<System.Security.Authentication.AuthenticationException>(() => M3Wire.ParseDesktopHostStatus(bad));
    }

    [Theory]
    [InlineData(false,"PolicyNotEnrolled")]
    [InlineData(true,"PolicyRejected")]
    public void UacReadinessReportsBlockerWithoutAdvertisingAWorker(bool rejected,string expected)
    {
        string folder = Path.Combine(Path.GetTempPath(),"TJRA-M4-Status-"+Guid.NewGuid().ToString("N"));
        try
        {
            var state = rejected ? TJ.RemoteAccess.M4.ElevatedPolicyState.Rejected : TJ.RemoteAccess.M4.ElevatedPolicyState.Disabled;
            var status = new M3ServiceStatus(folder,()=>state);
            status.TryWrite("DesktopHostStarted",agentPid:123,sessionId:2);
            using var json = JsonDocument.Parse(File.ReadAllText(status.StatusPath));
            Assert.Equal(expected,json.RootElement.GetProperty("UacControlState").GetString());
            Assert.False(json.RootElement.GetProperty("SecureDesktopControlAvailable").GetBoolean());
            Assert.False(json.RootElement.GetProperty("SecureDesktopWorkerAvailable").GetBoolean());
            Assert.False(json.RootElement.GetProperty("ConsentPromptClassificationVerified").GetBoolean());
        }
        finally { if(Directory.Exists(folder)) Directory.Delete(folder,true); }
    }

    [Fact]
    public void StagedElevatedPolicyNeverAdvertisesSecureDesktopAvailability()
    {
        string folder = Path.Combine(Path.GetTempPath(), "TJRA-M4-Status-" + Guid.NewGuid().ToString("N"));
        try
        {
            var status = new M3ServiceStatus(folder, () => TJ.RemoteAccess.M4.ElevatedPolicyState.StagedNotActive);
            status.TryWrite("AgentAuthenticated", agentPid: 12, sessionId: 2);
            using var json = JsonDocument.Parse(File.ReadAllText(status.StatusPath));
            Assert.Equal("StagedNotActive", json.RootElement.GetProperty("ElevatedPolicyState").GetString());
            Assert.Equal("PrivilegedWorkerNotImplemented", json.RootElement.GetProperty("UacControlState").GetString());
            Assert.False(json.RootElement.GetProperty("SecureDesktopWorkerAvailable").GetBoolean());
            Assert.False(json.RootElement.GetProperty("ConsentPromptClassificationVerified").GetBoolean());
            Assert.False(json.RootElement.GetProperty("ElevatedTransportVerified").GetBoolean());
            Assert.False(json.RootElement.GetProperty("SecureDesktopControlAvailable").GetBoolean());
            Assert.False(json.RootElement.GetProperty("RemoteAccessEnabled").GetBoolean());
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }
}
