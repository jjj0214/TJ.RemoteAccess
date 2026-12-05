// SPDX-License-Identifier: GPL-2.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using TJ.RemoteAccess.Updates;

namespace TJ.RemoteAccess.DirectoryManager;

internal sealed record ManagerAppCopy(string Id, DesktopUpdate Artifact, Dictionary<string,string> Hashes)
{
    public override string ToString() => Artifact.PreviewVersion + " / " + Artifact.Revision[..8] + " / " + Id[..8];
}

// Local, per-user side-by-side installations. Never overwrite the running
// executable, settings, remote Directory, or a previous version.
internal sealed class ManagerAppStore
{
    internal const string ExeName = "TJ.RemoteAccess.DirectoryManager.exe";
    internal const string ReceiptName = "manager-app-receipt.json";
    internal static readonly Version MinHandoff = new(0,5,11);
    private static readonly string[] Required =
        [ExeName,ExeName+".sha256","manager-manifest.json","source.zip","LICENSE"];
    private static readonly string[] Optional =
        ["DIRECTORY_MANAGER_0_5_9_KO.md","PRESENCE_UPDATE_0_5_12_KO.md",
         "DIRECTORY_MANAGER_APP_UPDATE_0_5_11_KO.md","defender-scan.json"];
    private readonly string root;
    internal ManagerAppStore(string folder) { root=Path.GetFullPath(folder); }
    internal static ManagerAppStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs","TJ.RemoteAccess.DirectoryManager","Versions"));
    internal string Root => root;
    private static bool Hex(string? s,int n) => s is not null && s.Length==n && s.All(Uri.IsHexDigit);
    private static bool IsId(string? s) => s is not null && Guid.TryParseExact(s,"N",out var id) &&
        id.ToString("N")==s;
    private static bool AllowedFile(string name) => Required.Contains(name,StringComparer.Ordinal) ||
        Optional.Contains(name,StringComparer.Ordinal);

