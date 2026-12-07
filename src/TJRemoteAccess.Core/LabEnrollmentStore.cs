// SPDX-License-Identifier: GPL-2.0-or-later
// Administrator codes and optional signed-lease self-registration.
// The service and CLI use the same exclusive lock and atomic state replacement.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace TJ.RemoteAccess.Lab;

internal sealed class LabEnrollmentStore
{
    internal const int MaxPins = 1000, MaxCodes = 128, MaxRevokedPins = 4000;
    private const int MaxBytes = 512 * 1024;
    private readonly string _path;
    private sealed record CodeEntry(string Hash, long ExpiresUnix, string? RedeemedPin = null);
    private sealed record State(int Version, List<string> Pins, List<CodeEntry> Codes, List<string>? RevokedPins = null);

    internal LabEnrollmentStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Enrollment state path must be absolute.");
        _path = Path.GetFullPath(path);
    }

    private static bool IsHex64(string? v) => v is { Length: 64 } &&
        v.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private State Read()
    {
        using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid enrollment state size.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        var s = JsonSerializer.Deserialize<State>(bytes) ?? throw new InvalidDataException("Missing enrollment state.");
        if (s.Version != 1 || s.Pins is null || s.Codes is null ||
            s.Pins.Count > MaxPins || s.Codes.Count > MaxCodes ||
            s.Pins.Any(p => !IsHex64(p)) || s.Pins.Distinct().Count() != s.Pins.Count ||
            s.Codes.Any(c => c is null || !IsHex64(c.Hash) || c.ExpiresUnix <= 0 ||
                c.RedeemedPin is not null && (!IsHex64(c.RedeemedPin) || !s.Pins.Contains(c.RedeemedPin))) ||
            s.Codes.Select(c => c.Hash).Distinct().Count() != s.Codes.Count ||
            (s.RevokedPins is { } revoked && (revoked.Count > MaxRevokedPins || revoked.Any(p => !IsHex64(p)) ||
                revoked.Distinct().Count() != revoked.Count || revoked.Any(s.Pins.Contains))))
            throw new InvalidDataException("Invalid enrollment state.");
        return s;
    }

    internal void Validate() => _ = Read();
    internal bool IsEnrolled(string pin)
    {
        try { return Read().Pins.Contains(LabEnrollmentWire.NormalizePin(pin)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { return false; }
    }

    internal string[] ListPins() => Read().Pins.OrderBy(p => p, StringComparer.Ordinal).ToArray();

    // Same-directory rename is atomic. Flush content before publishing it.
    // The state parent directory is private to the service account.
    private void Write(State s, bool overwrite)
    {
        string tmp = _path + ".tmp";
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(s);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("Enrollment state capacity exceeded.");
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                f.Write(bytes);
                f.Flush(flushToDisk: true);
            }
            File.Move(tmp, _path, overwrite);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    private FileStream Lock()
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var f = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    if (!OperatingSystem.IsWindows())
                        File.SetUnixFileMode(_path + ".lock", UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    return f;
                }
                catch { f.Dispose(); throw; }
            }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(3))
            { Thread.Sleep(25); }
        }
    }

    internal void Initialize()
    {
        using var gate = Lock();
        // Explicit init only. Missing or damaged state must never silently reset.
        if (File.Exists(_path)) throw new InvalidOperationException("Enrollment state already exists.");
        Write(new State(1, [], []), overwrite: false);
    }

    private static void Prune(State s, long now) => s.Codes.RemoveAll(c => c.ExpiresUnix <= now);

    internal string Issue(DateTimeOffset now)
    {
        using var gate = Lock();
        var s = Read();
        Prune(s, now.ToUnixTimeSeconds());
        if (s.Codes.Count >= MaxCodes || s.Pins.Count >= MaxPins)
            throw new InvalidOperationException("Enrollment capacity reached.");
        string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        s.Codes.Add(new(LabEnrollmentWire.HashCode(code), now.ToUnixTimeSeconds() + LabEnrollmentWire.CodeLifetimeSeconds));
        Write(s, overwrite: true);
        return code;
    }
    // Only a verified, fresh, non-withdrawal signed lease may authorize
    // automatic enrollment. The private key never leaves the Server.
    internal bool TryAutoEnroll(LabIdLease lease, DateTimeOffset now)
    {
        if (lease.Offline) return false;
        var endpoint = LabIdDirectory.Verify(lease,now);
        using var gate = Lock();
        var s = Read();
        if (s.Pins.Contains(endpoint.Pin)) return true;
        if (s.RevokedPins?.Contains(endpoint.Pin) == true) return false;
        if (s.Pins.Count >= MaxPins) throw new InvalidOperationException("Enrollment capacity reached.");
        s.Pins.Add(endpoint.Pin);
        Write(s,overwrite:true);
        return true;
    }


    internal bool Redeem(LabEnrollmentRequest proof, DateTimeOffset now)
    {
        var (pin, hash) = LabEnrollmentWire.Verify(proof, now);
        using var gate = Lock();
        var s = Read();
        Prune(s, now.ToUnixTimeSeconds());
        int index = s.Codes.FindIndex(c => c.Hash == hash);
        if (index < 0) return false;
        var entry = s.Codes[index];
        // Retry after a lost HTTPS reply is safe for the same certificate only.
        if (entry.RedeemedPin is not null)
            return entry.RedeemedPin == pin && s.Pins.Contains(pin);
        if (!s.Pins.Contains(pin))
        {
            if (s.Pins.Count >= MaxPins) throw new InvalidOperationException("Enrollment capacity reached.");
            s.Pins.Add(pin);
        }
        // A fresh administrator-issued code may explicitly restore a revoked identity.
        s.RevokedPins?.Remove(pin);
        s.Codes[index] = entry with { RedeemedPin = pin };
        Write(s, overwrite: true);
        return true;
    }

    internal bool Revoke(string value, DateTimeOffset now)
    {
        string pin = LabEnrollmentWire.NormalizePin(value);
        using var gate = Lock();
        var s = Read();
        Prune(s, now.ToUnixTimeSeconds());
        if (!s.Pins.Remove(pin)) return false;
        var revoked = s.RevokedPins ?? [];
        if (!revoked.Contains(pin))
        {
            if (revoked.Count >= MaxRevokedPins) throw new InvalidOperationException("Revocation capacity reached.");
            revoked.Add(pin);
        }
        s = s with { RevokedPins = revoked };
        // Consumed codes for revoked pins cannot be replayed.
        s.Codes.RemoveAll(c => c.RedeemedPin == pin);
        Write(s, overwrite: true);
        return true;
    }

    internal static int Admin(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            if (args.Length is < 2 or > 3) throw new InvalidDataException("Use: --enrollment-admin <absolute-state-path> init|issue|list|revoke [full-pin]");
            var store = new LabEnrollmentStore(args[0]);
            switch (args[1])
            {
                case "init" when args.Length == 2:
                    store.Initialize(); output.WriteLine("ENROLLMENT STATE: INITIALIZED"); return 0;
                case "issue" when args.Length == 2:
                    output.WriteLine(store.Issue(DateTimeOffset.UtcNow)); return 0;
                case "list" when args.Length == 2:
                    foreach (var pin in store.ListPins()) output.WriteLine(pin);
                    return 0;
                case "revoke" when args.Length == 3:
                    if (!store.Revoke(args[2], DateTimeOffset.UtcNow))
                    { error.WriteLine("Pin not in dynamic enrollment state. Static pins are managed separately."); return 2; }
                    output.WriteLine("ENROLLMENT: REVOKED"); return 0;
                default: throw new InvalidDataException("Unknown enrollment administration command.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidDataException or InvalidOperationException or ArgumentException or CryptographicException)
        {
            error.WriteLine("Enrollment administration failed: " + ex.GetType().Name);
            return 1;
        }
    }
}

// The alias ledger is deliberately independent of enrollment v1. A rollback
// can continue serving old IDs without discarding new ID assignments.
internal sealed class LabShortIdStore
{
    private const int Capacity = 100_000, MaxBytes = 12 * 1024 * 1024;
    private readonly string path;
    private readonly Func<int> next;
    private sealed record State(int Version, List<LabShortIdBinding> Bindings);

    internal LabShortIdStore(string path, Func<int>? next = null)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Short ID state path must be absolute.");
        this.path = Path.GetFullPath(path);
        this.next = next ?? (() => RandomNumberGenerator.GetInt32(1_000_000_000));
    }

    private State Read()
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid short ID ledger size.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        var state = JsonSerializer.Deserialize<State>(bytes) ?? throw new InvalidDataException("Missing short ID ledger.");
        if (state.Version != 1 || state.Bindings is null || state.Bindings.Count > Capacity)
            throw new InvalidDataException("Invalid short ID ledger.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var pins = new HashSet<string>(StringComparer.Ordinal);
        var canonical = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in state.Bindings)
        {
            if (item is null || item.Pin is not { Length: 64 } ||
                !item.Pin.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') ||
                item.ShortId is null || LabShortId.Normalize(item.ShortId) != item.ShortId ||
                !ids.Add(item.ShortId) || !pins.Add(item.Pin) || !canonical.Add(item.CanonicalId))
                throw new InvalidDataException("Invalid or duplicate short ID binding.");
        }
        return state;
    }

    private FileStream Acquire()
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var file = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path + ".lock", UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    return file;
                }
                catch { file.Dispose(); throw; }
            }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(3)) { Thread.Sleep(25); }
        }
    }

    private static void Write(string target, State state, bool overwrite)
    {
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(state);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("Short ID ledger capacity exceeded.");
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Initialize()
    {
        using var gate = Acquire();
        // Never implicitly recreate a lost ledger.
        if (File.Exists(path)) throw new InvalidOperationException("Short ID ledger already exists.");
        Write(path, new State(1, []), false);
    }

    internal void Validate() => _ = Read();

    internal LabShortIdBinding GetOrCreate(string pin)
    {
        pin = LabEnrollmentWire.NormalizePin(pin);
        using var gate = Acquire();
        var state = Read();
        var existing = state.Bindings.FirstOrDefault(b => b.Pin == pin);
        if (existing is not null) return existing;
        if (state.Bindings.Count >= Capacity ||
            state.Bindings.Any(b => b.CanonicalId == LabIdDirectory.IdFromPin(pin)))
            throw new InvalidOperationException("Short ID ledger capacity or identity collision.");
        var used = state.Bindings.Select(b => b.ShortId).ToHashSet(StringComparer.Ordinal);
        for (int attempt = 0; attempt < 128; attempt++)
        {
            string id = LabShortId.Create(next());
            if (!used.Add(id)) continue;
            var binding = new LabShortIdBinding(id, pin);
            state.Bindings.Add(binding);
            // Entries are never removed, including on enrollment revocation.
            Write(path, state, true);
            return binding;
        }
        throw new InvalidOperationException("Short ID allocation retry limit reached.");
    }

    internal LabShortIdBinding? Find(string target)
    {
        string id = LabShortId.NormalizeTarget(target);
        return Read().Bindings.SingleOrDefault(b => LabShortId.LooksLike(id) ? b.ShortId == id : b.CanonicalId == id);
    }

    internal void Backup(string destination)
    {
        if (!Path.IsPathFullyQualified(destination)) throw new InvalidDataException("Backup path must be absolute.");
        using var gate = Acquire();
        Write(Path.GetFullPath(destination), Read(), false);
    }

    // Recovery is explicit and only fills a missing ledger. It never replaces
    // an existing ledger or merges/reuses numbers from an older snapshot.
    internal void RestoreMissing(string source)
    {
        var backup = new LabShortIdStore(source);
        using var gate = Acquire();
        if (File.Exists(path)) throw new InvalidOperationException("Refusing to overwrite the current short ID ledger.");
        Write(path, backup.Read(), false);
    }


    internal static int Admin(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            if (args.Length is < 2 or > 3) throw new InvalidDataException("Use --short-id-admin <absolute-ledger-path> init|validate|backup|restore-missing [absolute-backup-path]");
            var store = new LabShortIdStore(args[0]);
            switch (args[1])
            {
                case "init" when args.Length == 2: store.Initialize(); break;
                case "validate" when args.Length == 2: store.Validate(); break;
                case "backup" when args.Length == 3: store.Backup(args[2]); break;
                case "restore-missing" when args.Length == 3: store.RestoreMissing(args[2]); break;
                default: throw new InvalidDataException("Unknown short ID administration command.");
            }
            output.WriteLine("SHORT ID LEDGER: OK");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
        { error.WriteLine("Short ID ledger administration failed: " + ex.GetType().Name); return 1; }
    }
}
