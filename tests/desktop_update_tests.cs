// SPDX-License-Identifier: GPL-2.0-or-later
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using TJ.RemoteAccess.Updates;
using Xunit;

public sealed class DesktopUpdateTests
{
    private const long Run=1234, Artifact=5678;
    private static readonly string Revision=new('a',40);
    private static readonly string Digest=new('B',64);
    private static readonly Version NewVersion=new(0,5,12);
    private static readonly Version CurrentVersion=new(0,5,11);
    private static DesktopUpdate Parse(DesktopUpdateKind kind=DesktopUpdateKind.Product,
        string eventName="push",string branch=DesktopUpdateCatalog.PreviewBranch,bool expired=false,
        string conclusion="success",long headRepository=42,string? artifactDigest=null,
        bool duplicate=false,string? wrongRevision=null)
    {
        var info=new {
            id=Run,path=".github/workflows/"+DesktopUpdateCatalog.Workflow(kind),head_sha=Revision,head_branch=branch,
            @event=eventName,status="completed",conclusion,
            repository=new {full_name=DesktopUpdateCatalog.Repository,id=42},
            head_repository=new {full_name=DesktopUpdateCatalog.Repository}
        };
        var artifact=new {
            id=Artifact,name=DesktopUpdateCatalog.Name(kind,NewVersion),size_in_bytes=1000L,expired,
            digest=artifactDigest??"sha256:"+Digest,
            workflow_run=new{id=Run,head_sha=wrongRevision??Revision,head_branch=branch,repository_id=42,head_repository_id=headRepository}
        };
        return DesktopUpdateCatalog.Parse(kind,branch,Run,JsonSerializer.SerializeToElement(info),
            JsonSerializer.SerializeToElement(new {artifacts=duplicate?new[]{artifact,artifact}:new[]{artifact}}));
    }
    [Fact] public void ProductAndManagerUseSeparateExactChannels()
    {
        var product=Parse();
        var manager=Parse(DesktopUpdateKind.Manager);
        Assert.Equal(NewVersion,product.Version);
        Assert.Equal("TJ.RemoteAccess-0.5.12-preview-Compact-Setup-win-x64.exe",product.Exe);
        Assert.Equal("TJ.RemoteAccess.DirectoryManager.exe",manager.Exe);
        Assert.Equal(Revision,manager.Revision);
        Assert.Equal(Artifact,product.Artifact);
    }
    [Fact] public void RejectsForkExpiredDuplicateWrongRevisionOrUntrustedRun()
    {
        Assert.Throws<InvalidDataException>(()=>Parse(eventName:"pull_request"));
        Assert.Throws<InvalidDataException>(()=>Parse(branch:"feature/foreign"));
        Assert.Throws<InvalidDataException>(()=>Parse(conclusion:"failure"));
        Assert.Throws<InvalidDataException>(()=>Parse(expired:true));
        Assert.Throws<InvalidDataException>(()=>Parse(headRepository:43));
        Assert.Throws<InvalidDataException>(()=>Parse(artifactDigest:"md5:123"));
        Assert.Throws<InvalidDataException>(()=>Parse(duplicate:true));
        Assert.Throws<InvalidDataException>(()=>Parse(wrongRevision:new string('c',40)));
    }
    [Fact] public void NeverStagesDowngradeOrSameVersion()
    {
        var a=Parse();
        DesktopUpdateCatalog.RequireNewer(a,CurrentVersion);
        Assert.Throws<InvalidDataException>(()=>DesktopUpdateCatalog.RequireNewer(a,NewVersion));
        Assert.Throws<InvalidDataException>(()=>DesktopUpdateCatalog.RequireNewer(a,new Version(0,5,13)));
    }

    [Fact]
    public void DownloadAvailabilityDoesNotRequireAnInstalledCli()
    {
        Assert.True(DesktopUpdateCatalog.CanDownload(false,NewVersion,CurrentVersion,false));
        Assert.False(DesktopUpdateCatalog.CanDownload(true,NewVersion,CurrentVersion,false));
        Assert.False(DesktopUpdateCatalog.CanDownload(false,null,CurrentVersion,false));
        Assert.False(DesktopUpdateCatalog.CanDownload(false,CurrentVersion,CurrentVersion,false));
        Assert.True(DesktopUpdateCatalog.CanDownload(false,CurrentVersion,CurrentVersion,true));
        Assert.Equal("Download in browser...",DesktopUpdateCatalog.DownloadButtonLabel(false));
        Assert.Contains("GitHub CLI",DesktopUpdateCatalog.DownloadButtonLabel(true));
        Assert.Contains("Update & Restart",DesktopUpdateCatalog.DownloadHelp(false));
        Assert.Contains("Open Actions",DesktopUpdateCatalog.DownloadHelp(true));
        Assert.Equal("https://github.com/"+DesktopUpdateCatalog.Repository+"/actions/runs/1234",
            DesktopUpdateCatalog.ActionsUrl(1234));
        Assert.Throws<InvalidDataException>(()=>DesktopUpdateCatalog.ActionsUrl(0));
    }

