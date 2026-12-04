// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace TJ.RemoteAccess.Lab;

internal sealed class LabP2pDirectoryClient : IDisposable
{
    private readonly Uri _url;
    private readonly HttpClient _http;

    internal LabP2pDirectoryClient(string url, HttpMessageHandler? testHandler = null)
    {
        _url = LabIdDirectory.DirectoryUri(url);
        _http = new HttpClient(testHandler ?? new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false
        }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = LabP2pWire.MaxBody };
    }

    internal async Task<LabP2pSignal?> SendAsync(LabP2pSignal message, CancellationToken token)
    {
        using var result = await _http.PostAsJsonAsync(new Uri(_url, "/v1/p2p/" + message.Kind),
            message, token).ConfigureAwait(false);
        result.EnsureSuccessStatusCode();
        if (result.StatusCode == HttpStatusCode.NoContent) return null;
        return await result.Content.ReadFromJsonAsync<LabP2pSignal>(cancellationToken: token)
            .ConfigureAwait(false) ?? throw new InvalidDataException("Missing P2P response.");
    }
    public void Dispose() => _http.Dispose();
}

// Child's stdin/stdout are a private inherited pipe pair, not a listening port.
// Bounded control messages precede a raw ordered data stream. No passwords,
// desktop contents or private keys are passed as process arguments.
internal sealed class LabP2pPipe : Stream
{
    private readonly Process _child;
    private readonly Stream _in, _out;
    private int _disposed;
    private bool _ready;
    private readonly object _diagnosticLock = new();
    private readonly Queue<string> _states = new();
    private int? _exitCode;
    private bool _ownerStopRequested;
    // Store only fixed carrier state codes. Never retain arbitrary stderr,
    // SDP, addresses, credentials or TLS/application data.
    internal string Diagnostics
    {
        get { lock (_diagnosticLock)
            return "P2P states=" + (_states.Count == 0 ? "none" : string.Join(",",_states)) +
                "; engine exit=" + (_exitCode?.ToString() ?? "not observed") + (_ownerStopRequested ? " (owner stopped)" : ""); }
    }
    private void RecordState(string? value)
    {
        if (value is not ("TJRA_ICE new" or "TJRA_ICE checking" or "TJRA_ICE connected" or
            "TJRA_ICE completed" or "TJRA_ICE disconnected" or "TJRA_ICE failed" or "TJRA_ICE closed" or
            "TJRA_PEER new" or "TJRA_PEER connecting" or "TJRA_PEER connected" or
            "TJRA_PEER disconnected" or "TJRA_PEER failed" or "TJRA_PEER closed" or
            "TJRA_CHANNEL open" or "TJRA_CHANNEL closed" or "TJRA_CHANNEL error" or
            "TJRA_CARRIER read-ended" or "TJRA_CARRIER write-ended" or "TJRA_CARRIER canceled" or
            "TJRA_CARRIER read-timeout" or "TJRA_CARRIER write-timeout" or "direct P2P carrier stopped")) return;
        lock (_diagnosticLock)
        {
            if (_states.Count >= 12) _states.Dequeue();
            _states.Enqueue(value);
        }
    }
    private readonly record struct Control(string Kind, string Sdp = "", string Stun = "");
    internal static string EnginePath => Path.Combine(AppContext.BaseDirectory, "TJ.RemoteAccess.P2p.exe");
    internal static bool IsAvailable => File.Exists(EnginePath);

    internal LabP2pPipe()
    {
        if (!IsAvailable) throw new FileNotFoundException("External P2P engine is not installed.");
        _child = new Process { StartInfo = new ProcessStartInfo(EnginePath) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        }};
        try
        {
            if (!_child.Start()) throw new IOException("P2P engine could not start.");
            _child.ErrorDataReceived += (_, e) => RecordState(e.Data);
            _child.EnableRaisingEvents = true;
            _child.Exited += (_, _) => {
                try { lock (_diagnosticLock) _exitCode = _child.ExitCode; }
                catch (InvalidOperationException) { }
            };
            _child.BeginErrorReadLine();
            _in = _child.StandardInput.BaseStream;
            _out = _child.StandardOutput.BaseStream;
        }
        catch
        {
            try { if (!_child.HasExited) _child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            _child.Dispose();
            throw;
        }
    }

