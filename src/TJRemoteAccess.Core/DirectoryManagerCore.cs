// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TJ.RemoteAccess.DirectoryManager;

internal sealed record DirectoryArtifact(long Run, long Id, string Revision, string Branch, string Digest, long Bytes);
internal static class ManagerCore
{
    internal const string Repository = "jjj0214/TJ.RemoteAccess";
    internal const string SshTarget = "ubuntu@161.33.174.88";
    internal const string Origin = "https://161.33.174.88:8443";
    internal const string Admin = "sudo -n -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --enrollment-admin /var/lib/tjra-directory/enrollment.json";
    internal const long MaxZip = 512L * 1024 * 1024;
    internal static bool Hex(string s, int n) => s.Length == n && s.All(Uri.IsHexDigit);
    internal static bool BranchAllowed(string s) => s is "main" or "feature/chatgpt-id-relay-connection";
    private static HttpClient CreateHttp()
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TJRA-DirectoryManager/0.5.14");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }
    internal sealed record DirectoryHealth(bool? ShortIds,bool? AutoEnrollment);
    internal static async Task<DirectoryHealth> HealthAsync()
    {
        using var http = CreateHttp();
        using var doc = JsonDocument.Parse(await http.GetStringAsync(Origin + "/health"));
        return ParseDirectoryHealth(doc.RootElement);
    }
    internal static bool? ParseHealth(JsonElement h) => ParseDirectoryHealth(h).ShortIds;
    internal static DirectoryHealth ParseDirectoryHealth(JsonElement h)
    {
        if (h.GetProperty("status").GetString() != "ready" ||
            h.GetProperty("relay").ValueKind != JsonValueKind.False ||
            h.GetProperty("enrollment").ValueKind != JsonValueKind.True)
            throw new InvalidDataException("Expected trusted HTTPS ready / relay=false / enrollment=true.");
        bool? OptionalFlag(string name)
        {
            if (!h.TryGetProperty(name,out var flag)) return null;
            return flag.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new InvalidDataException("Invalid Directory health field: "+name)
            };
        }
        return new DirectoryHealth(OptionalFlag("shortIds"),OptionalFlag("autoEnrollment"));
    }
    internal static string ShortIdStatus(bool? enabled) => enabled switch
    {
        true => "ENABLED",
        false => "DISABLED",
        null => "NOT_REPORTED"
    };
    private static async Task<JsonDocument> ApiAsync(HttpClient http, string path) =>
        JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/" + Repository + "/" + path));
    internal static async Task<DirectoryArtifact> FindAsync(long run, string branch)
    {
        if (!BranchAllowed(branch) || run < 0) throw new InvalidDataException("Invalid release channel or run.");
        using var http = CreateHttp();
        if (run == 0)
        {
            using var list = await ApiAsync(http, "actions/workflows/id-directory.yml/runs?status=success&branch=" +
                Uri.EscapeDataString(branch) + "&per_page=1");
            var rows = list.RootElement.GetProperty("workflow_runs");
            if (rows.GetArrayLength() != 1) throw new InvalidDataException("No successful Directory workflow.");
            run = rows[0].GetProperty("id").GetInt64();
        }
        using var details = await ApiAsync(http, "actions/runs/" + run);
        using var artifacts = await ApiAsync(http, "actions/runs/" + run + "/artifacts?per_page=100");
        return ParseArtifact(run, branch, details.RootElement, artifacts.RootElement);
    }
    internal static DirectoryArtifact ParseArtifact(long run, string branch, JsonElement info, JsonElement artifacts)
    {
        string? revision = info.GetProperty("head_sha").GetString();
        if (run <= 0 || !BranchAllowed(branch) || info.GetProperty("id").GetInt64() != run ||
            info.GetProperty("path").GetString() != ".github/workflows/id-directory.yml" ||
            info.GetProperty("head_branch").GetString() != branch ||
            info.GetProperty("status").GetString() != "completed" ||
            info.GetProperty("conclusion").GetString() != "success" ||
            info.GetProperty("repository").GetProperty("full_name").GetString() != Repository ||
            info.GetProperty("head_repository").GetProperty("full_name").GetString() != Repository ||
            revision is null || !Hex(revision, 40))
            throw new InvalidDataException("Run is not a successful trusted Directory build on the selected branch.");
        var rows = artifacts.GetProperty("artifacts").EnumerateArray().Where(a =>
            a.GetProperty("name").GetString() == "tjra-id-directory-linux").ToArray();
        if (rows.Length != 1) throw new InvalidDataException("Expected exactly one Directory artifact.");
        var a = rows[0];
        string digest = a.GetProperty("digest").GetString() ?? "";
        long id = a.GetProperty("id").GetInt64(), bytes = a.GetProperty("size_in_bytes").GetInt64();
        var arun = a.GetProperty("workflow_run");
        if (id <= 0 || bytes <= 0 || bytes > MaxZip ||
            a.GetProperty("expired").ValueKind != JsonValueKind.False ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || !Hex(digest[7..], 64) ||
            arun.GetProperty("id").GetInt64() != run ||
            arun.GetProperty("head_sha").GetString() != revision ||
            arun.GetProperty("head_branch").GetString() != branch ||
            arun.GetProperty("repository_id").GetInt64() != arun.GetProperty("head_repository_id").GetInt64() ||
            arun.GetProperty("repository_id").GetInt64() != info.GetProperty("repository").GetProperty("id").GetInt64())
            throw new InvalidDataException("Artifact provenance, expiration, or SHA-256 is invalid.");
        return new(run, id, revision.ToLowerInvariant(), branch, digest[7..].ToLowerInvariant(), bytes);
    }
    // Copy to an exclusively-created file before verification. Keep the verified
    // bytes locked against modification while scp reads them.
    internal static async Task<string> VerifyZipAsync(string path, DirectoryArtifact artifact)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > MaxZip || stream.Length != artifact.Bytes)
            throw new InvalidDataException("ZIP length does not match GitHub metadata.");
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        if (!hash.Equals(artifact.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ZIP SHA-256 differs from the successful Actions artifact.");
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count is < 1 or > 20000) throw new InvalidDataException("Invalid archive count.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            string pathName = entry.FullName.TrimEnd('/');
            string[] parts = pathName.Split('/');
            int mode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (parts[0] is not ("linux-x64" or "linux-arm64") ||
                parts.Any(p => p is "" or "." or ".." || p.Contains('\\') || p.Contains(':') || p.Any(char.IsControl)) ||
                !seen.Add(pathName) || mode is not (0 or 0x4000 or 0x8000) ||
                (parts.Length == 1 && !entry.FullName.EndsWith('/')) ||
                entry.Length < 0 || entry.Length > 256L*1024*1024 ||
                (total += entry.Length) > 1024L*1024*1024)
                throw new InvalidDataException("Unexpected ZIP path, type or size.");
        }
        string? version = null;
        foreach (string rid in new[] { "linux-x64", "linux-arm64" })
        {
            if (zip.GetEntry(rid + "/TJ.RemoteAccess.Directory") is null)
                throw new InvalidDataException("Missing Directory executable.");
            JsonDocument ReadMetadata(string file)
            {
                var e = zip.GetEntry(rid + "/" + file);
                if (e is null || e.Length is < 1 or > 2 * 1024 * 1024)
                    throw new InvalidDataException("Missing or oversized Directory metadata.");
                using var data = e.Open();
                return JsonDocument.Parse(data);
            }
            using var config = ReadMetadata("TJ.RemoteAccess.Directory.runtimeconfig.json");
            using var deps = ReadMetadata("TJ.RemoteAccess.Directory.deps.json");
            if (config.RootElement.GetProperty("runtimeOptions").GetProperty("tfm").GetString() != "net10.0")
                throw new InvalidDataException("Directory package requires .NET 10.");
            var versions = deps.RootElement.GetProperty("libraries").EnumerateObject()
                .Where(x => x.Name.StartsWith("TJ.RemoteAccess.Directory/", StringComparison.Ordinal))
                .Select(x => x.Name["TJ.RemoteAccess.Directory/".Length..]).ToArray();
            if (versions.Length != 1 || !Regex.IsMatch(versions[0], @"\A0\.5\.[0-9]+-preview\z") ||
                !int.TryParse(versions[0].Split('.')[2].Split('-')[0], out int patchVersion) || patchVersion < 6 ||
                (version is not null && version != versions[0]))
                throw new InvalidDataException("Unsupported or inconsistent Directory version.");
            version = versions[0];
        }
        return version!;
    }
    internal static string OpenSsh(string name)
    {
        if (name is not ("ssh.exe" or "scp.exe")) throw new ArgumentException("Unsupported executable.");
        string path = Path.Combine(Environment.SystemDirectory, "OpenSSH", name);
        return File.Exists(path) ? path : throw new FileNotFoundException("Install Windows OpenSSH Client: " + name);
    }
    internal static List<string> SshOptions(string key)
    {
        if (!File.Exists(key)) throw new FileNotFoundException("Choose the existing SSH key file.");
        return ["-i", Path.GetFullPath(key), "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
            "-o", "IdentitiesOnly=yes", "-o", "ConnectTimeout=12", "-o", "ServerAliveInterval=5",
            "-o", "ServerAliveCountMax=2", "-o", "ForwardAgent=no", "-o", "ClearAllForwardings=yes"];
    }
    // Interactive access is separate from the bounded noninteractive update
    // runner. Use the existing key and verified host, not a shell command string.
    internal static List<string> InteractiveSshArguments(string key)
    {
        var args = SshOptions(key);
        args[args.IndexOf("BatchMode=yes")] = "BatchMode=no";
        args.AddRange(["-o", "PreferredAuthentications=publickey",
            "-o", "PasswordAuthentication=no", "-o", "KbdInteractiveAuthentication=no",
            "-o", "ForwardX11=no", "-o", "PermitLocalCommand=no", "-o", "ProxyCommand=none",
            "-o", "ProxyJump=none", "-tt", SshTarget]);
        return args;
    }

    internal static void OpenInteractiveSsh(string key)
    {
        var arguments = InteractiveSshArguments(key);
        var start = new ProcessStartInfo(OpenSsh("ssh.exe"))
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // OS console handles the key passphrase and SSH I/O. Do not capture,
        // persist or treat terminal output as an authenticated Manager result.
        using var terminal = Process.Start(start) ?? throw new IOException("Could not launch Windows OpenSSH.");
    }

    internal static Task<string> RunAsync(string executable, IEnumerable<string> args,
        TimeSpan timeout, string? input = null, string? binaryOutput = null) =>
        ManagerProcess.RunAsync(executable, args, timeout, input, binaryOutput);
    internal static Task<string> SshAsync(string key, string command, string? input = null, int seconds = 45) =>
        RunAsync(OpenSsh("ssh.exe"), SshOptions(key).Concat(input is null ? ["-n", "-T", SshTarget, command] : ["-T", SshTarget, command]), TimeSpan.FromSeconds(seconds), input);
    internal static async Task<string> ApplyAsync(string key, string path, DirectoryArtifact artifact, string expectedCurrent, Action<string>? progress = null)
    {
        if (!Hex(expectedCurrent,40) || !Hex(artifact.Revision,40) || !Hex(artifact.Digest,64))
            throw new InvalidDataException("Expected reviewed revision and artifact digest.");
        progress?.Invoke("Checking trusted HTTPS and verifying package SHA-256");
        await HealthAsync();
        await VerifyZipAsync(path, artifact);
        progress?.Invoke("Creating protected remote staging folder");
        string remote = await SshAsync(key, "umask 077; mktemp -d /tmp/tjra-manager.XXXXXXXX");
        if (!Regex.IsMatch(remote, @"\A/tmp/tjra-manager\.[A-Za-z0-9]{8}\z"))
            throw new IOException("Unexpected remote staging path; no deployment attempted.");
        try
        {
            await using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // Re-hash while holding the file open against replacement.
                if (!Convert.ToHexString(await SHA256.HashDataAsync(locked)).Equals(artifact.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("ZIP changed after verification.");
                progress?.Invoke("Uploading verified ZIP via SCP");
                await RunAsync(OpenSsh("scp.exe"), SshOptions(key).Concat(["--", Path.GetFullPath(path), SshTarget + ":" + remote + "/artifact.zip"]), TimeSpan.FromMinutes(5));
            }
            progress?.Invoke("Remote SHA-256, release validation, switch and service health");
            return await SshAsync(key, "sudo -n bash -s -- apply " + expectedCurrent + " " +
                artifact.Revision + " " + artifact.Digest + " " + remote + "/artifact.zip",
                UpdateScript(), 240);
        }
        finally
        {
            try { await SshAsync(key, "rm -f -- " + remote + "/artifact.zip; rmdir -- " + remote); }
            catch { /* staging cleanup is best effort; never delete other paths */ }
        }
    }
    internal static Task<string> RollbackAsync(string key, string expectedCurrent, string expectedTarget)
    {
        if (!Hex(expectedCurrent,40) || !Hex(expectedTarget,40))
            throw new InvalidDataException("Expected current and rollback revisions.");
        return SshAsync(key, "sudo -n bash -s -- rollback " + expectedCurrent + " " + expectedTarget, UpdateScript(), 240);
    }
    // Read-only preflight uses the exact reviewed inspect prefix of the
    // updater, sent as a fixed shell argument, with stdin disabled.
    internal static string InspectCommand(string updater)
    {
        const string boundary = "\nmode=${1:-}";
        int i = updater.IndexOf(boundary, StringComparison.Ordinal);
        if (i < 0 || !updater[..i].Contains("if [[ ${1:-} == inspect && $# == 1 ]]; then", StringComparison.Ordinal))
            throw new InvalidDataException("Missing reviewed inspect boundary.");
        string script = updater[..i] + "\nexit 2\n";
        return "sudo -n bash -c '" + script.Replace("'", "'\\''") + "' tjra-inspect inspect";
    }
    internal static Task<string> ReadOnlySshAsync(string key, string command, Action<string>? progress = null) =>
        ManagerProcess.ReadOnlyRetryAsync(() => SshAsync(key, command, seconds: 25), progress);
    internal static Task<string> PreflightAsync(string key, Action<string>? progress = null) =>
        ReadOnlySshAsync(key, InspectCommand(UpdateScript()), progress);
    internal static string UpdateScript()
    {
        using var stream = typeof(ManagerCore).Assembly.GetManifestResourceStream("TJRA.DirectoryUpdate")
            ?? throw new IOException("Missing reviewed updater resource.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }
}
