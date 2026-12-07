// SPDX-License-Identifier: GPL-2.0-or-later
// TJRA Lab framed binary protocol: only over mutually authenticated TLS.
using System.Buffers.Binary;
using System.IO;

namespace TJ.RemoteAccess.Lab;

internal enum LabMessage : byte
{
    Hello = 1, Welcome = 2, JpegFrame = 3, Key = 4,
    Pointer = 5, Status = 6, KeepAlive = 7,
    PasswordLogin = 8,
    FileOffer = 10, FileDecision = 11, FileChunk = 12,
    FileComplete = 13, FileResult = 14, FileRequest = 15,
    CaptureOptions = 16, Wheel = 17, RefreshFrame = 18,
    ClipboardSet = 19, ClipboardGet = 20, ClipboardText = 21, ClipboardDecision = 22,
    FileManagerRequest = 23, FileManagerReply = 24,
    FilePause = 25, FileResume = 26, FileAbort = 27,
    InteractiveStart = 28, InteractiveChallenge = 29, InteractiveResult = 30,
    DisplayOptions = 31, DisplayTiles = 32,
    ClipboardSyncRequest = 33, ClipboardSyncReply = 34
}
internal enum LabRole : byte { ViewOnly = 0, Controller = 1 }
internal enum LabDisplayMode : byte { Performance = 0, Balanced = 1, SharpText = 2, Lossless = 3 }
internal sealed record LabDisplaySettings(LabDisplayMode Mode, byte Quality, byte Fps)
{
    internal static LabDisplaySettings Legacy => new(LabDisplayMode.Performance,65,6);
    internal static LabDisplaySettings Stable => new(LabDisplayMode.Balanced,85,15);
    internal static LabDisplaySettings Sharp => new(LabDisplayMode.SharpText,90,12);
    internal bool UsesTiles => Mode is LabDisplayMode.SharpText or LabDisplayMode.Lossless;
    internal byte[] Encode()
    {
        if (!Enum.IsDefined(Mode)) throw new InvalidDataException("Invalid display mode.");
        LabWire.CaptureSettings(Quality,Fps);
        return [(byte)Mode,Quality,Fps];
    }
    internal static LabDisplaySettings Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 3) throw new InvalidDataException("Invalid display settings packet.");
        var settings=new LabDisplaySettings((LabDisplayMode)body[0],body[1],body[2]);
        settings.Encode();
        return settings;
    }
}
internal readonly record struct LabPacket(LabMessage Type, byte[] Payload);
internal readonly record struct LabWelcome(LabRole Role, int Width, int Height,
                                             int OriginX, int OriginY);

internal sealed class LabProtectedDesktopException : System.Security.Authentication.AuthenticationException
{
    internal const string UserMessage =
        "Remote Windows protected desktop (UAC or lock). Complete the prompt or unlock locally, then reconnect.";
    internal LabProtectedDesktopException() : base(UserMessage) { }
}

// Bounded recent latency samples. Never retain input values, image data or
// absolute event timestamps. Values are durations from a monotonic clock.
internal sealed class LabLatencyWindow
{
    internal const int Capacity=256;
    private readonly long[] samples=new long[Capacity];
    private int next,count;
    private readonly object sync=new();

    internal void Add(long microseconds)
    {
        if(microseconds<0)return;
        lock(sync)
        {
            samples[next]=microseconds;
            next=(next+1)%Capacity;
            count=Math.Min(count+1,Capacity);
        }
    }
    internal (int Count,long P95,long Max) Snapshot()
    {
        long[] copy;
        lock(sync)
        {
            copy=new long[count];
            Array.Copy(samples,copy,count);
        }
        if(copy.Length==0)return (0,0,0);
        Array.Sort(copy);
        int rank=(int)Math.Ceiling(copy.Length*0.95)-1;
        return (copy.Length,copy[rank],copy[^1]);
    }
    internal string Describe(string label)
    {
        var sample=Snapshot();
        return sample.Count==0?label+" n/a":
            FormattableString.Invariant($"{label} P95 {sample.P95/1000.0:F1} ms / max {sample.Max/1000.0:F1} ms (n={sample.Count})");
    }
}

