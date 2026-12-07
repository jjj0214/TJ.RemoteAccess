// SPDX-License-Identifier: GPL-2.0-or-later
// Windows PowerShell AST syntax acceptance ONLY. Never runs the installers.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Xunit;

public sealed class TJRemoteAccessPowerShellParseTests
{
    [Theory]
    [InlineData("Install-TJRemoteAccess-Preview.ps1")]
    [InlineData("Build-TJRemoteAccess-Preview-OfflinePackage.ps1")]
    [InlineData("Get-TJRemoteAccessFileSha256.ps1")]
    [InlineData("New-TJRemoteAccess-PreviewZip.ps1")]
    [InlineData("Build-TJRemoteAccess-Preview-GuiPackage.ps1")]
    [InlineData("Build-TJRemoteAccess-CompactInstaller.ps1")]
    [InlineData("Install-TJRemoteAccess-Preview-Offline.ps1")]
    [InlineData("Test-TJRemoteAccess-Preview.ps1")]
    [InlineData("Uninstall-TJRemoteAccess-Preview.ps1")]
    [InlineData("Uninstall-TJRemoteAccess-Lab.ps1")]
    [InlineData("Set-TJRemoteAccess-Preview-Startup.ps1")]
    [InlineData("Measure-TJRemoteAccess-Preview.ps1")]
    [InlineData("Build-TJRemoteAccess-M3-LabPackage.ps1")]
    [InlineData("Install-TJRemoteAccess-M3-Lab.ps1")]
    [InlineData("Uninstall-TJRemoteAccess-M3-Lab.ps1")]
    [InlineData("Test-TJRemoteAccess-M3-Lab.ps1")]
    [InlineData("Build-TJRemoteAccess-ServicePreviewPackage.ps1")]
    [InlineData("Install-TJRemoteAccess-ServicePreview.ps1")]
    [InlineData("Uninstall-TJRemoteAccess-ServicePreview.ps1")]
    [InlineData("Test-TJRemoteAccess-ServicePreview.ps1")]
    [InlineData("Build-TJRemoteAccess-P2pCarrier.ps1")]
    [InlineData("Measure-TJRemoteAccess-DesktopTransition.ps1")]
    [InlineData("Manage-TJRemoteAccess-Directory.ps1")]
    [InlineData("Test-TJRemoteAccess-ManagerAppHandoff.ps1")]
    public async Task ScriptsHaveNoPowerShellParserErrors(string fileName)
    {
        if (!OperatingSystem.IsWindows()) return;
        string path = Path.Combine(SourceDirectory(), "tools", fileName);
        Assert.True(File.Exists(path), "Expected versioned source script missing.");

        // The fixed PowerShell AST Parser analyzes source. It does NOT run any
        // script content and never installs, launches or changes services.
        string literal = path.Replace("'", "''");
        string script = "$t=$null;$e=$null;" +
            "[System.Management.Automation.Language.Parser]::ParseFile('" +
            literal + "',[ref]$t,[ref]$e)|Out-Null;" +
            "if(@($e).Count -gt 0){$e|Out-String|Write-Error;exit 2};exit 0";
        var start = new ProcessStartInfo("powershell.exe") {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));

        using var process = Process.Start(start) ??
            throw new InvalidOperationException("Windows PowerShell 5.1 unavailable.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        Task<string> stderr = process.StandardError.ReadToEndAsync(deadline.Token);
        await process.WaitForExitAsync(deadline.Token);
        Assert.True(process.ExitCode == 0,
            fileName + " PowerShell parser exit " + process.ExitCode + ": " + await stderr);
    }

    // Runs only the existing read-only process sampler, not a remote
    // client, installer, service, or privileged desktop operation.
    [Theory]
    [InlineData("TJRemoteAccess","TJ.RemoteAccess.Viewer")]
    [InlineData("TightVNC","tvnviewer")]
    public async Task ResourceSamplerReportsMissingOrIncompleteEvidenceHonestly(string product,string expectedProcess)
    {
        if (!OperatingSystem.IsWindows()) return;
        string path=Path.Combine(SourceDirectory(),"tools","Measure-TJRemoteAccess-Preview.ps1");
        var start=new ProcessStartInfo("powershell.exe") {
            UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true
        };
        foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-File",path,
            "-Product",product,"-Target","Viewer","-DurationSeconds","5",
            "-IntervalSeconds","1","-RequireSteadyState"})
            start.ArgumentList.Add(arg);
        using var process=Process.Start(start) ?? throw new InvalidOperationException("PowerShell unavailable.");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<string> output=process.StandardOutput.ReadToEndAsync(deadline.Token);
        Task<string> error=process.StandardError.ReadToEndAsync(deadline.Token);
        await process.WaitForExitAsync(deadline.Token);
        Assert.True(process.ExitCode is 0 or 2,await error);
        using var document=JsonDocument.Parse(await output);
        var root=document.RootElement;
        Assert.Equal(product,root.GetProperty("Product").GetString());
        var coverage=Assert.Single(root.GetProperty("ExpectedProcessCoverage").EnumerateArray());
        Assert.Equal(expectedProcess,coverage.GetProperty("Process").GetString());
        int observed=coverage.GetProperty("SamplesObserved").GetInt32();
        int expected=coverage.GetProperty("SamplesExpected").GetInt32();
        Assert.True(expected>=3);
        Assert.InRange(observed,0,expected);
        string? status=root.GetProperty("MeasurementStatus").GetString();
        Assert.Contains(status,new[]{"NOT_OBSERVED","INCOMPLETE","STEADY_STATE_SAMPLES"});
        Assert.Equal(status=="STEADY_STATE_SAMPLES"?0:2,process.ExitCode);
        if(observed==0)Assert.Equal("NOT_OBSERVED",status);
        if(status=="STEADY_STATE_SAMPLES")
        {
            Assert.Equal(expected,observed);
            foreach(var summary in root.GetProperty("ProcessSummaries").EnumerateArray())
            {
                Assert.Equal(expected-1,summary.GetProperty("CpuIntervalCount").GetInt32());
                Assert.InRange(summary.GetProperty("P95MachineCPUPercent").GetDouble(),0,100);
            }
        }
    }

    private static string SourceDirectory([CallerFilePath] string fileName = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fileName)!, ".."));
}
