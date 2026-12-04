// SPDX-License-Identifier: GPL-2.0-or-later
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using TJ.RemoteAccess.DirectoryManager;
using Xunit;

public sealed class DirectoryManagerTests
{
    const string Rev = "0123456789abcdef0123456789abcdef01234567";
    const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    const string Branch = "feature/chatgpt-id-relay-connection";
    const string Repo = "jjj0214/TJ.RemoteAccess";
    private static JsonElement Run(string branch = Branch, string conclusion = "success",
        string path = ".github/workflows/id-directory.yml", string headRepo = Repo, string revision = Rev) =>
        JsonSerializer.SerializeToElement(new { id = 100L, head_sha = revision, path, head_branch = branch,
            status = "completed", conclusion, repository = new { full_name = Repo, id = 55L },
            head_repository = new { full_name = headRepo, id = 55L } });
    private static JsonElement Artifacts(bool expired = false, string digest = "sha256:" + Sha,
        long artifactRun = 100, string revision = Rev, string branch = Branch, bool duplicate = false, long bytes = 200)
    {
        var a = new { id = 200L, name = "tjra-id-directory-linux", size_in_bytes = bytes, expired, digest,
            workflow_run = new { id = artifactRun, head_sha = revision, head_branch = branch, repository_id = 55L, head_repository_id = 55L } };
        return JsonSerializer.SerializeToElement(new { artifacts = duplicate ? new[] { a, a } : new[] { a } });
    }

    [Fact] public void SuccessfulTrustedRunHasExactRevisionAndDigest()
    {
        var a = ManagerCore.ParseArtifact(100, Branch, Run(), Artifacts());
        Assert.Equal(Rev, a.Revision); Assert.Equal(Sha, a.Digest); Assert.Equal(200L, a.Id);
    }
    [Theory]
    [InlineData("failure",".github/workflows/id-directory.yml","jjj0214/TJ.RemoteAccess")]
    [InlineData("success",".github/workflows/core-ci.yml","jjj0214/TJ.RemoteAccess")]
    [InlineData("success",".github/workflows/id-directory.yml","untrusted/fork")]
    public void WrongRunFailsClosed(string result,string path,string repo) =>
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,Branch,Run(conclusion:result,path:path,headRepo:repo),Artifacts()));
    [Fact] public void BranchOrRunMismatchRejected()
    {
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(101,Branch,Run(),Artifacts()));
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,"main",Run(),Artifacts()));
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,Branch,Run(),Artifacts(artifactRun:99)));
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,Branch,Run(),Artifacts(revision:new string('a',40))));
    }
    [Fact] public void ExpiredDuplicateOrMissingDigestRejected()
    {
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,Branch,Run(),Artifacts(expired:true)));
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,Branch,Run(),Artifacts(duplicate:true)));
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,Branch,Run(),Artifacts(digest:"sha256:bad")));
        Assert.Throws<InvalidDataException>(() => ManagerCore.ParseArtifact(100,Branch,Run(),Artifacts(bytes:long.MaxValue)));
    }
    private static string Zip(string? extra = null, bool symlink = false)
    {
        string p = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".zip");
        using var zip = ZipFile.Open(p,ZipArchiveMode.Create);
        foreach (string rid in new[] { "linux-x64", "linux-arm64" })
            foreach (string name in new[] {"TJ.RemoteAccess.Directory","TJ.RemoteAccess.Directory.runtimeconfig.json","TJ.RemoteAccess.Directory.deps.json"})
                using (var w = new StreamWriter(zip.CreateEntry(rid+"/"+name).Open()))
                    w.Write(name.EndsWith(".runtimeconfig.json") ? """{"runtimeOptions":{"tfm":"net10.0"}}""" :
                        name.EndsWith(".deps.json") ? """{"libraries":{"TJ.RemoteAccess.Directory/0.5.7-preview":{}}}""" : "fixture");
        if (extra is not null)
        {
            var e = zip.CreateEntry(extra);
            if (symlink) e.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var w = new StreamWriter(e.Open()); w.Write("bad");
        }
        return p;
    }
    private static DirectoryArtifact ForZip(string p)
    {
        using var f = File.OpenRead(p);
        return new(100,200,Rev,Branch,Convert.ToHexString(SHA256.HashData(f)),f.Length);
    }
    [Fact] public async Task ExactArchiveAcceptedWrongDigestRejected()
    {
        string p=Zip();
        try { var a=ForZip(p); Assert.Equal("0.5.7-preview",await ManagerCore.VerifyZipAsync(p,a));
            await Assert.ThrowsAsync<InvalidDataException>(()=>ManagerCore.VerifyZipAsync(p,a with { Digest=Sha }));
            await Assert.ThrowsAsync<InvalidDataException>(()=>ManagerCore.VerifyZipAsync(p,a with { Bytes=a.Bytes+1 }));
        } finally { File.Delete(p); }
    }
    [Theory]
    [InlineData("linux-x64/../evil",false)]
    [InlineData("evil.exe",false)]
    [InlineData("linux-x64/TJ.RemoteAccess.Directory",false)]
    [InlineData("linux-x64/link",true)]
    [InlineData("linux-x64/dir\\evil",false)]
    public async Task UnsafeArchiveRejectedEvenWithMatchingDigest(string entry,bool symlink)
    {
        string p=Zip(entry,symlink);
        try { await Assert.ThrowsAsync<InvalidDataException>(()=>ManagerCore.VerifyZipAsync(p,ForZip(p))); }
        finally { File.Delete(p); }
    }
    [Fact] public void ExistingStrictHostTrustAndArgumentIsolation()
    {
        string p=Path.GetTempFileName();
        try { var args=ManagerCore.SshOptions(p);
            Assert.Contains("StrictHostKeyChecking=yes",args);
            Assert.Contains("BatchMode=yes",args);
            Assert.Contains("ForwardAgent=no",args);
            Assert.Equal(Path.GetFullPath(p),args[1]);
            Assert.False(ManagerCore.Hex("abc;rm",6));
            Assert.False(ManagerCore.BranchAllowed("pull/123/head"));
        } finally { File.Delete(p); }
    }
}
