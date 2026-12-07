// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;

namespace TJ.RemoteAccess.Lab;

// Successful authenticated sessions only. Optional password ciphertext is
// DPAPI-bound to the current Windows user and exact verified auth scope.
// No plaintext passwords, temporary identities, or grants are persisted.
internal sealed record LabRecentServer(string Pin, string Alias, DateTimeOffset LastConnectedUtc,
    string Route, string ProfileId = "", string Directory = "", string Stun = "",
    bool Password = false, bool Interactive = false, bool TryLan = true, bool P2p = true, string LanHint = "", bool Favorite = false,
    string ProtectedPassword = "", string ShortId = "")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string ServerId => LabIdDirectory.IdFromPin(Pin);
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayServerId => string.IsNullOrEmpty(ShortId) ? LabIdDirectory.DisplayId(ServerId) : LabShortId.Display(ShortId);
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? DisplayServerId : Alias;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsId => Directory.Length > 0;
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? PasswordScope => IsId && Interactive ? "id-interactive\n" + Pin + "\n" + Directory :
        IsId && Password ? "id-password-tls\n" + Pin + "\n" + Directory :
        ProfileId.Length > 0 ? "password-profile\n" + Pin + "\n" + ProfileId + "\n" + Directory : null;
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool HasSavedPassword => !string.IsNullOrEmpty(ProtectedPassword);
}

internal sealed class LabRecentServerStore
{
    internal const int Capacity = 100;
    private readonly string root;
    private string PathName => Path.Combine(root, "viewer-recent.json");
    internal LabRecentServerStore(string? directory = null) => root = directory ?? LabCertificates.ConfigDirectory;

    private static bool ValidPin(string? pin) => pin is { Length: 64 } && pin.All(Uri.IsHexDigit);

