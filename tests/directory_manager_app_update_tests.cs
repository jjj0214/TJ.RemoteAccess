// SPDX-License-Identifier: GPL-2.0-or-later
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using TJ.RemoteAccess.DirectoryManager;
using TJ.RemoteAccess.Updates;
using Xunit;

public sealed class DirectoryManagerAppUpdateTests
{
    private sealed class Fixture : IDisposable
    {
        internal string Root {get;}=Directory.CreateTempSubdirectory("tjra-manager-app-test-").FullName;
        internal ManagerAppStore Store {get;}
        internal Fixture(){Store=new(Path.Combine(Root,"versions"));}
        internal (string,DesktopUpdate) Zip(int build=12)
        {
            var v=new Version(0,5,build); string revision=new('a',40);
            var bytes=System.Text.Encoding.UTF8.GetBytes("non-executable test fixture "+build);
            string exeHash=Convert.ToHexString(SHA256.HashData(bytes));
            string path=Path.Combine(Root,Guid.NewGuid().ToString("N")+".zip");
            using(var zip=new ZipArchive(File.Create(path),ZipArchiveMode.Create))
            {
                void Add(string name,string value)
                {using var w=new StreamWriter(zip.CreateEntry(name).Open(),new System.Text.UTF8Encoding(false));w.Write(value);}
                Add(ManagerAppStore.ExeName,System.Text.Encoding.UTF8.GetString(bytes));
                Add(ManagerAppStore.ExeName+".sha256",exeHash+"  "+ManagerAppStore.ExeName);
                Add("manager-manifest.json",JsonSerializer.Serialize(new {version=v.ToString(3)+"-preview",
                    sourceRevision=revision,bytes=bytes.Length,sha256=exeHash,distribution="single-file",unsigned=true}));
                Add("source.zip","source fixture");
                Add("LICENSE","license fixture");
                Add("DIRECTORY_MANAGER_APP_UPDATE_0_5_11_KO.md","guide fixture");
            }
            var a=new DesktopUpdate(DesktopUpdateKind.Manager,DesktopUpdateCatalog.PreviewBranch,
                100+build,200+build,revision,v,DesktopUpdateCatalog.Name(DesktopUpdateKind.Manager,v),
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),new FileInfo(path).Length);
            return(path,a);
        }
        internal async Task<ManagerAppCopy> Prepare(int build=12)
        {
            var (path,a)=Zip(build);
            using var gate=Store.Lock();
            return await Store.PrepareAsync(a,new Version(0,5,11),path,CancellationToken.None);
        }
        public void Dispose()=>Directory.Delete(Root,true);
    }
    [Fact] public async Task RetainsIndependentCopiesAndReverifiesEachForExplicitSwitch()
    {
        using var f=new Fixture();
        var original=Path.Combine(f.Root,"original.exe");
        File.WriteAllText(original,"original untouched");
        var first=await f.Prepare(12);
        var second=await f.Prepare(13);
        Assert.NotEqual(first.Id,second.Id);
        Assert.Equal(new[]{13,12},f.Store.List().Select(x=>x.Artifact.Version.Build).ToArray());
        Assert.Equal("original untouched",File.ReadAllText(original));
        foreach(var c in new[]{first,second})
        {
            using var handle=await f.Store.VerifyForLaunchAsync(c,CancellationToken.None);
            Assert.Equal(Path.Combine(f.Store.Folder(c),ManagerAppStore.ExeName),handle.Name);
            Assert.Equal("guide fixture",File.ReadAllText(Path.Combine(f.Store.Folder(c),"DIRECTORY_MANAGER_APP_UPDATE_0_5_11_KO.md")));
            Assert.Equal("source fixture",File.ReadAllText(Path.Combine(f.Store.Folder(c),"source.zip")));
        }
    }
    [Theory]
    [InlineData("TJ.RemoteAccess.DirectoryManager.exe")]
    [InlineData("source.zip")]
    [InlineData("manager-manifest.json")]
    [InlineData("LICENSE")]
    public async Task BlocksRetainedCopyIfAnyFileIsTampered(string name)
    {
        using var f=new Fixture();
        var c=await f.Prepare();
        File.AppendAllText(Path.Combine(f.Store.Folder(c),name),"tampered");
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.VerifyForLaunchAsync(c,CancellationToken.None));
    }
    [Fact] public async Task BlocksUnexpectedExecutableOrDirectory()
    {
        using var f=new Fixture();var c=await f.Prepare();
        File.WriteAllText(Path.Combine(f.Store.Folder(c),"unexpected.dll"),"fixture");
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.VerifyForLaunchAsync(c,CancellationToken.None));
    }
    [Fact] public async Task ReceiptIdentityAndReviewedMetadataMustMatch()
    {
        using var f=new Fixture();var c=await f.Prepare();
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.VerifyForLaunchAsync(c with{Id="../other"},CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.VerifyForLaunchAsync(c with{Artifact=c.Artifact with{Run=999}},CancellationToken.None));
        var path=Path.Combine(f.Store.Folder(c),ManagerAppStore.ReceiptName);
        File.WriteAllText(path,JsonSerializer.Serialize(c with{Id=Guid.NewGuid().ToString("N")}));
        Assert.Empty(f.Store.List());
    }
    [Fact] public async Task InvalidPackageAndCancellationLeavePreviousCopyUntouched()
    {
        using var f=new Fixture();var previous=await f.Prepare();
        var (path,a)=f.Zip(13);
        using var gate=f.Store.Lock();
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PrepareAsync(a with{Digest=new string('F',64)},new Version(0,5,12),path,CancellationToken.None));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Store.PrepareAsync(a,new Version(0,5,12),path,cancel.Token));
        Assert.Single(f.Store.List());
        Assert.Single(Directory.GetDirectories(f.Store.Root));
        using var handle=await f.Store.VerifyForLaunchAsync(previous,CancellationToken.None);
    }
    [Fact] public async Task NoAutomaticDowngradeOrSameVersionOrOldHandoffTarget()
    {
        using var f=new Fixture();using var gate=f.Store.Lock();
        var (path,a)=f.Zip(12);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PrepareAsync(a,new Version(0,5,12),path,CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PrepareAsync(a,new Version(0,5,13),path,CancellationToken.None));
        var (oldPath,old)=f.Zip(10);
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.PrepareAsync(old,new Version(0,5,9),oldPath,CancellationToken.None));
        Assert.Empty(f.Store.List());
    }
    [Fact] public async Task LocalUpdateLockRejectsOverlappingCooperatingUpdate()
    {
        using var f=new Fixture();using var gate=f.Store.Lock();
        await Task.Run(()=>Assert.ThrowsAny<IOException>(()=>f.Store.Lock()));
    }
    [Fact] public async Task RetentionLimitNeverAutomaticallyDeletesExistingFolders()
    {
        using var f=new Fixture();using var gate=f.Store.Lock();
        for(int i=0;i<12;i++)Directory.CreateDirectory(Path.Combine(f.Store.Root,Guid.NewGuid().ToString("N")));
        var (path,a)=f.Zip();
        await Assert.ThrowsAsync<IOException>(()=>f.Store.PrepareAsync(a,new Version(0,5,11),path,CancellationToken.None));
        Assert.Equal(12,Directory.GetDirectories(f.Store.Root).Length);
    }
    [Fact] public async Task InternetMarkerIsPreservedOnWindows()
    {
        using var f=new Fixture();var c=await f.Prepare();
        using(var locked=await f.Store.VerifyForLaunchAsync(c,CancellationToken.None))
        {
            if(OperatingSystem.IsWindows())
                Assert.Contains("ZoneId=3",File.ReadAllText(locked.Name+":Zone.Identifier"));
        }
        if(OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(f.Store.Folder(c),ManagerAppStore.ExeName)+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=0\r\n");
            await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.VerifyForLaunchAsync(c,CancellationToken.None));
        }
    }
}