// Per authenticated connection, never reused across reconnections.
// Monotonic time avoids false timeouts caused by wall-clock changes.
internal sealed class LabSessionHealth
{
    private readonly Func<long> clock;
    private readonly long started;
    private long lastRx, lastHeartbeat, pendingPing, lastEcho, rtt = -1;
    internal LabSessionHealth(bool heartbeatNegotiated, Func<long>? monotonicClock = null)
    {
        Negotiated=heartbeatNegotiated;
        clock=monotonicClock ?? (()=>Environment.TickCount64);
        started=lastRx=clock();
    }
    private string? ended;
    private int uiPending;
    private long displayBytes, decodedFrames, presentedFrames, coalescedFrames, decodeMicroseconds;
    private readonly LabLatencyWindow decodeLatency=new(), uiHandoffLatency=new(), inputWriteLatency=new();
    private long skippedPointerMoves;
    internal void DisplayPacket(int bytes) => Interlocked.Add(ref displayBytes,bytes);
    internal void DisplayDecoded(long microseconds)
    {
        Interlocked.Add(ref decodeMicroseconds,Math.Max(0,microseconds));
        decodeLatency.Add(microseconds);
        Interlocked.Increment(ref decodedFrames);
    }
    internal void DisplayPresented(long handoffMicroseconds)
    {
        uiHandoffLatency.Add(handoffMicroseconds);
        Interlocked.Increment(ref presentedFrames);
    }
    internal void InputWritten(long microseconds) => inputWriteLatency.Add(microseconds);
    internal void PointerMoveSkipped() => Interlocked.Increment(ref skippedPointerMoves);
    internal void DisplayCoalesced() => Interlocked.Increment(ref coalescedFrames);
    internal string DescribeDisplay()
    {
        long decoded=Interlocked.Read(ref decodedFrames), presented=Interlocked.Read(ref presentedFrames);
        double seconds=Math.Max(0.001,(clock()-started)/1000.0);
        double decodeMs=decoded==0?0:Interlocked.Read(ref decodeMicroseconds)/1000.0/decoded;
        return FormattableString.Invariant($"Display: {decoded} decoded, {presented} presented, {Interlocked.Read(ref coalescedFrames)} UI replacements; {presented/seconds:F1} presented updates/s (includes idle), mean decode {decodeMs:F1} ms, {Interlocked.Read(ref displayBytes)/1048576.0:F2} MiB image payload")+
            Environment.NewLine+decodeLatency.Describe("Decode")+"; "+uiHandoffLatency.Describe("UI handoff (not paint)")+
            Environment.NewLine+inputWriteLatency.Describe("Local TLS input write (not remote execution)")+
            "; busy pointer moves skipped="+Interlocked.Read(ref skippedPointerMoves).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    internal long RttMs => Interlocked.Read(ref rtt);
    internal bool TryQueueUi() => Interlocked.CompareExchange(ref uiPending,1,0)==0;
    internal void UiDone() => Interlocked.Exchange(ref uiPending,0);
    // Never silently retry an authentication/protocol rejection or an
    // ambiguous orderly EOF (the operator may have stopped the Server).
    internal static bool IsTransportFailure(Exception failure) =>
        failure is TimeoutException or System.Net.Sockets.SocketException ||
        failure is IOException && failure is not (InvalidDataException or EndOfStreamException) &&
            failure.InnerException is System.Net.Sockets.SocketException;
    internal bool Negotiated { get; }
    internal string? Ended => Volatile.Read(ref ended);
    internal bool EndOnce(string reason) => Interlocked.CompareExchange(ref ended,reason,null) is null;
    internal void Received() => Interlocked.Exchange(ref lastRx,clock());
    internal void HeartbeatReceived() => Interlocked.Exchange(ref lastHeartbeat,clock());
    internal byte[] Ping()
    {
        long now = clock();
        Interlocked.Exchange(ref pendingPing, now);
        byte[] data = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(data,now);
        return data;
    }
    internal bool AcceptEcho(ReadOnlySpan<byte> payload)
    {
        if (!Negotiated || payload.Length != 8) return false;
        long stamp = BinaryPrimitives.ReadInt64BigEndian(payload);
        long now = clock();
        // Older responses can occur when the stream is congested. Only
        // the newest outstanding probe produces an RTT sample.
        if (stamp <= 0 || stamp > now || stamp > Interlocked.Read(ref pendingPing)) return false;
        if (stamp <= Interlocked.Read(ref lastEcho)) return true; // duplicate: no new liveness
        Interlocked.Exchange(ref lastEcho,stamp);
        HeartbeatReceived();
        Interlocked.Exchange(ref rtt,now-stamp);
        return true;
    }
    internal double RxAgeSeconds => Math.Max(0,clock()-Interlocked.Read(ref lastRx))/1000.0;
    internal string State => RxAgeSeconds >= 15 ||
        (Negotiated && clock()-Math.Max(started,Interlocked.Read(ref lastHeartbeat)) >= 15000)
        ? "Delayed" : Negotiated && Interlocked.Read(ref lastHeartbeat)==0 ? "Checking" : "Healthy";
    internal string Describe()
    {
        long beat=Interlocked.Read(ref lastHeartbeat), latency=Interlocked.Read(ref rtt);
        return "duration="+((clock()-started)/1000)+"s; last rx="+RxAgeSeconds.ToString("F1")+
            "s ago; heartbeat="+(beat==0?"none":((clock()-beat)/1000)+"s ago")+
            "; RTT="+(latency<0?"n/a":latency+"ms")+"; "+(Negotiated?"health/1":"legacy");
    }
}

internal static class LabWire
{
    internal const int MaxFrameBytes = 6 * 1024 * 1024;
    internal const int MaxControlPacketBytes = 32;
    internal const byte Version = 1;
    internal const int MaxPasswordPacketBytes = 258;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Stream,TimeoutException> Deadlines = new();
    internal static TimeoutException? DeadlineFailure(Stream stream) => Deadlines.TryGetValue(stream,out var error) ? error : null;
    private static TimeoutException CloseOnDeadline(Stream stream,string message)
    {
        // Publish the actual timeout BEFORE aborting the underlying carrier.
        // The other direction can otherwise report only secondary EOF.
        var failure=Deadlines.GetValue(stream,_=>new TimeoutException(message));
        Abort(stream);
        return failure;
    }
    private sealed class WritePriority { internal int ControlWaiting; internal int BulkWaiting; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SemaphoreSlim,WritePriority> Priorities = new();
    internal static readonly TimeSpan SessionReadTimeout = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan SessionWriteTimeout = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    // TLS ALPN is optional: peers without this capability keep the original
    // empty KeepAlive and JPEG protocol. Never send an extension to them.
    internal static readonly System.Net.Security.SslApplicationProtocol HealthProtocol = new("tjra-health/1");
    internal static readonly System.Net.Security.SslApplicationProtocol DesktopStatusProtocol = new("tjra-health/2");
    internal static readonly System.Net.Security.SslApplicationProtocol DisplayProtocol = new("tjra-health/3");
    // Version 4 is negotiated only by ID peers that understand distinct
    // password/local acceptance. It retains the complete v3 display wire.
    internal static readonly System.Net.Security.SslApplicationProtocol DualAdmissionProtocol = new("tjra-health/4");
    // Clipboard opt-in is distinct for paired/IP and interactive ID admission.
    // Older peers keep the v3/v4 wire, including manual clipboard consent.
    internal static readonly System.Net.Security.SslApplicationProtocol ClipboardSyncProtocol = new("tjra-health/5");
    internal static readonly System.Net.Security.SslApplicationProtocol ClipboardSyncDualProtocol = new("tjra-health/6");
    internal static List<System.Net.Security.SslApplicationProtocol> HealthProtocols(bool desktopStatus = false, bool display = false, bool dualAdmission = false, bool clipboardSync = false) =>
        display && dualAdmission && clipboardSync ? [ClipboardSyncDualProtocol, DualAdmissionProtocol, DisplayProtocol, DesktopStatusProtocol, HealthProtocol] :
        display && clipboardSync ? [ClipboardSyncProtocol, DisplayProtocol, DesktopStatusProtocol, HealthProtocol] :
        display && dualAdmission ? [DualAdmissionProtocol, DisplayProtocol, DesktopStatusProtocol, HealthProtocol] :
        display ? [DisplayProtocol, DesktopStatusProtocol, HealthProtocol] :
        desktopStatus ? [DesktopStatusProtocol, HealthProtocol] : [HealthProtocol];
    internal static bool HasDualAdmission(System.Net.Security.SslApplicationProtocol protocol) =>
        protocol == DualAdmissionProtocol || protocol == ClipboardSyncDualProtocol;
    internal static bool HasClipboardSync(System.Net.Security.SslApplicationProtocol protocol) =>
        protocol == ClipboardSyncProtocol || protocol == ClipboardSyncDualProtocol;
    internal static bool HasDisplay(System.Net.Security.SslApplicationProtocol protocol) =>
        protocol == DisplayProtocol || HasDualAdmission(protocol) || HasClipboardSync(protocol);
    internal static bool HasDesktopStatus(System.Net.Security.SslApplicationProtocol protocol) =>
        protocol == DesktopStatusProtocol || HasDisplay(protocol);
    internal static bool HasHeartbeat(System.Net.Security.SslApplicationProtocol protocol) =>
        protocol == HealthProtocol || HasDesktopStatus(protocol);

