// SPDX-License-Identifier: GPL-2.0-or-later
// Single-producer latest-frame fanout for the interactive Lab Server.
// Each published byte array is owned by this store and never modified again.
// Viewers hold immutable snapshots; a slow Viewer drops old frames instead of
// building an unbounded queue. Each TLS session still encrypts independently.
namespace TJ.RemoteAccess.Lab;

internal sealed record LabSharedFrame(long Sequence, byte[] Jpeg);

internal sealed class LabSharedFrameStore
{
    private LabSharedFrame? _latest;
    private long _sequence;
    // Invalidate cached pixels and sessions admitted before a desktop transition.
    // Only the desktop monitor may reopen a verified normal-desktop epoch.
    private readonly object _desktopGate = new();
    private long _desktopGeneration;
    private bool _desktopBlocked;
    private TaskCompletionSource<bool> _desktopInvalidated = NewInvalidationSignal();
    private static TaskCompletionSource<bool> NewInvalidationSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal long DesktopGeneration { get { lock (_desktopGate) return _desktopGeneration; } }
    internal bool DesktopBlocked { get { lock (_desktopGate) return _desktopBlocked; } }

    // The network writer can be stalled. Retirement must not depend on its
    // next frame, heartbeat or packet read. Never run continuations under the gate.
    internal Task WaitForDesktopInvalidationAsync(long generation, CancellationToken stop)
    {
        lock (_desktopGate)
            return (_desktopBlocked || generation != _desktopGeneration
                ? Task.CompletedTask : _desktopInvalidated.Task).WaitAsync(stop);
    }

    internal bool BlockDesktop()
    {
        lock (_desktopGate)
        {
            if (_desktopBlocked) return false;
            _desktopBlocked = true;
            ++_desktopGeneration;
            Volatile.Write(ref _latest, null);
            _desktopInvalidated.TrySetResult(true);
            return true;
        }
    }

    internal bool ResumeDesktop()
    {
        lock (_desktopGate)
        {
            if (!_desktopBlocked) return false;
            // Admission started during the blocked epoch must not become
            // authorized merely because Default has returned.
            ++_desktopGeneration;
            _desktopInvalidated = NewInvalidationSignal();
            _desktopBlocked = false;
            return true;
        }
    }

    internal bool IsDesktopGenerationAllowed(long generation)
    {
        lock (_desktopGate)
            return !_desktopBlocked && _desktopGeneration == generation;
    }

    internal bool TryPublishDesktopFrame(long generation, byte[] jpeg)
    {
        lock (_desktopGate)
        {
            if (_desktopBlocked || generation != _desktopGeneration) return false;
            Publish(jpeg);
            return true;
        }
    }
    private int _quality = 65;
    private int _framesPerSecond = 6;
    internal int Quality => Volatile.Read(ref _quality);
    internal int FramesPerSecond => Volatile.Read(ref _framesPerSecond);
    internal void Configure(byte quality, byte framesPerSecond)
    {
        LabWire.CaptureSettings(quality, framesPerSecond);
        Interlocked.Exchange(ref _quality, quality);
        Interlocked.Exchange(ref _framesPerSecond, framesPerSecond);
    }

    internal LabSharedFrame? Latest => Volatile.Read(ref _latest);

    internal long Publish(byte[] jpeg)
    {
        if (jpeg is null || jpeg.Length < 4 ||
            jpeg.Length >= LabWire.MaxFrameBytes ||
            jpeg[0] != 0xff || jpeg[1] != 0xd8)
            throw new InvalidDataException("Invalid shared JPEG frame.");
        // One capture producer: identical JPEG bytes imply identical rendered
        // pixels, so don't make three Viewers re-download and decode them.
        // Manual Refresh still explicitly resends Latest when requested.
        var prior = Volatile.Read(ref _latest);
        if (prior is not null && jpeg.AsSpan().SequenceEqual(prior.Jpeg))
            return prior.Sequence;
        var sequence = Interlocked.Increment(ref _sequence);
        Volatile.Write(ref _latest, new LabSharedFrame(sequence, jpeg));
        return sequence;
    }
}
