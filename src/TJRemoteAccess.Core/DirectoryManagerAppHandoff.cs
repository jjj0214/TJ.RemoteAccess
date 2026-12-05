// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Windows.Forms;
using TJ.RemoteAccess.Updates;

namespace TJ.RemoteAccess.DirectoryManager;

// The child can open only a fresh, caller-created local-session handoff.
// No script, elevation, arbitrary command or remote operations.
internal sealed class ManagerAppHandoff : IDisposable
{
    private const string Prefix=@"Local\TJRA.ManagerAppHandoff.";
    private readonly EventWaitHandle ready,commit,abort;
    private readonly Process child;
    private bool committed,disposed;
    private ManagerAppHandoff(Process child,EventWaitHandle ready,EventWaitHandle commit,EventWaitHandle abort)
    { this.child=child;this.ready=ready;this.commit=commit;this.abort=abort; }
    internal bool IsReady
    {
        get { try { return !disposed && !child.HasExited && ready.WaitOne(0); }
            catch(InvalidOperationException) { return false; } }
    }
    private static EventWaitHandle Create(string nonce,string suffix)
    {
        var e=new EventWaitHandle(false,EventResetMode.ManualReset,Prefix+nonce+suffix,out bool fresh);
        if (!fresh) { e.Dispose(); throw new IOException("Unexpected preexisting Manager handoff event."); }
        return e;
    }
    internal static async Task<ManagerAppHandoff> StartAsync(ManagerAppStore store,
        ManagerAppCopy copy,CancellationToken stop)
    {
        // No other cooperating update/rollback runs while preparing this
        // child. Hold the revalidated EXE read lock through startup.
        using var pinned=await store.VerifyForLaunchAsync(copy,stop);
        string nonce=Guid.NewGuid().ToString("N");
        EventWaitHandle? ready=null,commit=null,abort=null;
        Process? child=null;
        try
        {
            ready=Create(nonce,".Ready");commit=Create(nonce,".Commit");abort=Create(nonce,".Abort");
            string exe=pinned.Name;
            if (string.Equals(Path.GetFullPath(Environment.ProcessPath??""),exe,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected Manager copy is already running.");
            stop.ThrowIfCancellationRequested();
            // ShellExecute + Internet zone marker keep the OS security review
            // intact. Only the exact verified EXE is ever launched.
            child=await Task.Run(()=>Process.Start(new ProcessStartInfo(exe) {
                UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(exe)!,
                Arguments="--update-handoff "+nonce+" "+copy.Artifact.Version.ToString(3)
            })??throw new IOException("Windows did not return a Manager process."));
            long until=Environment.TickCount64+90000;
            while (Environment.TickCount64<until)
            {
                stop.ThrowIfCancellationRequested();
                if (child.HasExited) throw new IOException("New Manager exited before readiness (code "+child.ExitCode+"). Old Manager remains open.");
                if (ready.WaitOne(0))
                {
                    stop.ThrowIfCancellationRequested();
                    var handoff=new ManagerAppHandoff(child,ready,commit,abort);
                    child=null;ready=commit=abort=null;
                    return handoff;
                }
                await Task.Delay(150,stop);
            }
            throw new TimeoutException("New Manager did not become ready. Existing Manager was not replaced.");
        }
        finally
        {
            // No killing arbitrary processes. A cooperating child will
            // close on abort or missing commit; an old copy is untouched.
            abort?.Set();
            child?.Dispose();ready?.Dispose();commit?.Dispose();abort?.Dispose();
        }
    }
    internal void Commit()
    {
        if (!IsReady) throw new IOException("New Manager is no longer ready.");
        commit.Set();
        committed=true;
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(!committed)abort.Set();
        child.Dispose();ready.Dispose();commit.Dispose();abort.Dispose();
    }
    internal static bool ValidRequest(string nonce,string version) =>
        Guid.TryParseExact(nonce,"N",out var id)&&id.ToString("N")==nonce &&
        Version.TryParse(version,out var v)&&v>=ManagerAppStore.MinHandoff &&
        v==DesktopUpdateCatalog.InstalledVersion() && v.ToString(3)==version;

    internal static int RunChild(string nonce,string version)
    {
        if (!ValidRequest(nonce,version)) return 2;
        try
        {
            using var ready=EventWaitHandle.OpenExisting(Prefix+nonce+".Ready");
            using var commit=EventWaitHandle.OpenExisting(Prefix+nonce+".Commit");
            using var abort=EventWaitHandle.OpenExisting(Prefix+nonce+".Abort");
            if (abort.WaitOne(0)||commit.WaitOne(0)||ready.WaitOne(0))return 3;
            string script=ManagerCore.UpdateScript();
            if(!script.StartsWith("#!/usr/bin/env bash",StringComparison.Ordinal) ||
                !script.Contains("tjra-directory-upgrade.lock",StringComparison.Ordinal))return 3;
            // Form construction and actual Shown event prove local startup.
            // Until commit the child is disabled and cannot perform SSH or
            // write preferences on close. A missing parent commit is abort.
            using var form=new ManagerForm(handoffPending:true);
            using var poll=new System.Windows.Forms.Timer{Interval=150};
            bool activated=false;
            long until=Environment.TickCount64+90000;
            form.Shown+=(_,_)=>{ready.Set();poll.Start();};
            poll.Tick+=(_,_)=>{
                if(abort.WaitOne(0)||Environment.TickCount64>=until)
                {poll.Stop();form.Close();return;}
                if(commit.WaitOne(0))
                {poll.Stop();activated=true;form.CompleteAppHandoff();}
            };
            Application.Run(form);
            return activated?0:3;
        }
        catch(Exception e) when(e is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or
            IOException or InvalidOperationException or ArgumentException)
        { return 3; }
    }
}
