// SPDX-License-Identifier: GPL-2.0-or-later
// Local administrator CLI issues/revokes codes; HTTPS can only redeem them.
// The service and CLI use the same exclusive lock and atomic state replacement.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace TJ.RemoteAccess.Lab;

internal sealed class LabEnrollmentStore
{
    internal const int MaxPins = 1000, MaxCodes = 128;
    private const int MaxBytes = 512 * 1024;
    private readonly string _path;
    private sealed record CodeEntry(string Hash, long ExpiresUnix, string? RedeemedPin = null);
    private sealed record State(int Version, List<string> Pins, List<CodeEntry> Codes);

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
            s.Codes.Select(c => c.Hash).Distinct().Count() != s.Codes.Count)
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
