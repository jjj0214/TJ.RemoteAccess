// SPDX-License-Identifier: GPL-2.0-or-later
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class LabInteractiveAuthTests
{
    [Fact]
    public async Task ConcurrentLocalAndPasswordDecisionsHaveExactlyOneWinner()
    {
        for (int i = 0; i < 100; i++)
        {
            var decision = new LabInteractiveDecision();
            bool[] won = await Task.WhenAll(
                Task.Run(() => decision.TryLocal(LabRole.ViewOnly)),
                Task.Run(() => decision.TryPassword(new LabInteractiveGrant(LabRole.Controller, "test"))),
                Task.Run(() => decision.TryLocal(null)));
            Assert.Equal(1, won.Count(x => x));
            var result = await decision.Completion;
            Assert.False(decision.TryLocal(LabRole.Controller));
            Assert.False(decision.TryPassword(new LabInteractiveGrant(LabRole.Controller, "test")));
            Assert.Equal(result, await decision.Completion);
        }
    }

    [Fact]
    public async Task ProductionTemporaryViewerIdentityCompletesPinnedTlsBeforeInteractiveAdmission()
    {
        using var serverRsa = System.Security.Cryptography.RSA.Create(2048);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=localhost", serverRsa, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension(
            new System.Security.Cryptography.OidCollection { new System.Security.Cryptography.Oid(LabCertificates.ServerEku) }, true));
        using var original = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddHours(1));
        var secret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        byte[] bytes = original.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, secret);
        using var server = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(bytes, secret,
            System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.UserKeySet);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
        using var viewer = LabP2pConnect.CreateViewerIdentity(interactive: true);
        string serverPin = LabP2pWire.Pin(server), viewerPin = LabP2pWire.Pin(viewer);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, stop.Token);
        using var peer = await listener.AcceptTcpClientAsync(stop.Token);
        using var serverTls = new System.Net.Security.SslStream(peer.GetStream(), false);
        using var viewerTls = new System.Net.Security.SslStream(client.GetStream(), false);
        var serverHandshake = serverTls.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions
        {
            ServerCertificate = server, ClientCertificateRequired = true,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
                LabCertificates.ValidatePinned(cert, viewerPin, LabCertificates.ClientEku)
        }, stop.Token);
        var viewerHandshake = viewerTls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            ClientCertificates = new System.Security.Cryptography.X509Certificates.X509CertificateCollection { viewer },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
                LabCertificates.ValidatePinned(cert, serverPin, LabCertificates.ServerEku)
        }, stop.Token);
        await Task.WhenAll(serverHandshake, viewerHandshake);
        Assert.True(serverTls.IsMutuallyAuthenticated);
        Assert.True(viewerTls.IsEncrypted);
        var pending = LabInteractiveAuth.AuthenticateServerAsync(serverTls, true, (_, _) => { },
            pw => pw == "123456" ? new LabInteractiveGrant(LabRole.ViewOnly, "test-verifier") : null, stop.Token);
        using var mutex = new SemaphoreSlim(1, 1);
        await LabWire.WriteAsync(viewerTls, mutex, LabMessage.InteractiveStart, ReadOnlyMemory<byte>.Empty, stop.Token);
        Assert.Equal(LabMessage.InteractiveChallenge, (await LabWire.ReadAsync(viewerTls, stop.Token)).Type);
        Assert.False(pending.IsCompleted);
        await LabWire.WriteAsync(viewerTls, mutex, LabMessage.PasswordLogin, LabWire.PasswordLogin("123456"), stop.Token);
        Assert.Equal(new byte[] { LabInteractiveAuth.Accept }, (await LabWire.ReadAsync(viewerTls, stop.Token)).Payload);
        await LabWire.WriteAsync(viewerTls, mutex, LabMessage.Hello, new byte[] { LabWire.Version }, stop.Token);
        Assert.Equal(LabRole.ViewOnly, (await pending).Grant.Role);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly TcpClient _viewer, _server;
        private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(8));
        private readonly SemaphoreSlim _write = new(1, 1);
        internal LabInteractiveDecision Approval { get; private set; } = null!;
        internal readonly TaskCompletionSource PromptClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<LabInteractiveAdmission> Admission { get; private set; } = null!;
        private Harness(TcpClient viewer, TcpClient server) { _viewer = viewer; _server = server; }
        internal static async Task<Harness> Create(bool passwordAvailable = true, TimeSpan? timeout = null,
            Func<string, LabInteractiveGrant?>? verify = null, bool passwordRequired = false, bool reportMethod = false)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var server = await listener.AcceptTcpClientAsync();
            var h = new Harness(client, server);
            h.Admission = LabInteractiveAuth.AuthenticateServerAsync(server.GetStream(), passwordAvailable,
                (decision, ct) => {
                    h.Approval = decision;
                    ct.Register(() => h.PromptClosed.TrySetResult());
                },
                verify ?? (pw => pw == "123456" ? new LabInteractiveGrant(LabRole.Controller, "test-verifier") : null),
                h._stop.Token, timeout, passwordRequired, reportMethod);
            return h;
        }
        internal async Task Start(bool passwordAvailable = true, bool reportMethod = false)
        {
            await Send(LabMessage.InteractiveStart, []);
            var challenge = await Read();
            Assert.Equal(LabMessage.InteractiveChallenge, challenge.Type);
            Assert.Equal(reportMethod ? new byte[] { passwordAvailable ? (byte)1 : (byte)0, 1 } : new byte[] { passwordAvailable ? (byte)1 : (byte)0 }, challenge.Payload);
        }
        internal Task Send(LabMessage kind, byte[] bytes) =>
            LabWire.WriteAsync(_viewer.GetStream(), _write, kind, bytes, _stop.Token);
        internal Task<LabPacket> Read() => LabWire.ReadAsync(_viewer.GetStream(), _stop.Token, LabWire.MaxControlPacketBytes);
        internal async Task Result(byte expected)
        {
            var result = await Read();
            Assert.Equal(LabMessage.InteractiveResult, result.Type);
            Assert.Equal(new byte[] { expected }, result.Payload);
        }
        internal async Task<LabInteractiveAdmission> Finish()
        {
            await Send(LabMessage.Hello, [LabWire.Version]);
            return await Admission.WaitAsync(_stop.Token);
        }
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel(); _viewer.Dispose(); _server.Dispose();
            try { await Admission; } catch (Exception) { }
            _write.Dispose(); _stop.Dispose();
        }
    }

    [Fact]
    public async Task RequiredPasswordDoesNotOpenApprovalPrompt()
    {
        await using var h=await Harness.Create(passwordRequired:true);
        await h.Start();
        Assert.Null(h.Approval);
        await h.Send(LabMessage.PasswordLogin,LabWire.PasswordLogin("wrong1"));
        await h.Result(LabInteractiveAuth.Retry);
        Assert.Null(h.Approval);
        Assert.False(h.Admission.IsCompleted);
        await h.Send(LabMessage.PasswordLogin,LabWire.PasswordLogin("123456"));
        await h.Result(LabInteractiveAuth.Accept);
        Assert.Equal("test-verifier",(await h.Finish()).Grant.PasswordVerifier);
    }

    [Fact]
    public async Task RequiredButThrottledPasswordNeverFallsBackToApproval()
    {
        await using var h=await Harness.Create(passwordAvailable:false,passwordRequired:true);
        await h.Start(false);
        await h.Result(LabInteractiveAuth.Reject);
        Assert.Null(h.Approval);
        await Assert.ThrowsAsync<AuthenticationException>(async()=>await h.Admission);
    }

    [Fact]
    public async Task RequiredPasswordFiveFailuresEndAdmissionWithoutApproval()
    {
        await using var h=await Harness.Create(passwordRequired:true);
        await h.Start();
        for(int i=0;i<5;i++)
        {
            await h.Send(LabMessage.PasswordLogin,LabWire.PasswordLogin("wrong1"));
            await h.Result(i==4?LabInteractiveAuth.Reject:LabInteractiveAuth.Retry);
        }
        Assert.Null(h.Approval);
        await Assert.ThrowsAsync<AuthenticationException>(async()=>await h.Admission);
    }

    [Fact]
    public async Task DualAdmissionReportsPasswordAndClosesApprovalPrompt()
    {
        await using var h=await Harness.Create(reportMethod:true);
        await h.Start(reportMethod:true);
        Assert.NotNull(h.Approval);
        await h.Send(LabMessage.PasswordLogin,LabWire.PasswordLogin("123456"));
        await h.Result(LabInteractiveAuth.AcceptPassword);
        await h.PromptClosed.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal("test-verifier",(await h.Finish()).Grant.PasswordVerifier);
        Assert.False(h.Approval.TryLocal(LabRole.ViewOnly));
    }

    [Fact]
    public async Task DualAdmissionDistinguishesLocalApprovalFromLatePassword()
    {
        await using var h=await Harness.Create(reportMethod:true);
        await h.Start(reportMethod:true);
        await h.Send(LabMessage.PasswordLogin,LabWire.PasswordLogin("wrong1"));
        await h.Result(LabInteractiveAuth.Retry);
        Assert.True(h.Approval.TryLocal(LabRole.ViewOnly));
        await h.Result(LabInteractiveAuth.AcceptLocal);
        await h.Send(LabMessage.PasswordLogin,LabWire.PasswordLogin("123456"));
        var admission=await h.Finish();
        Assert.Null(admission.Grant.PasswordVerifier);
        Assert.Equal(LabRole.ViewOnly,admission.Grant.Role);
    }

    [Fact]
    public async Task DualAdmissionWithNoPasswordStillRequiresApproval()
    {
        await using var h=await Harness.Create(passwordAvailable:false,reportMethod:true);
        await h.Start(passwordAvailable:false,reportMethod:true);
        Assert.False(h.Admission.IsCompleted);
        Assert.True(h.Approval.TryLocal(LabRole.Controller));
        await h.Result(LabInteractiveAuth.AcceptLocal);
        Assert.Equal(LabRole.Controller,(await h.Finish()).Grant.Role);
    }

    [Fact]
    public async Task CorrectSixCharacterPasswordClosesPromptBeforeHello()
    {
        await using var h = await Harness.Create();
        await h.Start();
        await h.Send(LabMessage.PasswordLogin, LabWire.PasswordLogin("123456"));
        await h.Result(LabInteractiveAuth.Accept);
        await h.PromptClosed.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(h.Admission.IsCompleted);
        var result = await h.Finish();
        Assert.Equal("test-verifier", result.Grant.PasswordVerifier);
        Assert.Equal(LabRole.Controller, result.Grant.Role);
    }

    [Fact]
    public async Task NoPasswordNeedsLocalApprovalAndHonorsViewOnly()
    {
        await using var h = await Harness.Create(false);
        await h.Start(false);
        Assert.False(h.Admission.IsCompleted);
        Assert.True(h.Approval.TryLocal(LabRole.ViewOnly));
        await h.Result(LabInteractiveAuth.Accept);
        var result = await h.Finish();
        Assert.Null(result.Grant.PasswordVerifier);
        Assert.Equal(LabRole.ViewOnly, result.Grant.Role);
    }

    [Fact]
    public async Task WrongPasswordDoesNotAdmitAndLaterApprovalWorks()
    {
        await using var h = await Harness.Create();
        await h.Start();
        await h.Send(LabMessage.PasswordLogin, LabWire.PasswordLogin("wrong1"));
        await h.Result(LabInteractiveAuth.Retry);
        Assert.False(h.Admission.IsCompleted);
        Assert.True(h.Approval.TryLocal(LabRole.Controller));
        await h.Result(LabInteractiveAuth.Accept);
        Assert.Null((await h.Finish()).Grant.PasswordVerifier);
    }

    [Fact]
    public async Task ExplicitRejectionIsTerminal()
    {
        await using var h = await Harness.Create();
        await h.Start();
        Assert.True(h.Approval.TryLocal(null));
        await h.Result(LabInteractiveAuth.Reject);
        await Assert.ThrowsAsync<AuthenticationException>(async () => await h.Admission);
    }

    [Fact]
    public async Task FiveWrongAttemptsDisablePasswordButKeepApproval()
    {
        await using var h = await Harness.Create();
        await h.Start();
        for (int i = 0; i < 5; i++)
        {
            await h.Send(LabMessage.PasswordLogin, LabWire.PasswordLogin("wrong1"));
            await h.Result(i == 4 ? LabInteractiveAuth.PasswordUnavailable : LabInteractiveAuth.Retry);
        }
        Assert.False(h.Admission.IsCompleted);
        Assert.True(h.Approval.TryLocal(LabRole.ViewOnly));
        await h.Result(LabInteractiveAuth.Accept);
        Assert.Equal(LabRole.ViewOnly, (await h.Finish()).Grant.Role);
    }

    [Fact]
    public async Task HelloAndInputBeforeAuthorizationAreRejected()
    {
        await using var h = await Harness.Create();
        await h.Start();
        await h.Send(LabMessage.Hello, [LabWire.Version]);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await h.Admission);
    }

    [Fact]
    public async Task ApprovalBeforeLatePasswordDoesNotReadTwoStreamsOrGrantTwice()
    {
        await using var h = await Harness.Create();
        await h.Start();
        Assert.True(h.Approval.TryLocal(LabRole.ViewOnly));
        await h.Result(LabInteractiveAuth.Accept);
        await h.Send(LabMessage.PasswordLogin, LabWire.PasswordLogin("123456"));
        var result = await h.Finish();
        Assert.Equal(LabRole.ViewOnly, result.Grant.Role);
        Assert.Null(result.Grant.PasswordVerifier);
    }

    [Fact]
    public async Task TimeoutCancelsPromptAndNeverAdmits()
    {
        await using var h = await Harness.Create(timeout: TimeSpan.FromSeconds(1));
        await h.Start();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await h.Admission);
        await h.PromptClosed.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task RejectionDuringPasswordVerificationWins()
    {
        Harness? h = null;
        await using var instance = await Harness.Create(verify: pw => {
            h!.Approval.TryLocal(null);
            return new LabInteractiveGrant(LabRole.Controller, "test-verifier");
        });
        h = instance;
        await h.Start();
        await h.Send(LabMessage.PasswordLogin, LabWire.PasswordLogin("123456"));
        await h.Result(LabInteractiveAuth.Reject);
        await Assert.ThrowsAsync<AuthenticationException>(async () => await h.Admission);
    }
}
