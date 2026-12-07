// SPDX-License-Identifier: GPL-2.0-or-later
using TJ.RemoteAccess.Lab;
using Xunit;

public sealed class LabSharedFrameStoreTests
{
    private static byte[] Jpeg(byte value) =>
        new byte[] { 0xFF, 0xD8, value, 0xFF, 0xD9 };

    [Theory]
    [InlineData(8,0,125)]
    [InlineData(8,30,95)]
    [InlineData(12,30,53)]
    [InlineData(20,75,1)]
    public void CapturePacingIncludesEncodingTime(int fps,long elapsed,int expected)
    {
        Assert.Equal(expected,LabSharedFrameStore.CaptureDelayMilliseconds(fps,elapsed));
    }

    [Fact]
    public async Task FramePublicationWakesAllWaitersAndNoWakeIsLost()
    {
        var store=new LabSharedFrameStore();
        var waiting=Enumerable.Range(0,3).Select(_=>store.WaitForFrameChangeAsync(
            null,TimeSpan.FromMinutes(1),CancellationToken.None)).ToArray();
        Assert.All(waiting,t=>Assert.False(t.IsCompleted));
        store.Publish(Jpeg(1));
        await Task.WhenAll(waiting).WaitAsync(TimeSpan.FromSeconds(2));
        var old=store.Latest;
        store.Publish(Jpeg(2));
        await store.WaitForFrameChangeAsync(old,TimeSpan.FromMinutes(1),CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        var current=store.Latest;
        using var stop=new CancellationTokenSource();
        var unchanged=store.WaitForFrameChangeAsync(current,TimeSpan.FromMinutes(1),stop.Token);
        store.Publish(Jpeg(2));
        Assert.False(unchanged.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>unchanged);
    }

    [Fact]
    public async Task LosslessSnapshotOnlyEncodesJpegOnceOnDemandAndRetiredCaptureIsRejected()
    {
        var store=new LabSharedFrameStore();
        long generation=store.DesktopGeneration,epoch=store.CaptureEpoch;
        var tile=new LabDisplayTile(new byte[3],new byte[45]);
        var snapshot=new LabDisplaySnapshot(1,1,[tile]);
        int encodes=0;
        byte[] Encode(){Interlocked.Increment(ref encodes);return Jpeg(7);}
        Assert.True(store.TryPublishCapture(generation,epoch,null,snapshot,Encode));
        var frame=store.Latest!;
        Assert.Equal(0,encodes);
        Assert.True(store.TryPublishCapture(generation,epoch,null,snapshot,Encode));
        Assert.Same(frame,store.Latest);
        Assert.Equal(0,encodes);
        var jpegs=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Task.Run(()=>frame.Jpeg)));
        Assert.Equal(1,encodes);
        Assert.All(jpegs,bytes=>Assert.Same(jpegs[0],bytes));
        store.ClearLatest();
        Assert.False(store.TryPublishCapture(generation,epoch,null,snapshot,Encode));
        Assert.Null(store.Latest);
        Assert.True(store.TryPublishCapture(generation,store.CaptureEpoch,null,snapshot,Encode));
    }

    [Fact]
    public void NewFrameStoreHasNoFramesAndPublishesMonotonically()
    {
        var store = new LabSharedFrameStore();
        Assert.Null(store.Latest);
        Assert.Equal(1L, store.Publish(Jpeg(1)));
        Assert.Equal(1L, store.Latest!.Sequence);
        Assert.Equal(2L, store.Publish(Jpeg(2)));
        Assert.Equal(2L, store.Latest!.Sequence);
        Assert.Equal((byte)2, store.Latest.Jpeg[2]);
    }

    [Fact]
    public void IdenticalFrameIsNotRepublishedOrBroadcastAgain()
    {
        var store = new LabSharedFrameStore();
        byte[] first = Jpeg(9);
        Assert.Equal(1, store.Publish(first));
        var published = store.Latest!;
        Assert.Equal(1, store.Publish(Jpeg(9)));
        Assert.Same(published, store.Latest);
        Assert.Equal(2, store.Publish(Jpeg(10)));
        Assert.NotSame(published, store.Latest);
    }

    [Fact]
    public void OldViewerSnapshotRemainsValidWhenNewImageIsPublished()
    {
        var store = new LabSharedFrameStore();
        var firstBytes = Jpeg(1);
        store.Publish(firstBytes);
        var first = store.Latest!;
        var nextBytes = Jpeg(2);
        store.Publish(nextBytes);
        var second = store.Latest!;
        Assert.Same(firstBytes, first.Jpeg);
        Assert.Same(nextBytes, second.Jpeg);
        Assert.NotSame(first, second);
        Assert.Equal((byte)1, first.Jpeg[2]);
        Assert.Equal((byte)2, second.Jpeg[2]);
        Assert.True(second.Sequence > first.Sequence);
    }

    [Theory]
    [InlineData(new byte[] { 0, 1, 2, 3 })]
    [InlineData(new byte[] { 0xFF, 0xD8 })]
    [InlineData(new byte[] { })]
    public void RejectsInvalidOrTruncatedJpeg(byte[] bytes)
    {
        var store = new LabSharedFrameStore();
        Assert.Throws<InvalidDataException>(() => store.Publish(bytes));
        Assert.Null(store.Latest);
    }

    [Fact]
    public void RejectsExcessiveFrameBeforeMakingItVisible()
    {
        var store = new LabSharedFrameStore();
        var large = new byte[LabWire.MaxFrameBytes];
        large[0] = 0xFF;
        large[1] = 0xD8;
        Assert.Throws<InvalidDataException>(() => store.Publish(large));
        Assert.Null(store.Latest);
    }

    [Fact]
    public async Task ThreeReadersShareFrameReferenceWithoutCopyingAndSkipOldVersions()
    {
        var store = new LabSharedFrameStore();
        var input = Jpeg(5);
        store.Publish(input);
        var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(() => {
            var first = store.Latest!;
            Assert.Same(input, first.Jpeg);
            return first;
        }));
        var received = await Task.WhenAll(readers);
        Assert.All(received, r => Assert.Same(received[0], r));
        for (int i = 0; i < 100; ++i)
            store.Publish(Jpeg((byte)i));
        var last = store.Latest!;
        Assert.True(last.Sequence > received[0].Sequence);
        Assert.Equal((byte)99, last.Jpeg[2]);
        Assert.Equal((byte)5, received[0].Jpeg[2]);
    }

    [Fact]
    public async Task ConcurrentReadersAlwaysSeeCompleteFrameWithMatchingSequence()
    {
        var store = new LabSharedFrameStore();
        store.Publish(Jpeg(0));
        var reading = Enumerable.Range(0, 3).Select(_ => Task.Run(() => {
            long previous = 0;
            for (int j = 0; j < 500; ++j)
            {
                var snapshot = store.Latest!;
                Assert.Equal((byte)0xFF, snapshot.Jpeg[0]);
                Assert.Equal((byte)0xD8, snapshot.Jpeg[1]);
                Assert.Equal((byte)0xD9, snapshot.Jpeg[^1]);
                Assert.True(snapshot.Sequence >= previous);
                previous = snapshot.Sequence;
            }
        }));
        var writing = Task.Run(() => {
            for (int j = 1; j <= 500; ++j) store.Publish(Jpeg((byte)j));
        });
        await Task.WhenAll(reading.Append(writing));
        Assert.Equal(501L, store.Latest!.Sequence);
    }

    [Fact]
    public void ProtectedDesktopInvalidatesCachedFrameAndEveryPreviousAuthorization()
    {
        var store = new LabSharedFrameStore();
        long before = store.DesktopGeneration;
        Assert.True(store.IsDesktopGenerationAllowed(before));
        Assert.True(store.TryPublishDesktopFrame(before, Jpeg(1)));
        Assert.True(store.BlockDesktop());
        Assert.True(store.DesktopBlocked);
        Assert.Null(store.Latest);
        Assert.False(store.IsDesktopGenerationAllowed(before));
        Assert.False(store.TryPublishDesktopFrame(before, Jpeg(2)));
        Assert.False(store.BlockDesktop());
        long after = store.DesktopGeneration;
        Assert.Equal(before + 1, after);
        Assert.False(store.IsDesktopGenerationAllowed(after));
        Assert.False(store.TryPublishDesktopFrame(after, Jpeg(3)));

        Assert.True(store.ResumeDesktop());
        Assert.False(store.DesktopBlocked);
        Assert.False(store.ResumeDesktop());
        Assert.False(store.IsDesktopGenerationAllowed(before));
        Assert.False(store.TryPublishDesktopFrame(before, Jpeg(4)));
        Assert.False(store.IsDesktopGenerationAllowed(after));
        Assert.False(store.TryPublishDesktopFrame(after, Jpeg(5)));
        long recovered = store.DesktopGeneration;
        Assert.Equal(after + 1, recovered);
        Assert.True(store.IsDesktopGenerationAllowed(recovered));
        Assert.True(store.TryPublishDesktopFrame(recovered, Jpeg(1)));
        Assert.Equal(2, store.Latest!.Sequence); // even identical pixels are fresh
    }

    [Fact]
    public async Task RetiredCaptureCannotRepublishAfterProtectedDesktopReturns()
    {
        var store = new LabSharedFrameStore();
        long oldGeneration = store.DesktopGeneration;
        var resumeCapture = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = Task.Run(async () =>
        {
            await resumeCapture.Task;
            return store.TryPublishDesktopFrame(oldGeneration, Jpeg(7));
        });
        store.BlockDesktop();
        store.ResumeDesktop();
        Assert.True(store.TryPublishDesktopFrame(store.DesktopGeneration, Jpeg(8)));
        resumeCapture.SetResult(true);
        Assert.False(await delayed);
        Assert.Equal((byte)8, store.Latest!.Jpeg[2]);
    }

    [Fact]
    public async Task IndependentDesktopInvalidationWakesAllRetiredConnections()
    {
        var store = new LabSharedFrameStore();
        long generation = store.DesktopGeneration;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var waits = Enumerable.Range(0, 3)
            .Select(_ => store.WaitForDesktopInvalidationAsync(generation, stop.Token)).ToArray();
        Assert.All(waits, wait => Assert.False(wait.IsCompleted));
        store.BlockDesktop();
        store.ResumeDesktop();
        await Task.WhenAll(waits).WaitAsync(stop.Token);
        await store.WaitForDesktopInvalidationAsync(generation, stop.Token);
        var current = store.WaitForDesktopInvalidationAsync(store.DesktopGeneration, stop.Token);
        Assert.False(current.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => current);
    }
}