    // A fixed, non-privileged status code, never a request for elevated input.
    internal const byte ProtectedDesktopStatus = 1;
    internal static void ValidateProtectedDesktopStatus(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 1 || payload[0] != ProtectedDesktopStatus)
            throw new InvalidDataException("Invalid protected desktop status.");
    }

    // The status is never a grant, including during initial admission.
    internal static void ThrowIfProtectedDesktopStatus(LabPacket packet,
        System.Net.Security.SslApplicationProtocol protocol)
    {
        if (packet.Type != LabMessage.Status) return;
        if (!HasDesktopStatus(protocol))
            throw new InvalidDataException("Unexpected desktop status packet.");
        ValidateProtectedDesktopStatus(packet.Payload);
        throw new LabProtectedDesktopException();
    }


    internal static async Task TrySendProtectedDesktopStatusAsync(System.Net.Security.SslStream tls,
        SemaphoreSlim writer, CancellationToken stop)
    {
        try
        {
            if (!HasDesktopStatus(tls.NegotiatedApplicationProtocol) || stop.IsCancellationRequested)
                return;
            // Best effort, with no queue behind busy file/video writers.
            await WritePacketAsync(tls, writer, LabMessage.Status, new byte[] { ProtectedDesktopStatus },
                stop, true, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or
            InvalidOperationException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            // Never keep an invalidated session alive to deliver a diagnostic.
        }
    }
    internal static string RunningVersion =>
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "unknown";

    internal static Task WriteAsync(Stream stream, SemaphoreSlim writeMutex,
                                    LabMessage type, ReadOnlyMemory<byte> body,
                                    CancellationToken stop) =>
        WritePacketAsync(stream, writeMutex, type, body, stop, false, SessionWriteTimeout);

    // Frames are expendable. Never queue a frame behind control/file/heartbeat
    // writes; the shared capture store will supply the newest frame next time.
    internal static Task<bool> TryWriteLatestFrameAsync(Stream stream, SemaphoreSlim writeMutex,
        ReadOnlyMemory<byte> body, CancellationToken stop) =>
        WritePacketAsync(stream, writeMutex, LabMessage.JpegFrame, body, stop, true, SessionWriteTimeout);

    // Coalesce pure pointer movement at a busy transport boundary. Button
    // transitions and key events still use the reliable ordered control path.
    internal static Task<bool> TryWritePointerMoveAsync(Stream stream, SemaphoreSlim writeMutex,
        ReadOnlyMemory<byte> body, CancellationToken stop) =>
        WritePacketAsync(stream,writeMutex,LabMessage.Pointer,body,stop,true,SessionWriteTimeout);

    internal static Task<bool> TryWriteDisplayTilesAsync(Stream stream, SemaphoreSlim writeMutex,
        ReadOnlyMemory<byte> body, CancellationToken stop) =>
        WritePacketAsync(stream, writeMutex, LabMessage.DisplayTiles, body, stop, true, SessionWriteTimeout);

    internal static async Task<bool> WritePacketAsync(Stream stream, SemaphoreSlim writeMutex,
        LabMessage type, ReadOnlyMemory<byte> body, CancellationToken stop, bool skipBusy, TimeSpan timeout)
    {
        int size = checked(body.Length + 1);
        if (size > MaxFrameBytes) throw new InvalidDataException("Outgoing packet too large.");
        var header = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), size);
        header[4] = (byte)type;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(timeout);
        bool acquired = false, counted = false;
        bool bulk = type == LabMessage.FileChunk;
        var priority = Priorities.GetValue(writeMutex,_=>new WritePriority());
        Task? pending = null;
        try
        {
            if (skipBusy)
            {
                if (Volatile.Read(ref priority.ControlWaiting)>0 || Volatile.Read(ref priority.BulkWaiting)>0 ||
                    !writeMutex.Wait(0, deadline.Token)) return false;
                acquired = true;
            }
            else
            {
                if (bulk) Interlocked.Increment(ref priority.BulkWaiting);
                else Interlocked.Increment(ref priority.ControlWaiting);
                counted = true;
                while (true)
                {
                    await writeMutex.WaitAsync(deadline.Token).ConfigureAwait(false);
                    acquired = true;
                    if (!bulk || Volatile.Read(ref priority.ControlWaiting)==0) break;
                    // Yield a FILE CHUNK before starting it, never preempt a
                    // partially transmitted TLS packet. Control/heartbeat can
                    // take the next opportunity even under bulk transfer.
                    writeMutex.Release();
                    acquired = false;
                    await Task.Delay(1,deadline.Token).ConfigureAwait(false);
                }
                if (bulk) Interlocked.Decrement(ref priority.BulkWaiting);
                else Interlocked.Decrement(ref priority.ControlWaiting);
                counted = false;
            }
            pending = WriteLockedAsync(stream, header, body, deadline.Token);
            await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw CloseOnDeadline(stream,"Packet write deadline (" + type + ", " + timeout.TotalSeconds + "s).");
        }
        catch
        {
            if (acquired) Abort(stream);
            throw;
        }
        finally
        {
            Observe(pending);
            if (counted)
            {
                if (bulk) Interlocked.Decrement(ref priority.BulkWaiting);
                else Interlocked.Decrement(ref priority.ControlWaiting);
            }
            if (acquired) writeMutex.Release();
        }
    }

