// SPDX-License-Identifier: GPL-2.0-or-later
// Bounds and cancellation regression tests for the authenticated Lab channel.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class LabTransportLimitsTests
{
    [Fact]
    public async Task OversizedControlHeaderFailsBeforeAllocatingPayload()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, LabWire.MaxControlPacketBytes + 1);
        using var input = new MemoryStream(header);
        await Assert.ThrowsAsync<InvalidDataException>(
            async () => await LabWire.ReadAsync(input, CancellationToken.None,
                                                 LabWire.MaxControlPacketBytes));
        Assert.Equal(4, input.Position);
    }

    [Fact]
    public async Task ControlLimitAcceptsWellFormedHello()
    {
        using var output = new MemoryStream();
        using var writer = new SemaphoreSlim(1);
        await LabWire.WriteAsync(output, writer, LabMessage.Hello,
                                 new byte[] { LabWire.Version }, CancellationToken.None);
        output.Position = 0;
        var hello = await LabWire.ReadAsync(output, CancellationToken.None,
                                             LabWire.MaxControlPacketBytes);
        Assert.Equal(LabMessage.Hello, hello.Type);
        Assert.Equal(new byte[] { LabWire.Version }, hello.Payload);
    }

    [Fact]
    public async Task MalformedControlFrameWithinLimitStillRejectsTruncation()
    {
        var packet = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(0, 4), 10);
        packet[4] = (byte)LabMessage.Pointer;
        using var input = new MemoryStream(packet);
        await Assert.ThrowsAsync<EndOfStreamException>(
            async () => await LabWire.ReadAsync(input, CancellationToken.None,
                                                 LabWire.MaxControlPacketBytes));
    }

    [Fact]
    public async Task RejectsImpossiblePacketLimits()
    {
        using var input = new MemoryStream();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await LabWire.ReadAsync(input, CancellationToken.None, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await LabWire.ReadAsync(input, CancellationToken.None,
                                                 LabWire.MaxFrameBytes + 1));
    }

    [Fact]
    public async Task FrameTransportRetainsFullJpegCapacity()
    {
        using var wire = new MemoryStream();
        using var mutex = new SemaphoreSlim(1);
        var jpeg = RandomNumberGenerator.GetBytes(4096);
        await LabWire.WriteAsync(wire, mutex, LabMessage.JpegFrame,
                                 jpeg, CancellationToken.None);
        wire.Position = 0;
        var received = await LabWire.ReadAsync(wire, CancellationToken.None);
        Assert.Equal(LabMessage.JpegFrame, received.Type);
        Assert.Equal(jpeg, received.Payload);
    }

    [Fact]
    public async Task BlockingSocketReadCancelsWithoutAnotherNetworkPacket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var sender = new TcpClient();
        await sender.ConnectAsync(IPAddress.Loopback,
            ((IPEndPoint)listener.LocalEndpoint).Port);
        using var receiver = await listener.AcceptTcpClientAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await LabWire.ReadAsync(receiver.GetStream(), timeout.Token,
                                                 LabWire.MaxControlPacketBytes));
    }
