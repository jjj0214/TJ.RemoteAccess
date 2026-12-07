// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class LabProtocolTests
{
    [Fact]
    public void DisplayMetricsSeparatesDecodePresentationCoalescingAndIdle()
    {
        long now=1000;
        var session=new LabSessionHealth(true,()=>now);
        session.DisplayPacket(1048576);
        session.DisplayDecoded(2000);
        session.DisplayDecoded(6000);
        session.DisplayCoalesced();
        session.DisplayPresented(3000);
        session.InputWritten(7000);
        session.PointerMoveSkipped();
        now=3000;
        string report=session.DescribeDisplay();
        Assert.Contains("2 decoded, 1 presented, 1 UI replacements",report);
        Assert.Contains("0.5 presented updates/s (includes idle)",report);
        Assert.Contains("mean decode 4.0 ms",report);
        Assert.Contains("1.00 MiB image payload",report);
        Assert.Contains("Decode P95 6.0 ms / max 6.0 ms (n=2)",report);
        Assert.Contains("UI handoff (not paint) P95 3.0 ms",report);
        Assert.Contains("Local TLS input write (not remote execution) P95 7.0 ms",report);
        Assert.Contains("busy pointer moves skipped=1",report);
    }

    [Fact]
    public void LatencyWindowRetainsOnlyRecentSamplesAndUsesNearestRank()
    {
        var window=new LabLatencyWindow();
        Assert.Equal((0,0L,0L),window.Snapshot());
        Assert.Equal("Input n/a",window.Describe("Input"));
        window.Add(-1);
        for(int i=1;i<=300;i++)window.Add(i*1000L);
        // Retained range: 45..300 ms. ceil(256*0.95)=244.
        Assert.Equal((256,288000L,300000L),window.Snapshot());
        var another=new LabLatencyWindow();
        Assert.Equal((0,0L,0L),another.Snapshot());
    }


    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void WelcomeRoundTrip(int role)
    {
        var original = new LabWelcome((LabRole)role, 2592, 1600, -1920, 0);
        Assert.Equal(original, LabWire.ParseWelcome(LabWire.Welcome(original)));
    }

    [Fact]
    public void WelcomeRejectsInvalidRoleAndGeometry()
    {
        var invalid = LabWire.Welcome(new LabWelcome(LabRole.Controller, 1, 1, 0, 0));
        invalid[0] = 0x80;
        Assert.Throws<InvalidDataException>(() => LabWire.ParseWelcome(invalid));
        invalid = LabWire.Welcome(new LabWelcome(LabRole.ViewOnly, -1, 100, 0, 0));
        Assert.Throws<InvalidDataException>(() => LabWire.ParseWelcome(invalid));
    }

    [Fact]
    public void InputRoundTripAndInvalidValues()
    {
        var keyboard = LabWire.ParseKey(LabWire.Key(0x41, true));
        Assert.Equal((ushort)0x41, keyboard.Key);
        Assert.True(keyboard.Pressed);
        var pointer = LabWire.ParsePointer(LabWire.Pointer(65535, 32767, 3));
        Assert.Equal((ushort)65535, pointer.X);
        Assert.Equal((ushort)32767, pointer.Y);
        Assert.Equal((byte)3, pointer.Buttons);
        Assert.Throws<InvalidDataException>(() => LabWire.ParseKey(new byte[] { 0, 0, 1 }));
        Assert.Throws<InvalidDataException>(() => LabWire.ParsePointer(new byte[] { 1, 2, 3, 4, 255 }));
        Assert.Throws<InvalidDataException>(() => LabWire.Pointer(1, 2, 8));
    }

    [Fact]
    public async Task ManualScreenRefreshUsesEmptyBoundedFramedPacket()
    {
        LabWire.ValidateRefreshFrame(ReadOnlySpan<byte>.Empty);
        Assert.Throws<InvalidDataException>(() =>
            LabWire.ValidateRefreshFrame(new byte[] { 1 }));
        using var stream = new MemoryStream();
        using var mutex = new SemaphoreSlim(1, 1);
        await LabWire.WriteAsync(stream, mutex, LabMessage.RefreshFrame,
            ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.Equal(5, stream.Length); // 4-byte length, 1-byte tag, no data.
        stream.Position = 0;
        var message = await LabWire.ReadAsync(stream, CancellationToken.None);
        Assert.Equal(LabMessage.RefreshFrame, message.Type);
        Assert.Empty(message.Payload);
        LabWire.ValidateRefreshFrame(message.Payload);
    }

    [Fact]
    public async Task FramedStreamRoundTrip()
    {
        using var stream = new MemoryStream();
        using var writer = new SemaphoreSlim(1, 1);
        var bytes = RandomNumberGenerator.GetBytes(1000);
        await LabWire.WriteAsync(stream, writer, LabMessage.JpegFrame, bytes,
                                 CancellationToken.None);
        stream.Position = 0;
        var actual = await LabWire.ReadAsync(stream, CancellationToken.None);
        Assert.Equal(LabMessage.JpegFrame, actual.Type);
        Assert.Equal(bytes, actual.Payload);
    }

    [Fact]
    public async Task RejectInvalidLengthBeforeAllocation()
    {
        var big = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(big, int.MaxValue);
        using var oversized = new MemoryStream(big);
        await Assert.ThrowsAsync<InvalidDataException>(
            async () => await LabWire.ReadAsync(oversized, CancellationToken.None));
        var invalid = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(invalid, 0);
        using var zero = new MemoryStream(invalid);
        await Assert.ThrowsAsync<InvalidDataException>(
            async () => await LabWire.ReadAsync(zero, CancellationToken.None));
    }

    [Fact]
    public async Task RejectTruncatedPackets()
    {
        using var truncated = new MemoryStream(new byte[] { 0, 0, 0, 10, 2 });
        await Assert.ThrowsAsync<EndOfStreamException>(
            async () => await LabWire.ReadAsync(truncated, CancellationToken.None));
    }

    [Fact]
    public async Task RejectOversizedOutboundPacket()
    {
        using var sink = new MemoryStream();
        using var mutex = new SemaphoreSlim(1);
        await Assert.ThrowsAsync<InvalidDataException>(
            async () => await LabWire.WriteAsync(sink, mutex, LabMessage.JpegFrame,
                new byte[LabWire.MaxFrameBytes], CancellationToken.None));
    }
}