    private static async Task WriteLockedAsync(Stream stream, byte[] header,
        ReadOnlyMemory<byte> body, CancellationToken stop)
    {
        // Serialized under one lock; no duplicate multi-megabyte JPEG.
        await stream.WriteAsync(header, stop).ConfigureAwait(false);
        if (!body.IsEmpty)
            await stream.WriteAsync(body, stop).ConfigureAwait(false);
        await stream.FlushAsync(stop).ConfigureAwait(false);
    }

    internal static async Task<LabPacket> ReadSessionAsync(Stream stream, CancellationToken stop,
        int maxPacketBytes = MaxFrameBytes, TimeSpan? timeout = null)
    {
        var limit = timeout ?? SessionReadTimeout;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(limit);
        var pending = ReadAsync(stream, deadline.Token, maxPacketBytes);
        try { return await pending.WaitAsync(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw CloseOnDeadline(stream,"Packet receive deadline (" + limit.TotalSeconds + "s).");
        }
        catch (OperationCanceledException) { Abort(stream); throw; }
        finally { Observe(pending); }
    }

    private static void Observe(Task? pending)
    {
        if (pending is not null)
            _ = pending.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private static void Abort(Stream stream)
    {
        try { stream.Dispose(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    internal static async Task<LabPacket> ReadAsync(Stream stream, CancellationToken stop,
                                                   int maxPacketBytes = MaxFrameBytes)
    {
        if (maxPacketBytes is < 1 or > MaxFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(maxPacketBytes));
        var lengthBytes = new byte[4];
        await stream.ReadExactlyAsync(lengthBytes, stop).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
        if (length < 1 || length > maxPacketBytes)
            throw new InvalidDataException("Incoming packet size is invalid.");
        // Read the tag separately so a JPEG payload is allocated only once.
        var tag = new byte[1];
        await stream.ReadExactlyAsync(tag, stop).ConfigureAwait(false);
        var payload = new byte[length - 1];
        await stream.ReadExactlyAsync(payload, stop).ConfigureAwait(false);
        return new LabPacket((LabMessage)tag[0], payload);
    }

    internal static byte[] PasswordLogin(string password)
    {
        if (!ValidPassword(password))
            throw new InvalidDataException("Invalid password length or characters.");
        byte[] secret = System.Text.Encoding.UTF8.GetBytes(password);
        try
        {
            var body = new byte[secret.Length + 1];
            body[0] = Version;
            secret.CopyTo(body.AsSpan(1));
            return body;
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret); }
    }

    internal static string ParsePasswordLogin(ReadOnlySpan<byte> payload)
    {
        if (payload.Length is < 7 or > 257 || payload[0] != Version)
            throw new InvalidDataException("Malformed password login packet.");
        try
        {
            var password = new System.Text.UTF8Encoding(false, true).GetString(payload[1..]);
            if (!ValidPassword(password))
                throw new InvalidDataException("Password policy rejected packet.");
            return password;
        }
        catch (System.Text.DecoderFallbackException ex)
        {
            throw new InvalidDataException("Password payload is not valid UTF-8.", ex);
        }
    }

    internal static bool ValidPassword(string? password) =>
        password is { Length: >= 6 and <= 128 } &&
        !password.Any(char.IsControl) &&
        System.Text.Encoding.UTF8.GetByteCount(password) <= 256;

    internal static byte[] Welcome(LabWelcome value)
    {
        var result = new byte[17];
        result[0] = (byte)value.Role;
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(1, 4), value.Width);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(5, 4), value.Height);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(9, 4), value.OriginX);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(13, 4), value.OriginY);
        return result;
    }