    internal static string ValidateStun(string stun)
    {
        if (stun is null || stun.Length is < 6 or > 255 ||
            !stun.StartsWith("stun:", StringComparison.Ordinal) ||
            !Uri.TryCreate("udp://" + stun[5..], UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 || uri.Port is < 1 or > 65535 ||
            uri.AbsolutePath != "/" || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            throw new InvalidDataException("Enter an approved IPv4 STUN server: stun:hostname:3478 (TURN prohibited).");
        return stun;
    }

    private async Task SendControl(Control value, CancellationToken stop)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > LabP2pWire.MaxBody) throw new InvalidDataException("Oversize P2P control.");
        byte[] len = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, bytes.Length);
        await _in.WriteAsync(len, stop).ConfigureAwait(false);
        await _in.WriteAsync(bytes, stop).ConfigureAwait(false);
        await _in.FlushAsync(stop).ConfigureAwait(false);
    }
    private async Task<Control> ReadControl(CancellationToken stop)
    {
        byte[] len = new byte[4];
        await _out.ReadExactlyAsync(len, stop).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32BigEndian(len);
        if (size is < 1 or > LabP2pWire.MaxBody) throw new InvalidDataException("Invalid P2P control length.");
        byte[] bytes = new byte[size];
        await _out.ReadExactlyAsync(bytes, stop).ConfigureAwait(false);
        return JsonSerializer.Deserialize<Control>(bytes);
    }
    internal async Task<string> CreateOffer(string stun, CancellationToken stop)
    {
        await SendControl(new("offer", Stun: ValidateStun(stun)), stop).ConfigureAwait(false);
        var response = await ReadControl(stop).ConfigureAwait(false);
        if (response.Kind != "offer") throw new IOException("P2P offer gathering failed.");
        LabP2pWire.ValidateSdp(response.Sdp);
        return response.Sdp;
    }
    internal async Task<string> CreateAnswer(string offer, string stun, CancellationToken stop)
    {
        LabP2pWire.ValidateSdp(offer);
        await SendControl(new("answer", offer, ValidateStun(stun)), stop).ConfigureAwait(false);
        var response = await ReadControl(stop).ConfigureAwait(false);
        if (response.Kind != "answer") throw new IOException("P2P answer gathering failed.");
        LabP2pWire.ValidateSdp(response.Sdp);
        return response.Sdp;
    }
    internal async Task ApplyAnswer(string answer, CancellationToken stop)
    {
        LabP2pWire.ValidateSdp(answer);
        await SendControl(new("answer", answer), stop).ConfigureAwait(false);
        await WaitReady(stop).ConfigureAwait(false);
    }
    internal async Task WaitReady(CancellationToken stop)
    {
        var response = await ReadControl(stop).ConfigureAwait(false);
        if (response.Kind != "direct") throw new IOException("No direct ICE route; relay is disabled.");
        _ready = true;
    }
    private void RequireReady() { if (!_ready || _disposed != 0) throw new IOException("P2P stream closed or not ready."); }
    public override bool CanRead => _ready && _disposed == 0;
    public override bool CanWrite => CanRead;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { RequireReady(); _in.Flush(); }
    public override Task FlushAsync(CancellationToken token) { RequireReady(); return _in.FlushAsync(token); }
    public override int Read(byte[] buffer,int offset,int count) { RequireReady(); return _out.Read(buffer,offset,count); }
    public override void Write(byte[] buffer,int offset,int count) { RequireReady(); _in.Write(buffer,offset,count); }
    public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default) { RequireReady(); return _out.ReadAsync(buffer,token); }
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default) { RequireReady(); return _in.WriteAsync(buffer,token); }
    public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed,1)==0)
        {
            // Terminate this child only; never terminate arbitrary processes.
            try
            {
                if (!_child.HasExited)
                {
                    lock (_diagnosticLock) _ownerStopRequested = true;
                    _child.Kill(entireProcessTree: true);
                }
                if (_child.WaitForExit(1000)) lock (_diagnosticLock) _exitCode = _child.ExitCode;
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            try { _in.Dispose(); }
            finally
            {
                try { _out.Dispose(); }
                finally { _child.Dispose(); }
            }
        }
        base.Dispose(disposing);
    }
}

