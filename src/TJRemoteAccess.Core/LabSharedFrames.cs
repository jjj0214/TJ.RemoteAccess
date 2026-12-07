// SPDX-License-Identifier: GPL-2.0-or-later
// Single-producer latest-frame fanout for the interactive Lab Server.
// Each published byte array is owned by this store and never modified again.
// Viewers hold immutable snapshots; a slow Viewer drops old frames instead of
// building an unbounded queue. Each TLS session still encrypts independently.
namespace TJ.RemoteAccess.Lab;

internal sealed class LabSharedFrame
{
    internal long Sequence { get; }
    internal LabDisplaySnapshot? Tiles { get; }
    private readonly Lazy<byte[]> _jpeg;
    internal byte[] Jpeg => _jpeg.Value;
    internal LabSharedFrame(long sequence, byte[] jpeg, LabDisplaySnapshot? tiles = null)
        : this(sequence, () => jpeg, tiles) { }
    internal LabSharedFrame(long sequence, Func<byte[]> jpeg, LabDisplaySnapshot? tiles)
    {
        Sequence=sequence; Tiles=tiles;
        _jpeg=new Lazy<byte[]>(() => LabSharedFrameStore.ValidateJpeg(jpeg()),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }
}

internal sealed class LabSharedFrameStore
{
    private LabSharedFrame? _latest;
    private long _sequence;
    private TaskCompletionSource<bool> _frameChanged = NewInvalidationSignal();
    private long _captureEpoch;
    internal long CaptureEpoch { get { lock (_desktopGate) return _captureEpoch; } }
    private void SignalFrameChange()
    {
        var previous=_frameChanged;
        _frameChanged=NewInvalidationSignal();
        previous.TrySetResult(true);
    }
    // Bounded idle wait still polls authorization/manual refresh, but a newly
    // published frame wakes every viewer immediately without a polling delay.
    internal async Task WaitForFrameChangeAsync(LabSharedFrame? observed, TimeSpan maximumWait, CancellationToken stop)
    {
        Task signal;
        lock (_desktopGate)
        {
            if (!ReferenceEquals(_latest,observed)) return;
            signal=_frameChanged.Task;
        }
        try { await signal.WaitAsync(maximumWait,stop).ConfigureAwait(false); }
        catch(TimeoutException) { }
    }
    internal static int CaptureDelayMilliseconds(int fps,long elapsedMs) =>
        (int)Math.Clamp(1000L/fps-Math.Max(0,elapsedMs),1,1000);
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
            ++_captureEpoch;
            SignalFrameChange();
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

    internal bool TryPublishDesktopFrame(long generation, byte[] jpeg, LabDisplaySnapshot? tiles = null)
    {
        lock (_desktopGate)
        {
            if (_desktopBlocked || generation != _desktopGeneration) return false;
            Publish(jpeg, tiles);
            return true;
        }
    }
    internal bool TryPublishCapture(long generation,long epoch,byte[]? jpeg,LabDisplaySnapshot? tiles,Func<byte[]>? jpegFactory)
    {
        lock (_desktopGate)
        {
            if (_desktopBlocked || generation!=_desktopGeneration || epoch!=_captureEpoch) return false;
            if (tiles is not null && jpegFactory is not null)
            {
                if (tiles.SameTiles(_latest?.Tiles)) return true;
                Volatile.Write(ref _latest,new LabSharedFrame(++_sequence,jpegFactory,tiles));
                SignalFrameChange();
            }
            else Publish(jpeg ?? throw new InvalidDataException("Missing capture JPEG."),tiles);
            return true;
        }
    }
    private LabDisplaySettings _settings = LabDisplaySettings.Legacy;
    private LabDisplaySettings _effective = LabDisplaySettings.Legacy;
    private readonly object _settingsGate = new();
    private int _slowSamples, _fastSamples;
    internal LabDisplaySettings Settings => Volatile.Read(ref _settings);
    internal LabDisplaySettings EffectiveSettings => Volatile.Read(ref _effective);
    internal int Quality => EffectiveSettings.Quality;
    internal int FramesPerSecond => EffectiveSettings.Fps;
    internal void Configure(byte quality, byte framesPerSecond) =>
        Configure(new LabDisplaySettings(LabDisplayMode.Performance,quality,framesPerSecond));
    internal void Configure(LabDisplaySettings settings)
    {
        settings.Encode();
        lock (_settingsGate)
        {
            Volatile.Write(ref _settings,settings);
            Volatile.Write(ref _effective,settings);
            _slowSamples = _fastSamples = 0;
        }
    }

    // Only the authenticated Controller's JPEG transport may influence the
    // shared Balanced preset. Never silently reduce a lossless preset.
    // This measures observed packet-write delay, not internet bandwidth or RTT.
    internal void ObserveControllerWrite(LabDisplaySettings requested, long elapsedMs)
    {
        if (elapsedMs < 0) return;
        lock (_settingsGate)
        {
            if (!ReferenceEquals(_settings,requested) || requested.Mode != LabDisplayMode.Balanced) return;
            var current = _effective;
            double interval = 1000.0 / current.Fps;
            if (elapsedMs >= interval * 2)
            {
                _fastSamples = 0;
                if (++_slowSamples < 3) return;
                _slowSamples = 0;
                Volatile.Write(ref _effective,current with {
                    Quality=(byte)Math.Max(Math.Min(45,(int)requested.Quality),current.Quality-5),
                    Fps=(byte)Math.Max(2,current.Fps-2)
                });
            }
            else if (elapsedMs <= interval * 0.5)
            {
                _slowSamples = 0;
                if (++_fastSamples < 8) return;
                _fastSamples = 0;
                Volatile.Write(ref _effective,current with {
                    Quality=(byte)Math.Min(requested.Quality,current.Quality+5),
                    Fps=(byte)Math.Min(requested.Fps,current.Fps+1)
                });
            }
            else _slowSamples = _fastSamples = 0;
        }
    }

    internal LabSharedFrame? Latest => Volatile.Read(ref _latest);

    internal void ClearLatest()
    {
        lock (_desktopGate)
        {
            ++_captureEpoch;
            Volatile.Write(ref _latest,null);
            SignalFrameChange();
        }
    }

    internal static byte[] ValidateJpeg(byte[] jpeg)
    {
        if (jpeg is null || jpeg.Length < 4 ||
            jpeg.Length >= LabWire.MaxFrameBytes ||
            jpeg[0] != 0xff || jpeg[1] != 0xd8)
            throw new InvalidDataException("Invalid shared JPEG frame.");
        return jpeg;
    }
    internal long Publish(byte[] jpeg, LabDisplaySnapshot? tiles = null)
    {
        ValidateJpeg(jpeg);
        lock (_desktopGate)
        {
        // One capture producer: identical JPEG bytes imply identical rendered
        // pixels, so don't make three Viewers re-download and decode them.
        // Manual Refresh still explicitly resends Latest when requested.
        var prior = Volatile.Read(ref _latest);
        if (prior is not null && prior.Tiles is null && jpeg.AsSpan().SequenceEqual(prior.Jpeg) &&
            (tiles is null ? prior.Tiles is null : tiles.SameTiles(prior.Tiles)))
            return prior.Sequence;
        var sequence = Interlocked.Increment(ref _sequence);
        Volatile.Write(ref _latest, new LabSharedFrame(sequence, jpeg, tiles));
        SignalFrameChange();
        return sequence;
        }
    }
}