    private static (string Path,DesktopUpdate Artifact,string Payload) ZipFixture(string folder,
        DesktopUpdateKind kind=DesktopUpdateKind.Product,bool wrongInnerHash=false,bool wrongRevision=false,
        string? extraEntry=null,bool duplicate=false,bool sidecarMismatch=false,bool wrongSourceHash=false)
    {
        var a=Parse(kind);
        string payload="safe non-executable fixture";
        string sha=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)));
        string file=Path.Combine(folder,"fixture.zip");
        using(var zip=new ZipArchive(File.Create(file),ZipArchiveMode.Create))
        {
            void Add(string name,string data)
            {using var w=new StreamWriter(zip.CreateEntry(name).Open(),new System.Text.UTF8Encoding(false));w.Write(data);}
            Add(a.Exe,payload);
            string manifest=kind==DesktopUpdateKind.Product?"compact-size-report.json":"manager-manifest.json";
            string expected=wrongInnerHash?new string('F',64):sha;
            Add(manifest,JsonSerializer.Serialize(new{name=a.Exe,version=a.PreviewVersion,sourceRevision=wrongRevision?new string('c',40):Revision,
                bytes=payload.Length,sha256=expected,distribution="single-file",unsigned=true,
                sourceSha256=wrongSourceHash?new string('D',64):Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("source fixture")))}));
            Add(a.Exe+".sha256",(sidecarMismatch?new string('C',64):expected)+"  "+a.Exe);
            Add("source.zip","source fixture");
            if(kind==DesktopUpdateKind.Manager){Add("LICENSE","license fixture");Add("defender-scan.json","{}");}
            else {Add("runtime-provenance.json","{}");Add("p2p-dependencies.zip","dependency fixture");}
            if(extraEntry is not null)Add(extraEntry,"fixture");
            if(duplicate)Add(a.Exe.ToLowerInvariant(),"different");
        }
        return(file,a with{Bytes=new FileInfo(file).Length,Digest=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))},payload);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidArtifactIsOnlyStagedNotExecuted(bool manager)
    {
        DesktopUpdateKind kind=manager?DesktopUpdateKind.Manager:DesktopUpdateKind.Product;
        using var tmp=new TestFolder();
        var fixture=ZipFixture(tmp.Path,kind);
        var stage=await DesktopUpdateCatalog.StageAsync(fixture.Path,fixture.Artifact,CurrentVersion,CancellationToken.None,tmp.Path);
        Assert.Equal(fixture.Payload,File.ReadAllText(stage.Executable));
        Assert.Equal(fixture.Artifact.Exe,Path.GetFileName(stage.Executable));
        Assert.False(File.Exists(stage.Executable+".pending"));
        if(OperatingSystem.IsWindows())Assert.Contains("ZoneId=3",File.ReadAllText(stage.Executable+":Zone.Identifier"));
        Assert.Equal("source fixture",File.ReadAllText(Path.Combine(stage.Folder,"source.zip")));
        Assert.True(File.Exists(Path.Combine(stage.Folder,kind==DesktopUpdateKind.Manager?"defender-scan.json":"p2p-dependencies.zip")));
    }
    [Theory]
    [InlineData("../escape.exe",false,false,false,false)]
    [InlineData("sub/file.exe",false,false,false,false)]
    [InlineData("file.exe:stream",false,false,false,false)]
    [InlineData(null,true,false,false,false)]
    [InlineData(null,false,true,false,false)]
    [InlineData(null,false,false,true,false)]
    [InlineData(null,false,false,false,true)]
    public async Task RefusesTamperedOrUnsafePackage(string? extra,bool duplicate,bool inner,bool revision,bool sidecar)
    {
        using var tmp=new TestFolder();
        var fixture=ZipFixture(tmp.Path,wrongInnerHash:inner,wrongRevision:revision,extraEntry:extra,duplicate:duplicate,sidecarMismatch:sidecar);
        await Assert.ThrowsAsync<InvalidDataException>(()=>DesktopUpdateCatalog.StageAsync(fixture.Path,fixture.Artifact,CurrentVersion,CancellationToken.None,tmp.Path));
        Assert.Empty(Directory.GetDirectories(tmp.Path));
    }
    [Fact] public async Task RejectsProductSourceDigestMismatch()
    {
        using var tmp=new TestFolder();
        var f=ZipFixture(tmp.Path,wrongSourceHash:true);
        await Assert.ThrowsAsync<InvalidDataException>(()=>DesktopUpdateCatalog.StageAsync(f.Path,f.Artifact,CurrentVersion,CancellationToken.None,tmp.Path));
        Assert.Empty(Directory.GetDirectories(tmp.Path));
    }
    [Fact] public async Task RejectsOuterDigestMismatchBeforeExtracting()
    {
        using var tmp=new TestFolder();
        var f=ZipFixture(tmp.Path);
        await Assert.ThrowsAsync<InvalidDataException>(()=>DesktopUpdateCatalog.StageAsync(f.Path,f.Artifact with{Digest=new string('F',64)},CurrentVersion,CancellationToken.None,tmp.Path));
        Assert.Empty(Directory.GetDirectories(tmp.Path));
    }
    [Fact] public async Task CancellationDoesNotStageExecutable()
    {
        using var tmp=new TestFolder();
        var f=ZipFixture(tmp.Path);
        using var stop=new CancellationTokenSource();stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>DesktopUpdateCatalog.StageAsync(f.Path,f.Artifact,CurrentVersion,stop.Token,tmp.Path));
        Assert.Empty(Directory.GetDirectories(tmp.Path));
    }
    [Fact]
    public async Task CompactDownloadRetainsOriginalZipAndDoesNotUseManagerVersion()
    {
        using var tmp=new TestFolder();
        var f=ZipFixture(tmp.Path);
        // The same package cannot replace the installed version via updater.
        await Assert.ThrowsAsync<InvalidDataException>(async ()=>await DesktopUpdateCatalog.StageAsync(
            f.Path,f.Artifact,NewVersion,CancellationToken.None,tmp.Path));
        var saved=await DesktopUpdateCatalog.SaveCompactAsync(f.Path,f.Artifact,tmp.Path,CancellationToken.None);
        Assert.Equal(f.Payload,File.ReadAllText(saved.Executable));
        string original=Path.Combine(saved.Folder,f.Artifact.Name+".zip");
        Assert.Equal(File.ReadAllBytes(f.Path),File.ReadAllBytes(original));
        Assert.Equal("source fixture",File.ReadAllText(Path.Combine(saved.Folder,"source.zip")));
        Assert.True(File.Exists(Path.Combine(saved.Folder,"p2p-dependencies.zip")));
        Assert.False(File.Exists(saved.Executable+".pending"));
        if(OperatingSystem.IsWindows())
        {
            Assert.Contains("ZoneId=3",File.ReadAllText(saved.Executable+":Zone.Identifier"));
            Assert.Contains("ZoneId=3",File.ReadAllText(original+":Zone.Identifier"));
        }
        var second=await DesktopUpdateCatalog.SaveCompactAsync(f.Path,f.Artifact,tmp.Path,CancellationToken.None);
        Assert.NotEqual(saved.Folder,second.Folder);
        Assert.Equal(File.ReadAllBytes(f.Path),File.ReadAllBytes(original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompactDownloadRejectsTamperedZipOrSourceAndLeavesNoOutput(bool source)
    {
        using var tmp=new TestFolder();
        var f=ZipFixture(tmp.Path,wrongSourceHash:source);
        var a=source?f.Artifact:f.Artifact with {Digest=new string('F',64)};
        await Assert.ThrowsAsync<InvalidDataException>(()=>DesktopUpdateCatalog.SaveCompactAsync(
            f.Path,a,tmp.Path,CancellationToken.None));
        Assert.Empty(Directory.GetDirectories(tmp.Path));
    }

    [Fact]
    public void CompactDownloadCannotSaveManagerPackageOrUseMissingFolder()
    {
        using var tmp=new TestFolder();
        var f=ZipFixture(tmp.Path,DesktopUpdateKind.Manager);
        Assert.Throws<InvalidDataException>(()=>{_ = DesktopUpdateCatalog.SaveCompactAsync(f.Path,f.Artifact,tmp.Path,CancellationToken.None);});
        var missing=Path.Combine(tmp.Path,"not-created");
        Assert.Throws<DirectoryNotFoundException>(()=>{_ = DesktopUpdateCatalog.SaveCompactAsync(f.Path,Parse(),missing,CancellationToken.None);});
        Assert.Empty(Directory.GetDirectories(tmp.Path));
    }

    [Fact]
    public async Task CanceledCompactDownloadLeavesNoOutput()
    {
        using var tmp=new TestFolder();
        var f=ZipFixture(tmp.Path);
        using var stop=new CancellationTokenSource();stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>DesktopUpdateCatalog.SaveCompactAsync(
            f.Path,f.Artifact,tmp.Path,stop.Token));
        Assert.Empty(Directory.GetDirectories(tmp.Path));
    }

    private sealed class TestFolder:IDisposable
    {
        internal string Path {get;}=Directory.CreateTempSubdirectory("tjra-update-test-").FullName;
        public void Dispose()=>Directory.Delete(Path,true);
    }
}