    internal static LabWelcome ParseWelcome(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 17 || bytes[0] > (byte)LabRole.Controller)
            throw new InvalidDataException("Invalid server welcome.");
        int w = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(1, 4));
        int h = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(5, 4));
        if (w < 1 || w > 16000 || h < 1 || h > 16000)
            throw new InvalidDataException("Invalid remote desktop dimensions.");
        return new LabWelcome((LabRole)bytes[0], w, h,
            BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(9, 4)),
            BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(13, 4)));
    }

    internal static byte[] Key(ushort virtualKey, bool pressed)
    {
        var bytes = new byte[3];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0, 2), virtualKey);
        bytes[2] = pressed ? (byte)1 : (byte)0;
        return bytes;
    }

    internal static (ushort Key, bool Pressed) ParseKey(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 3 || bytes[2] > 1)
            throw new InvalidDataException("Invalid keyboard input.");
        ushort key = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(0, 2));
        if (key == 0 || key > 254)
            throw new InvalidDataException("Invalid virtual-key code.");
        return (key, bytes[2] == 1);
    }

    internal static byte[] CaptureSettings(byte jpegQuality, byte framesPerSecond)
    {
        if (jpegQuality is < 25 or > 90 || framesPerSecond is < 2 or > 20)
            throw new InvalidDataException("Invalid capture quality or frame rate.");
        return new[] { jpegQuality, framesPerSecond };
    }
    internal static (byte Quality, byte Fps) ParseCaptureSettings(ReadOnlySpan<byte> data)
    {
        if (data.Length != 2) throw new InvalidDataException("Invalid capture settings packet.");
        CaptureSettings(data[0], data[1]);
        return (data[0], data[1]);
    }
    internal static byte[] Wheel(short delta)
    {
        if (delta == 0 || delta is < -1200 or > 1200)
            throw new InvalidDataException("Invalid wheel delta.");
        var result = new byte[2];
        BinaryPrimitives.WriteInt16BigEndian(result, delta);
        return result;
    }
    internal static short ParseWheel(ReadOnlySpan<byte> data)
    {
        if (data.Length != 2) throw new InvalidDataException("Invalid wheel packet.");
        short delta = BinaryPrimitives.ReadInt16BigEndian(data);
        if (delta == 0 || delta is < -1200 or > 1200)
            throw new InvalidDataException("Invalid wheel delta.");
        return delta;
    }

    // A full-screen refresh uses the authenticated session and has no payload.
    // View-only clients may request a new frame, but never gain input rights.
    internal static void ValidateRefreshFrame(ReadOnlySpan<byte> data)
    {
        if (!data.IsEmpty) throw new InvalidDataException("Invalid refresh request.");
    }

    // Cursor position is normalized to 0..65535 across the entire virtual
    // Windows desktop; the server maps it to its own screen coordinates.
    internal static byte[] Pointer(ushort normalizedX, ushort normalizedY, byte buttons)
    {
        if ((buttons & ~7) != 0) throw new InvalidDataException("Invalid mouse buttons.");
        var bytes = new byte[5];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0, 2), normalizedX);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2, 2), normalizedY);
        bytes[4] = buttons;
        return bytes;
    }
    internal static (ushort X, ushort Y, byte Buttons) ParsePointer(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 5 || (bytes[4] & ~7) != 0)
            throw new InvalidDataException("Invalid pointer message.");
        return (
            BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(0, 2)),
            BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(2, 2)), bytes[4]);
    }
}