    internal static void NoLinks(string path)
    {
        // Check existing ancestors too. The managed root and copied files
        // must be ordinary paths under the current user's local profile.
        for (string? p=Path.GetFullPath(path);p is not null;p=Path.GetDirectoryName(p))
        {
            try
            {
                if ((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Reparse point is not allowed in Manager app storage.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (Path.GetPathRoot(p)==p) break;
        }
    }
    private void EnsureRoot()
    {
        NoLinks(root);
        Directory.CreateDirectory(root);
        NoLinks(root);
    }
    internal FileStream Lock()
    {
        EnsureRoot();
        string path=Path.Combine(root,".update.lock");
        NoLinks(path);
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    internal string Folder(ManagerAppCopy copy)
    {
        if (!IsId(copy.Id)) throw new InvalidDataException("Invalid Manager copy identity.");
        string path=Path.Combine(root,copy.Id);
        NoLinks(path);
        return path;
    }
    private static void ValidateArtifact(DesktopUpdate artifact)
    {
        if (artifact is null || artifact.Kind!=DesktopUpdateKind.Manager || artifact.Version is null ||
            artifact.Version<MinHandoff || artifact.Version.Major!=0 || artifact.Version.Minor!=5 ||
            artifact.Version.Build>99999 || artifact.Version.Revision!=-1 || !DesktopUpdateCatalog.AllowedBranch(artifact.Branch) ||
            artifact.Name!=DesktopUpdateCatalog.Name(artifact.Kind,artifact.Version) ||
            !Hex(artifact.Revision,40) || !Hex(artifact.Digest,64) ||
            artifact.Run<=0 || artifact.Artifact<=0 || artifact.Bytes is <1 or >DesktopUpdateCatalog.MaxZip)
            throw new InvalidDataException("Invalid retained Manager artifact.");
    }
    private static void ValidateReceipt(ManagerAppCopy copy)
    {
        if (copy is null || !IsId(copy.Id) || copy.Hashes is null ||
            copy.Hashes.Count<Required.Length || copy.Hashes.Count>Required.Length+Optional.Length ||
            !Required.All(copy.Hashes.ContainsKey) ||
            copy.Hashes.Any(x=>!AllowedFile(x.Key)||!Hex(x.Value,64)))
            throw new InvalidDataException("Invalid Manager app receipt.");
        ValidateArtifact(copy.Artifact);
    }
    private static string[] Inspect(string folder,bool receiptExpected)
    {
        NoLinks(folder);
        var files=Directory.EnumerateFileSystemEntries(folder).Take(Required.Length+Optional.Length+2).ToArray();
        var names=new HashSet<string>(StringComparer.Ordinal);
        long total=0;
        foreach (string file in files)
        {
            string name=Path.GetFileName(file);
            var attributes=File.GetAttributes(file);
            if ((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0 ||
                !(AllowedFile(name)||(receiptExpected&&name==ReceiptName)) || !names.Add(name))
                throw new InvalidDataException("Unexpected file or directory in Manager app copy.");
            long size=new FileInfo(file).Length;
            if (size<1 || (total+=size)>DesktopUpdateCatalog.MaxZip+65536)
                throw new InvalidDataException("Manager app copy size exceeds limit.");
        }
        if (!Required.All(names.Contains)||(receiptExpected&&!names.Remove(ReceiptName)))
            throw new InvalidDataException("Manager app copy is incomplete.");
        return names.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    }

    // Caller holds the local update lock. An existing browser ZIP or the
    // fixed GitHub CLI artifact GET is verified by the existing catalog.
    internal async Task<ManagerAppCopy> PrepareAsync(DesktopUpdate artifact,Version installed,
        string? originalZip,CancellationToken stop)
    {
        ValidateArtifact(artifact);
        DesktopUpdateCatalog.RequireNewer(artifact,installed);
        EnsureRoot();
        // No automatic deletion of retained versions, including failed
        // launches. This prevents uncontrolled storage growth.
        if (Directory.EnumerateDirectories(root).Take(12).Count()>=12)
            throw new IOException("Manager version storage has 12 folders. Review and remove unused old copies manually.");
        string? temp=null;
        StagedDesktopUpdate? staged=null;
        try
        {
            if (originalZip is null)
            {
                if (!File.Exists(DesktopUpdateCatalog.GitHubCli))
                    throw new FileNotFoundException("GitHub CLI unavailable. Download the original Actions ZIP in your browser.");
                temp=Directory.CreateTempSubdirectory("TJRA-manager-app-download-").FullName;
                originalZip=Path.Combine(temp,"artifact.zip");
                await ManagerProcess.RunAsync(DesktopUpdateCatalog.GitHubCli,
                    ["api","--hostname","github.com","--method","GET",
                    "repos/"+DesktopUpdateCatalog.Repository+"/actions/artifacts/"+artifact.Artifact+"/zip"],
                    TimeSpan.FromMinutes(5),binaryOutput:originalZip,cancellationToken:stop).ConfigureAwait(false);
            }
            // The existing catalog creates a unique child directory, checks
            // the original ZIP + manifest + executable, and marks MOTW.
            staged=await DesktopUpdateCatalog.StageAsync(originalZip,artifact,installed,stop,root).ConfigureAwait(false);
            var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (string name in Inspect(staged.Folder,false))
            {
                await using var stream=new FileStream(Path.Combine(staged.Folder,name),
                    FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous);
                hashes[name]=Convert.ToHexString(await SHA256.HashDataAsync(stream,stop).ConfigureAwait(false));
            }
            if (!string.Equals(staged.Digest,hashes[ExeName],StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Staged executable changed before retention.");
            var copy=new ManagerAppCopy(Path.GetFileName(staged.Folder),artifact,hashes);
            ValidateReceipt(copy);
            string receipt=Path.Combine(staged.Folder,ReceiptName);
            using (var f=new FileStream(receipt,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                await JsonSerializer.SerializeAsync(f,copy,cancellationToken:stop).ConfigureAwait(false);
                f.Flush(true);
            }
            stop.ThrowIfCancellationRequested();
            return copy;
        }
        catch
        {
            // Only the unique directory created for THIS operation.
            if (staged is not null)
            {
                try { NoLinks(staged.Folder); Directory.Delete(staged.Folder,true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
            }
            throw;
        }
        finally
        {
            if (temp is not null)
                try { Directory.Delete(temp,true); } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
    }

    private ManagerAppCopy Read(string id)
    {
        if (!IsId(id)) throw new InvalidDataException("Invalid Manager copy name.");
        string folder=Path.Combine(root,id);
        NoLinks(folder);
        string receipt=Path.Combine(folder,ReceiptName);
        NoLinks(receipt);
        using var stream=new FileStream(receipt,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (stream.Length is <1 or >65536) throw new InvalidDataException("Invalid receipt size.");
        var copy=JsonSerializer.Deserialize<ManagerAppCopy>(stream) ??
            throw new InvalidDataException("Missing Manager app receipt.");
        ValidateReceipt(copy);
        if (copy.Id!=id) throw new InvalidDataException("Receipt is in the wrong Manager app folder.");
        return copy;
    }
    internal ManagerAppCopy[] List()
    {
        EnsureRoot();
        var copies=new List<ManagerAppCopy>();
        foreach (string directory in Directory.EnumerateDirectories(root).Take(100))
            try { copies.Add(Read(Path.GetFileName(directory))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException) { }
        return copies.OrderByDescending(x=>x.Artifact.Version).ThenByDescending(x=>x.Artifact.Run).ToArray();
    }

    // Revalidate the receipt, every retained file and exact executable hash.
    // The returned read-only handle denies writes/deletion until launch.
    internal async Task<FileStream> VerifyForLaunchAsync(ManagerAppCopy reviewed,CancellationToken stop)
    {
        ValidateReceipt(reviewed);
        var actual=Read(reviewed.Id);
        if (actual.Artifact!=reviewed.Artifact || actual.Hashes.Count!=reviewed.Hashes.Count ||
            actual.Hashes.Any(x=>!reviewed.Hashes.TryGetValue(x.Key,out string? hash)||hash!=x.Value))
            throw new InvalidDataException("Reviewed Manager app receipt changed.");
        string folder=Folder(actual);
        if (!Inspect(folder,true).SequenceEqual(actual.Hashes.Keys.OrderBy(x=>x,StringComparer.Ordinal)))
            throw new InvalidDataException("Retained Manager app files changed.");
        string exe=Path.Combine(folder,ExeName);
        var pinned=new FileStream(exe,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous);
        try
        {
            foreach (var entry in actual.Hashes)
            {
                if (entry.Key==ExeName)
                {
                    if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(pinned,stop).ConfigureAwait(false)),
                        entry.Value,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Retained Manager executable SHA-256 mismatch.");
                }
                else
                {
                    using var f=new FileStream(Path.Combine(folder,entry.Key),FileMode.Open,FileAccess.Read,FileShare.Read);
                    if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(f,stop).ConfigureAwait(false)),
                        entry.Value,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Retained Manager evidence SHA-256 mismatch: "+entry.Key);
                }
            }
            if (OperatingSystem.IsWindows())
            {
                string zone=exe+":Zone.Identifier";
                using var marker=new FileStream(zone,FileMode.Open,FileAccess.Read,FileShare.Read);
                if (marker.Length is <1 or >4096)
                    throw new InvalidDataException("Invalid Internet zone marker.");
                using var reader=new StreamReader(marker);
                if (!reader.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Contains("ZoneId=3",StringComparer.Ordinal))
                    throw new InvalidDataException("Internet zone marker is missing or changed; re-prepare the original ZIP.");
            }
            pinned.Position=0;
            stop.ThrowIfCancellationRequested();
            return pinned;
        }
        catch { pinned.Dispose(); throw; }
    }
}
