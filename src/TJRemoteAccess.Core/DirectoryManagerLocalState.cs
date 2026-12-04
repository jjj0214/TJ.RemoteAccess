// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;

namespace TJ.RemoteAccess.DirectoryManager;

internal sealed record ManagerPreferences(string Channel, string RunId, bool RememberKeyPath, string KeyPath, string LastZipFolder)
{
    internal static ManagerPreferences Default => new("feature/chatgpt-id-relay-connection", "", false, "", "");
    internal ManagerPreferences Normalize()
    {
        string channel = ManagerCore.BranchAllowed(Channel ?? "") ? Channel! : Default.Channel;
        string run = long.TryParse(RunId, out long n) && n > 0 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        string key = RememberKeyPath && SafePath(KeyPath) ? KeyPath : "";
        string folder = SafePath(LastZipFolder) ? LastZipFolder : "";
        return new(channel, run, RememberKeyPath, key, folder);
    }
    private static bool SafePath(string? p) => !string.IsNullOrWhiteSpace(p) && p.Length <= 2048 &&
        Path.IsPathFullyQualified(p) && !p.Any(char.IsControl);
}
internal sealed class ManagerLocalState
{
    private readonly string root;
    private readonly object gate = new();
    internal ManagerLocalState(string root) { this.root = root; }
    internal static ManagerLocalState ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TJ.RemoteAccess", "DirectoryManager"));
    internal string Folder => root;
    private string PreferencesPath => Path.Combine(root, "preferences.json");
    internal ManagerPreferences Load()
    {
        try
        {
            var f = new FileInfo(PreferencesPath);
            if (!f.Exists || f.Length > 16384) return ManagerPreferences.Default;
            return (JsonSerializer.Deserialize<ManagerPreferences>(File.ReadAllText(f.FullName)) ??
                ManagerPreferences.Default).Normalize();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return ManagerPreferences.Default; }
    }
    internal void Save(ManagerPreferences prefs)
    {
        lock (gate)
        {
            Directory.CreateDirectory(root);
            string temp = Path.Combine(root, "preferences." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(prefs.Normalize()));
                File.Move(temp, PreferencesPath, overwrite:true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
    // Deliberately record only operation name, outcome and optional reviewed
    // revision IDs. Never store keys, code, command strings, paths, raw logs,
    // stderr or downloaded credentials in diagnostic history.
    internal void Record(string operation, string outcome, string? revision = null)
    {
        static string Safe(string s) => s.Length <= 80 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '/' or '.') ? s : "Other";
        lock (gate)
        {
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "manager-history.jsonl");
            var f = new FileInfo(path);
            if (f.Exists && f.Length > 1024 * 1024)
                File.Move(path, path + ".previous", overwrite:true);
            string json = JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, operation = Safe(operation),
                outcome = Safe(outcome), revision = revision is not null && ManagerCore.Hex(revision,40) ? revision : null });
            File.AppendAllText(path, json + Environment.NewLine);
        }
    }
}