[Fact]
    public async Task FrameEncodingIsByteCompatibleWithPreviousLabProtocol()
    {
        using var wire = new MemoryStream();
        using var writer = new SemaphoreSlim(1);
        await LabWire.WriteAsync(wire, writer, LabMessage.Key,
            LabWire.Key(0x41, pressed: true), CancellationToken.None);
        Assert.Equal(new byte[] { 0, 0, 0, 4, (byte)LabMessage.Key, 0, 0x41, 1 },
                     wire.ToArray());
    }

    [Fact]
    public async Task ConcurrentWritersCannotInterleaveHeaderAndBody()
    {
        using var wire = new MemoryStream();
        using var writer = new SemaphoreSlim(1);
        const int count = 40;
        await Task.WhenAll(Enumerable.Range(0, count).Select(i =>
            LabWire.WriteAsync(wire, writer, LabMessage.Status,
                new[] { (byte)i }, CancellationToken.None)));
        wire.Position = 0;
        var seen = new HashSet<int>();
        for (int i = 0; i < count; ++i)
        {
            var packet = await LabWire.ReadAsync(wire, CancellationToken.None,
                                                 LabWire.MaxControlPacketBytes);
            Assert.Equal(LabMessage.Status, packet.Type);
            Assert.Single(packet.Payload);
            Assert.True(seen.Add(packet.Payload[0]));
        }
        Assert.Equal(count, seen.Count);
        Assert.Equal(wire.Length, wire.Position);
    }
    [Fact]
    public async Task ReceiveDeadlineClosesNonCooperativeTransportAndPreservesCause()
    {
        using var stream=new StalledTransport();
        var failure=await Assert.ThrowsAsync<TimeoutException>(()=>LabWire.ReadSessionAsync(stream,
            CancellationToken.None,timeout:TimeSpan.FromMilliseconds(120)));
        Assert.True(stream.Closed);
        Assert.Same(failure,LabWire.DeadlineFailure(stream));
        Assert.Contains("receive deadline",failure.Message);
    }

    [Fact]
    public async Task WriteDeadlineClosesPartialTransportAndReleasesWriter()
    {
        using var stream=new StalledTransport();
        using var writer=new SemaphoreSlim(1);
        var failure=await Assert.ThrowsAsync<TimeoutException>(()=>LabWire.WritePacketAsync(stream,writer,
            LabMessage.KeepAlive,ReadOnlyMemory<byte>.Empty,CancellationToken.None,false,TimeSpan.FromMilliseconds(120)));
        Assert.True(stream.Closed);
        Assert.Equal(1,writer.CurrentCount);
        Assert.Same(failure,LabWire.DeadlineFailure(stream));
        Assert.Contains("write deadline (KeepAlive",failure.Message);
    }

    [Fact]
    public async Task CancellationClosesStalledReadWithoutReportingTimeout()
    {
        using var stream=new StalledTransport();
        using var cancel=new CancellationTokenSource();
        var read=LabWire.ReadSessionAsync(stream,cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>read);
        Assert.True(stream.Closed);
        Assert.Null(LabWire.DeadlineFailure(stream));
    }

    [Fact]
    public async Task LatestFrameSkipsBusyWriterWithoutQueueingOrDroppingControl()
    {
        using var output=new MemoryStream();
        using var writer=new SemaphoreSlim(0,1);
        Assert.False(await LabWire.TryWriteLatestFrameAsync(output,writer,new byte[]{4,5},CancellationToken.None));
        Assert.Equal(0,output.Length);
        var heartbeat=LabWire.WriteAsync(output,writer,LabMessage.KeepAlive,ReadOnlyMemory<byte>.Empty,CancellationToken.None);
        writer.Release();
        await heartbeat;
        Assert.True(await LabWire.TryWriteLatestFrameAsync(output,writer,new byte[]{6,7},CancellationToken.None));
        output.Position=0;
        Assert.Equal(LabMessage.KeepAlive,(await LabWire.ReadAsync(output,CancellationToken.None)).Type);
        Assert.Equal(new byte[]{6,7},(await LabWire.ReadAsync(output,CancellationToken.None)).Payload);
    }

    [Fact]
    public async Task OrdinaryPointerMotionDoesNotQueueAheadOfReliableButtonTransition()
    {
        using var output=new MemoryStream();
        using var writer=new SemaphoreSlim(0,1);
        var click=LabWire.WriteAsync(output,writer,LabMessage.Pointer,LabWire.Pointer(123,456,1),CancellationToken.None);
        Assert.False(await LabWire.TryWritePointerMoveAsync(output,writer,LabWire.Pointer(55,66,0),CancellationToken.None));
        Assert.Equal(0,output.Length);
        writer.Release();
        await click;
        await LabWire.WriteAsync(output,writer,LabMessage.Pointer,LabWire.Pointer(123,456,0),CancellationToken.None);
        Assert.True(await LabWire.TryWritePointerMoveAsync(output,writer,LabWire.Pointer(789,999,0),CancellationToken.None));
        output.Position=0;
        Assert.Equal((byte)1,LabWire.ParsePointer((await LabWire.ReadAsync(output,CancellationToken.None)).Payload).Buttons);
        Assert.Equal((byte)0,LabWire.ParsePointer((await LabWire.ReadAsync(output,CancellationToken.None)).Payload).Buttons);
        Assert.Equal((ushort)789,LabWire.ParsePointer((await LabWire.ReadAsync(output,CancellationToken.None)).Payload).X);
        Assert.Equal(output.Length,output.Position);
    }

    [Fact]
    public async Task ControlHeartbeatOvertakesWaitingFileChunkAtPacketBoundary()
    {
        using var output=new MemoryStream();
        using var writer=new SemaphoreSlim(0,1);
        var bulk=LabWire.WriteAsync(output,writer,LabMessage.FileChunk,new byte[]{1,2,3},CancellationToken.None);
        var heartbeat=LabWire.WriteAsync(output,writer,LabMessage.KeepAlive,new byte[8],CancellationToken.None);
        Assert.False(await LabWire.TryWriteLatestFrameAsync(output,writer,new byte[]{4},CancellationToken.None));
        writer.Release();
        await Task.WhenAll(bulk,heartbeat);
        output.Position=0;
        Assert.Equal(LabMessage.KeepAlive,(await LabWire.ReadAsync(output,CancellationToken.None)).Type);
        Assert.Equal(LabMessage.FileChunk,(await LabWire.ReadAsync(output,CancellationToken.None)).Type);
    }

    [Fact]
    public void HeartbeatRttDelayedRecoveryAndDuplicateEchoUseMonotonicTime()
    {
        long now=1000;
        var health=new LabSessionHealth(true,()=>now);
        Assert.Equal("Checking",health.State);
        var ping=health.Ping();
        now+=125;
        health.Received();
        Assert.True(health.AcceptEcho(ping));
        Assert.Equal(125,health.RttMs);
        Assert.Equal("Healthy",health.State);
        now+=16000;
        health.Received(); // frames alone do not prove the return path
        Assert.True(health.AcceptEcho(ping)); // duplicate must not restore healthy
        Assert.Equal("Delayed",health.State);
        var next=health.Ping();now+=47;
        health.Received();
        Assert.True(health.AcceptEcho(next));
        Assert.Equal(47,health.RttMs);
        Assert.Equal("Healthy",health.State);
        Assert.False(health.AcceptEcho(new byte[7]));
        Assert.False(new LabSessionHealth(false,()=>now).AcceptEcho(next));
        Assert.True(health.EndOnce("receive timeout"));
        Assert.False(health.EndOnce("secondary EOF"));
        Assert.Equal("receive timeout",health.Ended);
    }

    [Fact]
    public void ReconnectOnlyForKnownTransportFailure()
    {
        Assert.True(LabSessionHealth.IsTransportFailure(new TimeoutException()));
        Assert.True(LabSessionHealth.IsTransportFailure(new IOException("socket",new SocketException())));
        Assert.False(LabSessionHealth.IsTransportFailure(new EndOfStreamException()));
        Assert.False(LabSessionHealth.IsTransportFailure(new InvalidDataException()));
        Assert.False(LabSessionHealth.IsTransportFailure(new System.Security.Authentication.AuthenticationException()));
        Assert.False(LabSessionHealth.IsTransportFailure(new OperationCanceledException()));
    }

    private sealed class StalledTransport : Stream
    {
        private readonly TaskCompletionSource<int> stopped=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Closed {get;private set;}
        public override bool CanRead=>!Closed;
        public override bool CanWrite=>!Closed;
        public override bool CanSeek=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position { get=>throw new NotSupportedException();set=>throw new NotSupportedException(); }
        public override void Flush()=>throw new NotSupportedException();
        public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();
        public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken token=default)=>new(stopped.Task);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken token=default)=>new(stopped.Task);
        public override long Seek(long o,SeekOrigin w)=>throw new NotSupportedException();
        public override void SetLength(long l)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if(disposing){Closed=true;stopped.TrySetException(new IOException("fixture closed"));}
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void ProtectedDesktopNoticeIsAProtocolBoundAuthorizationFailureNotATransportRetry()
    {
        var valid = new LabPacket(LabMessage.Status, new byte[] { LabWire.ProtectedDesktopStatus });
        var failure = Assert.Throws<LabProtectedDesktopException>(() =>
            LabWire.ThrowIfProtectedDesktopStatus(valid, LabWire.DesktopStatusProtocol));
        Assert.False(LabSessionHealth.IsTransportFailure(failure));
        Assert.Throws<InvalidDataException>(() =>
            LabWire.ThrowIfProtectedDesktopStatus(valid, LabWire.HealthProtocol));
        Assert.Throws<InvalidDataException>(() =>
            LabWire.ThrowIfProtectedDesktopStatus(new LabPacket(LabMessage.Status, new byte[] { 255 }),
                LabWire.DesktopStatusProtocol));
        LabWire.ThrowIfProtectedDesktopStatus(new LabPacket(LabMessage.Welcome, Array.Empty<byte>()),
            LabWire.DesktopStatusProtocol);
    }
}