    // Favorite entries are always first; search never changes the stored catalog.
    internal static IEnumerable<LabRecentServer> Filter(IEnumerable<LabRecentServer> entries, string? search)
    {
        string term = (search ?? "").Trim();
        string compact = term.Replace("-", "").Replace(" ", "");
        return entries.Where(e => term.Length == 0 ||
            e.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            e.DisplayServerId.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            (compact.Length > 0 && (e.ServerId.Contains(compact, StringComparison.OrdinalIgnoreCase) || e.ShortId.Contains(compact, StringComparison.Ordinal))))
            .OrderByDescending(e => e.Favorite).ThenByDescending(e => e.LastConnectedUtc);
    }
    private static LabRecentServer Normalize(LabRecentServer entry)
    {
        if (entry is null || !ValidPin(entry.Pin) || entry.Alias is null || entry.Alias.Length > 80 ||
            entry.Alias.Any(char.IsControl) || entry.Route is null || entry.Route.Length > 100 ||
            entry.Route.Any(char.IsControl) || entry.ProfileId is null || entry.ProfileId.Length > 64 ||
            (entry.ProfileId.Length > 0 && !Guid.TryParseExact(entry.ProfileId, "N", out _)) ||
            entry.Directory is null || entry.Stun is null || entry.Stun.Length > 512 ||
            entry.Stun.Any(char.IsControl) || (entry.Interactive && entry.Password) ||
            entry.ProtectedPassword is null || entry.ProtectedPassword.Length > LabSavedPasswordProtection.MaxCiphertextCharacters ||
            entry.ShortId is null || (entry.ShortId.Length > 0 && (!entry.IsId || LabShortId.Normalize(entry.ShortId) != entry.ShortId)))
            throw new InvalidDataException("Invalid recent server entry.");
        if (entry.IsId)
        {
            string hint = LabLanDiscovery.ParseHint(entry.LanHint)?.ToString() ?? "";
            string origin = LabIdDirectory.DirectoryUri(entry.Directory).AbsoluteUri;
            if (!entry.Interactive && !entry.Password && entry.ProfileId.Length == 0)
                throw new InvalidDataException("Paired ID history requires a saved profile.");
            if (entry.P2p) LabP2pPipe.ValidateStun(entry.Stun);
            if (entry.Interactive && !entry.TryLan && !entry.P2p)
                throw new InvalidDataException("No interactive ID route.");
            return entry with { Pin = entry.Pin.ToUpperInvariant(), Alias = entry.Alias.Trim(), Directory = origin, LanHint = hint };
        }
        if (entry.ProfileId.Length == 0 || entry.Interactive)
            throw new InvalidDataException("Direct history requires an existing saved profile.");
        return entry with { Pin = entry.Pin.ToUpperInvariant(), Alias = entry.Alias.Trim(), Stun = "", LanHint = "" };
    }
    private List<LabRecentServer> Read()
    {
        if (!File.Exists(PathName)) return new();
        var info = new FileInfo(PathName);
        if (info.Length > 1024 * 1024) throw new InvalidDataException("Recent server catalog exceeds limit.");
        var entries = JsonSerializer.Deserialize<List<LabRecentServer>>(File.ReadAllText(PathName))
            ?? throw new InvalidDataException("Invalid recent server catalog.");
        if (entries.Count > Capacity) throw new InvalidDataException("Too many recent servers.");
        var normalized = entries.Select(Normalize).ToList();
        if (normalized.Select(e => e.Pin).Distinct(StringComparer.Ordinal).Count() != normalized.Count)
            throw new InvalidDataException("Duplicate recent server identities.");
        return normalized.OrderByDescending(e => e.LastConnectedUtc).ToList();
    }
    private T WithLock<T>(Func<T> action)
    {
        Directory.CreateDirectory(root);
        FileStream? file = null;
        for (int i = 0; i < 10; i++)
        {
            try { file = new FileStream(Path.Combine(root, "viewer-recent.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None); break; }
            catch (IOException) when (i < 9) { Thread.Sleep(25); }
        }
        using (file ?? throw new IOException("Recent server catalog is locked.")) return action();
    }
    private void Save(List<LabRecentServer> entries)
    {
        string temp = Path.Combine(root, "viewer-recent." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(entries));
            File.Move(temp, PathName, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal IReadOnlyList<LabRecentServer> Load() => WithLock(Read);
    internal void RecordSuccessful(LabRecentServer entry)
    {
        // Only SavePassword may introduce a credential, never connection history.
        if (entry is null) throw new InvalidDataException("Invalid recent server entry.");
        var valid = Normalize(entry with { ProtectedPassword = "" });
        WithLock(() =>
        {
            var entries = Read();
            var prior = entries.FirstOrDefault(e => e.Pin == valid.Pin);
            entries.RemoveAll(e => e.Pin == valid.Pin);
            // Preserve the operator's alias and the verified ID route when
            // a later direct-IP session uses the same identity.
            if (prior is not null)
                valid = !valid.IsId && prior.IsId
                    ? prior with { LastConnectedUtc = valid.LastConnectedUtc, Route = valid.Route }
                    : valid with { Alias = prior.Alias, Favorite = prior.Favorite, LanHint = valid.IsId && valid.LanHint.Length == 0 ? prior.LanHint : valid.LanHint,
                        ShortId = valid.ShortId.Length == 0 && valid.Directory == prior.Directory ? prior.ShortId : valid.ShortId,
                        ProtectedPassword = prior.PasswordScope == valid.PasswordScope ? prior.ProtectedPassword : "" };
            entries.Insert(0, valid);
            Save(entries.OrderByDescending(e => e.Favorite).ThenByDescending(e => e.LastConnectedUtc).Take(Capacity).ToList());
            return true;
        });
    }
    internal void Rename(string pin, string alias) => Change(pin, e => Normalize(e with { Alias = alias }));
    internal void SetFavorite(string pin, bool favorite) => Change(pin, e => e with { Favorite = favorite });
    internal void EditConnection(string pin, bool tryLan, bool p2p, string hint) => Change(pin, e =>
    {
        if (!e.IsId || !e.Interactive)
            throw new InvalidDataException("Only interactive ID entries support route preferences.");
        if (!tryLan && !p2p) throw new InvalidDataException("Enable at least one connection route.");
        string address = tryLan ? LabLanDiscovery.ParseHint(hint)?.ToString() ?? "" : "";
        return Normalize(e with { TryLan = tryLan, P2p = p2p, LanHint = address });
    });
    internal void SavePassword(LabRecentServer reviewed, string password)
    {
        string scope = Normalize(reviewed).PasswordScope ?? throw new InvalidDataException("This server does not support saved passwords.");
        string encrypted = LabSavedPasswordProtection.Protect(password, scope);
        Change(reviewed.Pin, current =>
        {
            if (current.PasswordScope != scope) throw new InvalidDataException("Server identity or authentication settings changed. Refresh the list.");
            return current with { ProtectedPassword = encrypted };
        });
    }
    internal LabSavedPassword? LoadPassword(LabRecentServer target)
    {
        var scope = Normalize(target).PasswordScope;
        if (scope is null) return null;
        var match = WithLock(() => Read().SingleOrDefault(e => e.PasswordScope == scope));
        return match is { HasSavedPassword: true }
            ? new LabSavedPassword(scope, match.ProtectedPassword,
                LabSavedPasswordProtection.Unprotect(match.ProtectedPassword, scope)) : null;
    }
    internal void ForgetPassword(LabRecentServer reviewed)
    {
        string? scope = Normalize(reviewed).PasswordScope;
        Change(reviewed.Pin, current =>
        {
            if (scope is null || current.PasswordScope != scope)
                throw new InvalidDataException("Server authentication settings changed. Refresh the list.");
            return current with { ProtectedPassword = "" };
        });
    }
    internal void ForgetRejectedPassword(LabSavedPassword rejected)
    {
        WithLock(() =>
        {
            var entries = Read();
            int i = entries.FindIndex(e => e.PasswordScope == rejected.Scope &&
                e.ProtectedPassword == rejected.Ciphertext);
            if (i >= 0)
            {
                entries[i] = entries[i] with { ProtectedPassword = "" };
                Save(entries);
            }
            return true;
        });
    }
    internal void Remove(string pin) => Change(pin, _ => null);
    private void Change(string pin, Func<LabRecentServer, LabRecentServer?> transform)
    {
        if (!ValidPin(pin)) throw new InvalidDataException("Invalid recent server identity.");
        WithLock(() =>
        {
            var entries = Read();
            int i = entries.FindIndex(e => e.Pin == pin.ToUpperInvariant());
            if (i < 0) throw new InvalidDataException("Recent server no longer exists.");
            var changed = transform(entries[i]);
            if (changed is null) entries.RemoveAt(i); else entries[i] = changed;
            Save(entries);
            return true;
        });
    }
}