internal static class LabP2pConnect
{
    // First-use password connections use a temporary signing identity for
    // signaling only; access is granted exclusively by existing inner TLS.
    internal static X509Certificate2 CreateViewerIdentity(bool interactive = false)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=TJRA P2P request", rsa,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (!interactive) return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddHours(1));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, true));
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var original = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddHours(1));
        // Schannel needs a temporary user key rather than an ephemeral RSA handle.
        // Never persist this identity or enroll it in the paired Viewer roster.
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        byte[] pfx = original.Export(X509ContentType.Pfx, secret);
        try { return X509CertificateLoader.LoadPkcs12(pfx, secret, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    internal static async Task<LabP2pPipe> ConnectAsync(string directory, string stun,
        string id, string serverPin, X509Certificate2 viewer, bool password,
        CancellationToken token, HttpMessageHandler? testHandler = null, bool interactive = false,
        Action<string>? progress = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(75));
        var stop = deadline.Token;
        string session = LabP2pWire.NewSession();
        string viewerPin = LabP2pWire.Pin(viewer);
        var pipe = new LabP2pPipe();
        using var kill = stop.Register(pipe.Dispose);
        using var client = new LabP2pDirectoryClient(directory, testHandler);
        string phase = "STUN / local ICE candidate gathering";
        void Report(string next) { phase = next; progress?.Invoke(next); }
        try
        {
            Report(phase);
            string offer = await pipe.CreateOffer(stun, stop).ConfigureAwait(false);
            if (interactive) offer = LabP2pWire.RestrictInteractiveSdp(offer);
            Report("Directory offer submission");
            await client.SendAsync(LabP2pWire.Sign(viewer, "offer", session, id,
                viewerPin, password, offer, DateTimeOffset.UtcNow, interactive), stop).ConfigureAwait(false);
            Report("Waiting for Server answer");
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stop).ConfigureAwait(false);
                var reply = await client.SendAsync(LabP2pWire.Sign(viewer, "fetch", session, id,
                    viewerPin, password, "", DateTimeOffset.UtcNow, interactive), stop).ConfigureAwait(false);
                if (reply is null) continue;
                var signer = LabP2pWire.Verify(reply, DateTimeOffset.UtcNow);
                if (signer.Pin != serverPin || reply.Session != session || reply.ServerId != id ||
                    reply.ViewerPin != viewerPin || reply.Password != password || reply.Interactive != interactive ||
                    reply.Kind is not ("answer" or "reject"))
                    throw new CryptographicException("Rendezvous reply identity mismatch.");
                if (reply.Kind == "reject") throw new IOException("Server rejected external connection.");
                Report("Direct ICE connectivity / data channel");
                await pipe.ApplyAnswer(interactive ? LabP2pWire.RestrictInteractiveSdp(reply.Sdp) : reply.Sdp,
                    stop).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                Report("Direct channel ready; starting TLS");
                return pipe;
            }
        }
        catch (Exception ex) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            pipe.Dispose();
            throw new TimeoutException("Direct P2P timeout at " + phase + ". Check STUN/UDP access and network isolation; relay is disabled.", ex);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        { pipe.Dispose(); throw new IOException("P2P failed at " + phase + ": " + ex.Message, ex); }
        catch { pipe.Dispose(); throw; }
    }

    internal static async Task PollAsync(string directory, string stun, X509Certificate2 server,
        Func<LabP2pSignal, CancellationToken, Task<bool>> approve,
        Func<LabP2pPipe, LabP2pSignal, CancellationToken, Task> accept,
        Action<string> log, CancellationToken stop, HttpMessageHandler? testHandler = null)
    {
        using var client = new LabP2pDirectoryClient(directory, testHandler);
        string pin = LabP2pWire.Pin(server), id = LabIdDirectory.IdFromPin(pin);
        using var gate = new SemaphoreSlim(3,3);
        var active = new List<Task>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                active.RemoveAll(t => t.IsCompleted);
                if (await gate.WaitAsync(0,stop).ConfigureAwait(false))
                {
                    bool handed = false;
                    try
                    {
                        var proof = LabP2pWire.Sign(server,"poll",LabP2pWire.NewSession(),id,
                            pin,false,"",DateTimeOffset.UtcNow);
                        var offer = await client.SendAsync(proof,stop).ConfigureAwait(false);
                        if (offer is not null)
                        {
                            LabP2pWire.Verify(offer,DateTimeOffset.UtcNow);
                            if (offer.Kind != "offer" || offer.ServerId != id)
                                throw new InvalidDataException("Unexpected offer.");
                            handed = true;
                            active.Add(Handle(offer));
                        }
                    }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    { log("P2P negotiation unavailable: " + ex.GetType().Name); }
                    finally { if (!handed) gate.Release(); }
                }
                await Task.Delay(TimeSpan.FromSeconds(4),stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await Task.WhenAll(active).ConfigureAwait(false); }

        async Task Handle(LabP2pSignal offer)
        {
            string phase = "Request received";
            void Report(string next) { phase = next; log("P2P: " + next); }
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                var remaining = TimeSpan.FromSeconds(offer.IssuedUnix + LabP2pWire.Lifetime -
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if (remaining <= TimeSpan.Zero) return;
                limit.CancelAfter(remaining < TimeSpan.FromSeconds(65) ?
                    remaining : TimeSpan.FromSeconds(65));
                Report("Request received; checking admission policy");
                if (!await approve(offer,limit.Token).ConfigureAwait(false))
                {
                    Report("Request rejected by admission policy");
                    await client.SendAsync(LabP2pWire.Sign(server,"reject",offer.Session,id,
                        offer.ViewerPin,offer.Password,"",DateTimeOffset.UtcNow,offer.Interactive),limit.Token).ConfigureAwait(false);
                    return;
                }
                limit.Token.ThrowIfCancellationRequested();
                using var pipe = new LabP2pPipe();
                using (limit.Token.Register(pipe.Dispose))
                {
                    Report("STUN / local ICE candidate gathering");
                    string answer = await pipe.CreateAnswer(offer.Interactive ?
                        LabP2pWire.RestrictInteractiveSdp(offer.Sdp) : offer.Sdp, stun, limit.Token).ConfigureAwait(false);
                    if (offer.Interactive) answer = LabP2pWire.RestrictInteractiveSdp(answer);
                    Report("Directory answer submission");
                    await client.SendAsync(LabP2pWire.Sign(server,"answer",offer.Session,id,
                        offer.ViewerPin,offer.Password,answer,DateTimeOffset.UtcNow,offer.Interactive),limit.Token).ConfigureAwait(false);
                    Report("Direct ICE connectivity / data channel");
                    await pipe.WaitReady(limit.Token).ConfigureAwait(false);
                    limit.Token.ThrowIfCancellationRequested();
                }
                Report("Direct channel ready; starting TLS and session authentication");
                using var close = stop.Register(pipe.Dispose);
                await accept(pipe,offer,stop).ConfigureAwait(false);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            { log("P2P connection ended at " + phase + ": " +
                (ex is OperationCanceledException ? "timeout/cancel" : ex.GetType().Name)); }
            catch (Exception) when (stop.IsCancellationRequested) { }
            finally { gate.Release(); }
        }
    }
}
