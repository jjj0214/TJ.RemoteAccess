// SPDX-License-Identifier: GPL-2.0-or-later
// Single-producer latest-frame fanout for the interactive Lab Server.
// Each published byte array is owned by this store and never modified again.
// Viewers hold immutable snapshots; a slow Viewer drops old frames instead of
// building an unbounded queue. Each TLS session still encrypts independently.
using System.Drawing;

namespace TJ.RemoteAccess.Lab;

internal sealed record LabSharedFrame(long Sequence, byte[] Jpeg, LabDisplaySnapshot? Tiles = null,
    Rectangle? DesktopBounds = null);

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

    internal bool TryPublishDesktopFrame(long generation, byte[] jpeg, LabDisplaySnapshot? tiles = null,
        Rectangle? desktopBounds = null)
    {
        lock (_desktopGate)
        {
            if (_desktopBlocked || generation != _desktopGeneration) return false;
            Publish(jpeg, tiles, desktopBounds);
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
        lock (_desktopGate) Volatile.Write(ref _latest,null);
    }

    internal long Publish(byte[] jpeg, LabDisplaySnapshot? tiles = null, Rectangle? desktopBounds = null)
    {
        if (jpeg is null || jpeg.Length < 4 ||
            jpeg.Length >= LabWire.MaxFrameBytes ||
            jpeg[0] != 0xff || jpeg[1] != 0xd8)
            throw new InvalidDataException("Invalid shared JPEG frame.");
        // One capture producer: identical JPEG bytes imply identical rendered
        // pixels, so don't make three Viewers re-download and decode them.
        // Manual Refresh still explicitly resends Latest when requested.
        var prior = Volatile.Read(ref _latest);
        if (prior is not null && prior.DesktopBounds == desktopBounds && jpeg.AsSpan().SequenceEqual(prior.Jpeg) &&
            (tiles is null ? prior.Tiles is null : tiles.SameTiles(prior.Tiles)))
            return prior.Sequence;
        var sequence = Interlocked.Increment(ref _sequence);
        Volatile.Write(ref _latest, new LabSharedFrame(sequence, jpeg, tiles, desktopBounds));
        return sequence;
    }
}
