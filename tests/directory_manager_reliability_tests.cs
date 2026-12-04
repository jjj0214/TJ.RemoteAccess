// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;
using TJ.RemoteAccess.DirectoryManager;
using Xunit;

public sealed class DirectoryManagerReliabilityTests
{
    private static (string File, string[] Args) Fixture(string windows, string linux) =>
        OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", windows])
            : ("/bin/sh", ["-c", linux]);

    [Fact]
    public async Task EarlyChildExitDoesNotHideStderrOrExitCodeBehindBrokenPipe()
    {
        var f = Fixture("[Console]::Error.WriteLine('Connection reset by peer'); exit 255",
            "printf 'Connection reset by peer\\n' >&2; exit 255");
        var e = await Assert.ThrowsAsync<ManagerProcessException>(() =>
            ManagerProcess.RunAsync(f.File, f.Args, TimeSpan.FromSeconds(15), new string('x', 1024*1024)));
        Assert.Equal(255,e.ExitCode);
        Assert.Contains("Connection reset by peer",e.Message);
        Assert.Contains("ExitCode=255",e.Message);
    }

    [Fact]
    public async Task ChildReceivesCompleteInputAndStreamsAreDrained()
    {
        var f = Fixture("$v=[Console]::In.ReadToEnd(); [Console]::Error.WriteLine('notice'); [Console]::Write($v.Length)",
            "wc -c; printf 'notice\\n' >&2");
        string data = new('x', 128*1024);
        Assert.Equal(data.Length.ToString(), await ManagerProcess.RunAsync(f.File, f.Args,
            TimeSpan.FromSeconds(15), data));
    }

    [Fact]
    public async Task TimedOutChildReturnsBoundedDiagnostic()
    {
        var f = Fixture("Start-Sleep -Seconds 30", "sleep 30");
        var e = await Assert.ThrowsAsync<ManagerProcessException>(() =>
            ManagerProcess.RunAsync(f.File, f.Args, TimeSpan.FromSeconds(2)));
        Assert.Contains("timeout",e.Stage);
        Assert.Null(e.ExitCode);
    }

    [Fact]
    public async Task FailedCommandRedactsOneTimeCode()
    {
        const string secret = "11223344556677889900AABBCCDDEEFF";
        var f = Fixture("[Console]::Error.WriteLine('" + secret + "'); exit 2",
            "printf '" + secret + "\\n' >&2; exit 2");
        var e = await Assert.ThrowsAsync<ManagerProcessException>(() =>
            ManagerProcess.RunAsync(f.File,f.Args,TimeSpan.FromSeconds(15)));
        Assert.Equal(2,e.ExitCode);
        Assert.DoesNotContain(secret,e.Message);
        Assert.Contains("[redacted-code]",e.Message);
    }

    [Theory]
    [InlineData(255,"Connection reset by peer",false,true)]
    [InlineData(255,"Connection refused",false,true)]
    [InlineData(255,"",true,true)]
    [InlineData(255,"Host key verification failed.",true,false)]
    [InlineData(255,"Permission denied (publickey).",true,false)]
    [InlineData(2,"Another Directory update is active",false,false)]
    [InlineData(1,"broken pipe",true,false)]
    public void OnlyRecognizedTemporarySshFailureIsRetryable(int exit,string error,bool pipe,bool expected) =>
        Assert.Equal(expected,ManagerProcessException.IsTransientSsh(exit,error,pipe));

    [Fact]
    public async Task ReadOnlyQueryRetriesAtMostThreeTimes()
    {
        int count=0;
        var progress = new List<string>();
        Task<string> Query()
        {
            count++;
            return count<3 ? Task.FromException<string>(new ManagerProcessException(255,"SSH","reset",true)) :
                Task.FromResult("ready");
        }
        Assert.Equal("ready",await ManagerProcess.ReadOnlyRetryAsync(Query,progress.Add,_=>Task.CompletedTask));
        Assert.Equal(3,count);
        Assert.Equal(5,progress.Count);
    }

    [Fact]
    public async Task PermanentFailureNeverRetries()
    {
        int count=0;
        await Assert.ThrowsAsync<ManagerProcessException>(() => ManagerProcess.ReadOnlyRetryAsync(() => {
            count++; return Task.FromException<string>(new ManagerProcessException(255,"SSH","host key",false));
        },delay:_=>Task.CompletedTask));
        Assert.Equal(1,count);
    }

    [Fact]
    public async Task ExhaustedTransientFailureNeverRunsFourthAttempt()
    {
        int count=0;
        await Assert.ThrowsAsync<ManagerProcessException>(() => ManagerProcess.ReadOnlyRetryAsync(() => {
            count++; return Task.FromException<string>(new ManagerProcessException(255,"SSH","reset",true));
        },delay:_=>Task.CompletedTask));
        Assert.Equal(3,count);
    }

    [Fact]
    public void InspectCommandContainsOnlyReadOnlyPrefixAndUsesNoStdin()
    {
        string command = ManagerCore.InspectCommand(ManagerCore.UpdateScript());
        Assert.StartsWith("sudo -n bash -c '",command);
        Assert.EndsWith(" tjra-inspect inspect",command);
        Assert.Contains("HEALTH=READY",command);
        Assert.Contains("PENDING=",command);
        Assert.DoesNotContain("systemctl restart",command);
        Assert.DoesNotContain("mktemp -d",command);
        Assert.DoesNotContain("SWITCH_PASS=",command);
        Assert.Throws<InvalidDataException>(() => ManagerCore.InspectCommand("bad"));
    }

    [Fact]
    public void PreferencesStoreOnlyOptedInPathAndNoVerifiedPackageState()
    {
        string dir=Directory.CreateTempSubdirectory("tjra-manager-pref-test-").FullName;
        try
        {
            var state=new ManagerLocalState(dir);
            string key=Path.Combine(dir,"operator.key");
            string secret="private key fixture never serialized";
            File.WriteAllText(key,secret);
            state.Save(new("main","123",false,key,dir));
            Assert.Equal("",state.Load().KeyPath);
            Assert.Equal("123",state.Load().RunId);
            state.Save(new("main","123",true,key,dir));
            Assert.Equal(key,state.Load().KeyPath);
            string json=File.ReadAllText(Path.Combine(dir,"preferences.json"));
            Assert.DoesNotContain(secret,json);
            Assert.DoesNotContain("ZIP_VERIFIED",json);
            state.Save(new("untrusted","bad",true,"relative",dir));
            Assert.Equal(ManagerPreferences.Default.Channel,state.Load().Channel);
            Assert.Equal("",state.Load().KeyPath);
            File.WriteAllText(Path.Combine(dir,"preferences.json"),"{bad");
            Assert.Equal(ManagerPreferences.Default,state.Load());
        }
        finally { Directory.Delete(dir,true); }
    }

    [Fact]
    public void HistoryContainsNoRawErrorsOrUnvalidatedRevision()
    {
        string dir=Directory.CreateTempSubdirectory("tjra-manager-log-test-").FullName;
        try
        {
            var state=new ManagerLocalState(dir);
            state.Record("Update","SWITCH_PASS",new string('a',40));
            state.Record("Bad\nkey=secret","raw secret: value","secret");
            var lines=File.ReadAllLines(Path.Combine(dir,"manager-history.jsonl"));
            Assert.Equal(2,lines.Length);
            using var first=JsonDocument.Parse(lines[0]);
            Assert.Equal("SWITCH_PASS",first.RootElement.GetProperty("outcome").GetString());
            Assert.DoesNotContain("secret",lines[1]);
        }
        finally { Directory.Delete(dir,true); }
    }
}
