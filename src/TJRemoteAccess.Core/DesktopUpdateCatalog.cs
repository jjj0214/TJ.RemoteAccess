// SPDX-License-Identifier: GPL-2.0-or-later
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using TJ.RemoteAccess.DirectoryManager;

namespace TJ.RemoteAccess.Updates;

internal enum DesktopUpdateKind { Product, Manager }
internal sealed record DesktopUpdate(DesktopUpdateKind Kind, string Branch, long Run, long Artifact,
    string Revision, Version Version, string Name, string Digest, long Bytes)
{
    internal string PreviewVersion => Version.ToString(3) + "-preview";
    internal string Exe => Kind == DesktopUpdateKind.Product ? Name + ".exe" : "TJ.RemoteAccess.DirectoryManager.exe";
}
internal sealed record StagedDesktopUpdate(string Folder, string Executable, string Digest);

internal static class DesktopUpdateCatalog
{
    internal const string Repository = "jjj0214/TJ.RemoteAccess";
    internal const string PreviewBranch = "feature/chatgpt-id-relay-connection";
    internal const long MaxZip = 512L * 1024 * 1024;
    private static bool Hex(string? s,int count) => s is not null && s.Length == count && s.All(Uri.IsHexDigit);
    internal static bool AllowedBranch(string branch) => branch is "main" or PreviewBranch;
    internal static string Workflow(DesktopUpdateKind kind) => kind == DesktopUpdateKind.Product ?
        "compact-installer.yml" : "directory-manager.yml";
    internal static string Name(DesktopUpdateKind kind, Version version) => "TJ.RemoteAccess-" + version.ToString(3) +
        (kind == DesktopUpdateKind.Product ? "-preview-Compact-Setup-win-x64" : "-Directory-Manager-win-x64");
    private static Version? ParseVersion(DesktopUpdateKind kind, string? name)
    {
        if (name is null) return null;
        string pattern = kind == DesktopUpdateKind.Product ?
            @"\ATJ\.RemoteAccess-(0\.5\.[0-9]{1,5})-preview-Compact-Setup-win-x64\z" :
            @"\ATJ\.RemoteAccess-(0\.5\.[0-9]{1,5})-Directory-Manager-win-x64\z";
        var m = Regex.Match(name,pattern,RegexOptions.CultureInvariant);
        if (!m.Success || !Version.TryParse(m.Groups[1].Value,out var v) || Name(kind,v) != name) return null;
        return v;
    }
    internal static Version InstalledVersion()
    {
        var v = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ??
            throw new InvalidOperationException("Installed version unavailable.");
        return new Version(v.Major,v.Minor,Math.Max(0,v.Build));
    }
    private static async Task<JsonDocument> ApiAsync(HttpClient http,string path,CancellationToken ct)
    {
        using var response = await http.GetAsync("https://api.github.com/repos/" + Repository + "/" + path,ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
    }
    private static HttpClient CreateHttp()
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=TimeSpan.FromSeconds(10), MaxResponseContentBufferSize=4*1024*1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TJRemoteAccess-UpdateCheck/1");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }
    internal static async Task<DesktopUpdate> FindAsync(DesktopUpdateKind kind,string branch,CancellationToken stop,long run=0)
    {
        if (!AllowedBranch(branch) || run<0) throw new InvalidDataException("Unsupported update channel.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=deadline.Token;
        using var http=CreateHttp();
        if (run==0)
        {
            using var list=await ApiAsync(http,"actions/workflows/"+Workflow(kind)+
                "/runs?status=success&branch="+Uri.EscapeDataString(branch)+"&per_page=1",ct).ConfigureAwait(false);
            var rows=list.RootElement.GetProperty("workflow_runs");
            if (rows.GetArrayLength()!=1) throw new InvalidDataException("No successful package build on selected channel.");
            run=rows[0].GetProperty("id").GetInt64();
        }
        using var info=await ApiAsync(http,"actions/runs/"+run,ct).ConfigureAwait(false);
        using var artifacts=await ApiAsync(http,"actions/runs/"+run+"/artifacts?per_page=100",ct).ConfigureAwait(false);
        return Parse(kind,branch,run,info.RootElement,artifacts.RootElement);
    }
    internal static DesktopUpdate Parse(DesktopUpdateKind kind,string branch,long run,JsonElement info,JsonElement artifacts)
    {
        string? revision=info.GetProperty("head_sha").GetString();
        if (!AllowedBranch(branch) || run<=0 || info.GetProperty("id").GetInt64()!=run ||
            info.GetProperty("path").GetString()!=".github/workflows/"+Workflow(kind) ||
            info.GetProperty("head_branch").GetString()!=branch ||
            info.GetProperty("event").GetString() is not ("push" or "workflow_dispatch") ||
            info.GetProperty("status").GetString()!="completed" || info.GetProperty("conclusion").GetString()!="success" ||
            info.GetProperty("repository").GetProperty("full_name").GetString()!=Repository ||
            info.GetProperty("head_repository").GetProperty("full_name").GetString()!=Repository || !Hex(revision,40))
            throw new InvalidDataException("Update run is not from the selected trusted successful workflow.");
        var rows=artifacts.GetProperty("artifacts").EnumerateArray().Select(a =>
            (Entry:a, Version:ParseVersion(kind,a.GetProperty("name").GetString()))).Where(a=>a.Version is not null).ToArray();
        if (rows.Length!=1) throw new InvalidDataException("Expected one exact update package.");
        var a=rows[0].Entry; var v=rows[0].Version!;
        string name=a.GetProperty("name").GetString()!;
        string digest=a.GetProperty("digest").GetString()??"";
        long id=a.GetProperty("id").GetInt64(), size=a.GetProperty("size_in_bytes").GetInt64();
        var arun=a.GetProperty("workflow_run");
        long repoId=info.GetProperty("repository").GetProperty("id").GetInt64();
        if (repoId<=0 || id<=0 || size<=0 || size>MaxZip ||
            a.GetProperty("expired").ValueKind!=JsonValueKind.False ||
            !digest.StartsWith("sha256:",StringComparison.Ordinal) || !Hex(digest[7..],64) ||
            arun.GetProperty("id").GetInt64()!=run || arun.GetProperty("head_sha").GetString()!=revision ||
            arun.GetProperty("head_branch").GetString()!=branch ||
            arun.GetProperty("repository_id").GetInt64()!=repoId ||
            arun.GetProperty("head_repository_id").GetInt64()!=repoId)
            throw new InvalidDataException("Artifact expired or provenance/digest is invalid.");
        return new(kind,branch,run,id,revision!.ToLowerInvariant(),v,name,digest[7..].ToUpperInvariant(),size);
    }
    internal static void RequireNewer(DesktopUpdate a,Version installed)
    {
        if (a.Version<=installed) throw new InvalidDataException("Only a newer preview version may be staged. No downgrade or same-version replacement.");
    }
    internal static string GitHubCli => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"GitHub CLI","gh.exe");
    // GitHub CLI is optional. Keep using the trusted standard install path;
    // do not execute an arbitrary gh.exe found in the working directory or PATH.
    internal static bool HasGitHubCli => File.Exists(GitHubCli);
    internal static string DownloadButtonLabel(bool cliAvailable) =>
        cliAvailable ? "Download & verify (GitHub CLI)" : "Download in browser...";
    internal static bool CanDownload(bool busy,Version? candidate,Version installed,bool distribution) =>
        !busy && candidate is not null && (distribution || candidate>installed);
    internal static string DownloadHelp(bool cliAvailable) => cliAvailable ?
        "Download & verify uses your existing GitHub CLI login. If it fails, use Open Actions and verify the original ZIP. No automatic sign-in." :
        "GitHub CLI is not installed at its supported path. Download in browser is available: sign in to GitHub, download the original artifact ZIP, then select it for verification or Update & Restart.";
    internal static string ActionsUrl(long run)
    {
        if (run<=0) throw new InvalidDataException("Invalid Actions run ID.");
        return "https://github.com/"+Repository+"/actions/runs/"+run.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    internal static Task<StagedDesktopUpdate> DownloadAsync(DesktopUpdate a,Version installed,CancellationToken stop)
    {
        RequireNewer(a,installed);
        return DownloadZipAsync(a,zip=>StageAsync(zip,a,installed,stop),stop);
    }

    // Distribution mode is not an installed-version update. A Manager can
    // download the same or older Product package for another computer, but
    // cannot use this path to replace/execute an installed application.
    private static void RequireCompactDestination(DesktopUpdate a,string destination)
    {
        if (a.Kind!=DesktopUpdateKind.Product)
            throw new InvalidDataException("Only Compact Installer packages can be saved here.");
        if (!Path.IsPathFullyQualified(destination) || !Directory.Exists(destination))
            throw new DirectoryNotFoundException("Select an existing absolute download folder.");
    }
    internal static Task<StagedDesktopUpdate> DownloadCompactAsync(DesktopUpdate a,string destination,CancellationToken stop)
    {
        RequireCompactDestination(a,destination);
        return DownloadZipAsync(a,zip=>SaveCompactAsync(zip,a,destination,stop),stop);
    }
    internal static Task<StagedDesktopUpdate> SaveCompactAsync(string zipPath,DesktopUpdate a,string destination,CancellationToken stop)
    {
        RequireCompactDestination(a,destination);
        return StageVerifiedAsync(zipPath,a,stop,null,Path.GetFullPath(destination));
    }
    private static async Task<StagedDesktopUpdate> DownloadZipAsync(DesktopUpdate a,
        Func<string,Task<StagedDesktopUpdate>> stage,CancellationToken stop)
    {
        if (!File.Exists(GitHubCli)) throw new FileNotFoundException("GitHub CLI not installed at standard path. Use browser download and Verify ZIP.");
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop);
        string temp=Directory.CreateTempSubdirectory("TJRA-update-download-").FullName;
        string zip=Path.Combine(temp,"artifact.zip");
        try
        {
            await ManagerProcess.RunAsync(GitHubCli,["api","--hostname","github.com","--method","GET",
                "repos/"+Repository+"/actions/artifacts/"+a.Artifact+"/zip"],TimeSpan.FromMinutes(5),
                binaryOutput:zip, cancellationToken:lifetime.Token).ConfigureAwait(false);
            return await stage(zip).ConfigureAwait(false);
        }
        finally { try { Directory.Delete(temp,true); } catch (IOException) {} catch (UnauthorizedAccessException) {} }
    }
    internal static Task<StagedDesktopUpdate> StageAsync(string zipPath,DesktopUpdate a,Version installed,
        CancellationToken stop,string? testRoot=null)
    {
        RequireNewer(a,installed);
        return StageVerifiedAsync(zipPath,a,stop,testRoot,null);
    }
    private static async Task<StagedDesktopUpdate> StageVerifiedAsync(string zipPath,DesktopUpdate a,
        CancellationToken stop,string? testRoot,string? downloadRoot)
    {
        if (!AllowedBranch(a.Branch) || a.Name!=Name(a.Kind,a.Version) || !Hex(a.Revision,40) ||
            !Hex(a.Digest,64) || a.Bytes is <1 or >MaxZip) throw new InvalidDataException("Invalid reviewed update metadata.");
        await using var stream=new FileStream(zipPath,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous);
        if (stream.Length!=a.Bytes || !Convert.ToHexString(await SHA256.HashDataAsync(stream,stop)).Equals(a.Digest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Original Actions ZIP SHA-256 or length mismatch.");
        stream.Position=0;
        using var archive=new ZipArchive(stream,ZipArchiveMode.Read);
        if (archive.Entries.Count is <1 or >30) throw new InvalidDataException("Unexpected package entry count.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach (var e in archive.Entries)
        {
            string name=e.FullName;
            int mode=(e.ExternalAttributes>>16)&0xf000;
            if (name.Length is <1 or >150 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') ||
                name.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) ||
                mode is not (0 or 0x8000) || !seen.Add(name) ||
                e.Length<0 || e.Length>MaxZip || (total+=e.Length)>MaxZip)
                throw new InvalidDataException("Unexpected archive path, duplicate, type or size.");
        }
        ZipArchiveEntry Entry(string name) => archive.GetEntry(name) ?? throw new InvalidDataException("Missing package file: "+name);
        string ReadSmall(string name)
        {
            var e=Entry(name);
            if (e.Length is <1 or >65536) throw new InvalidDataException("Invalid manifest size.");
            using var source=e.Open();
            byte[] bytes=new byte[(int)e.Length];
            source.ReadExactly(bytes);
            if (source.ReadByte()!=-1) throw new InvalidDataException("Manifest expanded beyond declared size.");
            using var reader=new StreamReader(new MemoryStream(bytes),new System.Text.UTF8Encoding(false,true));
            return reader.ReadToEnd();
        }
        var binary=Entry(a.Exe);
        string manifest=a.Kind==DesktopUpdateKind.Product?"compact-size-report.json":"manager-manifest.json";
        using var doc=JsonDocument.Parse(ReadSmall(manifest));
        var m=doc.RootElement;
        string hash=m.GetProperty("sha256").GetString()??"";
        if (!Hex(hash,64) || m.GetProperty("version").GetString()!=a.PreviewVersion ||
            m.GetProperty("sourceRevision").GetString()!=a.Revision ||
            m.GetProperty("bytes").GetInt64()!=binary.Length || binary.Length<1 ||
            (a.Kind==DesktopUpdateKind.Product && m.GetProperty("name").GetString()!=a.Exe) ||
            (a.Kind==DesktopUpdateKind.Manager && (m.GetProperty("distribution").GetString()!="single-file" ||
                m.GetProperty("unsigned").ValueKind!=JsonValueKind.True)))
            throw new InvalidDataException("Update manifest differs from reviewed package.");
        if (!string.Equals(ReadSmall(a.Exe+".sha256").Trim(),hash+"  "+a.Exe,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Executable sidecar digest differs from manifest.");
        var source = Entry("source.zip");
        if (source.Length < 1) throw new InvalidDataException("Corresponding source package is empty.");
        string? sourceHash = null;
        if (a.Kind==DesktopUpdateKind.Product)
        {
            sourceHash=m.GetProperty("sourceSha256").GetString();
            if (!Hex(sourceHash,64)) throw new InvalidDataException("Missing source package SHA-256.");
            _=Entry("runtime-provenance.json"); _=Entry("p2p-dependencies.zip");
        }
        else _=Entry("LICENSE");
        // Create a new, isolated staging directory, never replace the current
        // installation or execute downloaded code. Preserve Internet zone on Windows.
        string folder;
        if (downloadRoot is not null)
        {
            folder=Path.Combine(downloadRoot,a.Name+"-"+Guid.NewGuid().ToString("N"));
            if (Directory.Exists(folder)||File.Exists(folder)) throw new IOException("Download folder already exists.");
            Directory.CreateDirectory(folder);
        }
        else if (testRoot is not null)
        {
            folder=Path.Combine(testRoot,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }
        else folder=Directory.CreateTempSubdirectory("TJRA-verified-update-").FullName;
        try
        {
            string output=Path.Combine(folder,a.Exe);
            async Task CopyAsync(ZipArchiveEntry e,string path)
            {
                await using var src=e.Open();
                await using var dest=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
                byte[] buffer=new byte[65536];
                long count=0;
                int read;
                while ((read=await src.ReadAsync(buffer.AsMemory(),stop).ConfigureAwait(false))!=0)
                {
                    count+=read;
                    if (count>e.Length) throw new InvalidDataException("Archive expanded beyond declared size.");
                    await dest.WriteAsync(buffer.AsMemory(0,read),stop).ConfigureAwait(false);
                }
                if (count!=e.Length) throw new InvalidDataException("Extracted size mismatch.");
            }
            string pending=output+".pending";
            await CopyAsync(binary,pending).ConfigureAwait(false);
            await using (var verified=new FileStream(pending,FileMode.Open,FileAccess.Read,FileShare.Read))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(verified,stop)).Equals(hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Executable SHA-256 mismatch.");
            if (OperatingSystem.IsWindows())
                await File.WriteAllTextAsync(pending+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",stop).ConfigureAwait(false);
            foreach (string name in a.Kind==DesktopUpdateKind.Product ?
                new[]{manifest,a.Exe+".sha256","source.zip","runtime-provenance.json","p2p-dependencies.zip"} :
                new[]{manifest,a.Exe+".sha256","source.zip","LICENSE"})
                await CopyAsync(Entry(name),Path.Combine(folder,name)).ConfigureAwait(false);
            if (sourceHash is not null)
            {
                await using var sourceFile=new FileStream(Path.Combine(folder,"source.zip"),FileMode.Open,FileAccess.Read,FileShare.Read);
                if (!Convert.ToHexString(await SHA256.HashDataAsync(sourceFile,stop)).Equals(sourceHash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Corresponding source SHA-256 mismatch.");
            }
            // Preserve optional Manager delivery notes and scanner evidence without
            // extracting arbitrary archive paths or interpreting them as trust.
            if (a.Kind==DesktopUpdateKind.Manager)
                foreach (string name in new[]{"DIRECTORY_MANAGER_0_5_9_KO.md","PRESENCE_UPDATE_0_5_12_KO.md","DIRECTORY_MANAGER_APP_UPDATE_0_5_11_KO.md","defender-scan.json"})
                    if (archive.GetEntry(name) is { } note) await CopyAsync(note,Path.Combine(folder,name)).ConfigureAwait(false);
            if (downloadRoot is not null)
            {
                // Retain the original Actions ZIP (including all source/license
                // material). Recheck the copied bytes before publishing the EXE.
                string saved=Path.Combine(folder,a.Name+".zip");
                stream.Position=0;
                await using(var destination=new FileStream(saved,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    await stream.CopyToAsync(destination,65536,stop).ConfigureAwait(false);
                }
                await using(var original=new FileStream(saved,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous))
                    if(original.Length!=a.Bytes || !Convert.ToHexString(await SHA256.HashDataAsync(original,stop)).Equals(a.Digest,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Saved Actions ZIP digest mismatch.");
                if(OperatingSystem.IsWindows())
                    await File.WriteAllTextAsync(saved+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",stop).ConfigureAwait(false);
            }
            stop.ThrowIfCancellationRequested();
            File.Move(pending,output);
            return new(folder,output,hash.ToUpperInvariant());
        }
        catch { try { Directory.Delete(folder,true); } catch (IOException) {} catch (UnauthorizedAccessException) {} throw; }
    }
}
