// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace TJ.RemoteAccess.DirectoryManager;

internal sealed class ManagerProcessException : IOException
{
    internal int? ExitCode { get; }
    internal string Stage { get; }
    internal bool Transient { get; }
    internal ManagerProcessException(int? exitCode, string stage, string detail, bool transient)
        : base(stage + " / ExitCode=" + (exitCode?.ToString() ?? "UNKNOWN") + ": " + SafeDiagnostic(detail))
    { ExitCode = exitCode; Stage = stage; Transient = transient; }

    // Never display or persist a one-time code, common token format or bearer token.
    internal static string SafeDiagnostic(string detail)
    {
        string s = Regex.Replace(detail, @"(?i)(?<![0-9a-f])[0-9a-f]{32}(?![0-9a-f])", "[redacted-code]");
        s = Regex.Replace(s, @"(?i)\b(?:gh[pousr]_[A-Za-z0-9_]+|github_pat_[A-Za-z0-9_]+|Bearer\s+\S+)", "[redacted-token]");
        s = Regex.Replace(s, @"(?i)(https?://[^\s?]+)\?[^\s]+", "$1?[redacted-query]");
        s = new string(s.Where(c => !char.IsControl(c) || c is '\r' or '\n' or '\t').ToArray());
        return s.Length > 8192 ? s[..8192] + "\n[diagnostic truncated]" : s;
    }
    internal static bool IsTransientSsh(int exitCode, string stderr, bool pipeClosed)
    {
        if (exitCode != 255) return false;
        string s = stderr.ToLowerInvariant();
        if (new[] {"permission denied","host key verification failed","remote host identification has changed",
            "no matching host key","bad permissions","identity file","could not resolve hostname",
            "connection blocked","administratively prohibited"}.Any(s.Contains)) return false;
        return pipeClosed || new[] {"connection timed out","connection reset","connection refused","connection closed",
            "broken pipe","operation timed out","network is unreachable","software caused connection abort",
            "kex_exchange_identification","ssh_exchange_identification"}.Any(s.Contains);
    }
}

internal static class ManagerProcess
{
    internal static async Task<string> RunAsync(string executable, IEnumerable<string> args,
        TimeSpan timeout, string? input = null, string? binaryOutput = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string name = Path.GetFileName(executable);
        var psi = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false) };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi) ?? throw new IOException("Unable to start " + name);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        // Drain both streams from the beginning. For text output, continue
        // draining after the retention limit to avoid blocking the child.
        async Task<(string Text, bool Overflow)> ReadBounded(StreamReader reader, int limit)
        {
            var result = new StringBuilder();
            char[] buf = new char[4096];
            bool overflow = false;
            int n;
            while ((n = await reader.ReadAsync(buf.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                int take = Math.Min(n, limit - result.Length);
                if (take > 0) result.Append(buf, 0, take);
                if (take != n) overflow = true;
            }
            return (result.ToString(), overflow);
        }
        async Task<(string Text, bool Overflow)> ReadBinary()
        {
            await using var f = new FileStream(binaryOutput!, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous);
            byte[] buf = new byte[65536];
            long size = 0;
            bool overflow = false;
            int n;
            while ((n = await process.StandardOutput.BaseStream.ReadAsync(buf.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if ((size += n) > 512L * 1024 * 1024) overflow = true;
                if (!overflow) await f.WriteAsync(buf.AsMemory(0, n), token).ConfigureAwait(false);
            }
            return ("", overflow);
        }
        async Task<Exception?> SendInput()
        {
            Exception? failure = null;
            try
            {
                if (input is not null)
                    await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(input), token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            { failure = e; }
            // Closing can also fail when SSH exited before receiving its input.
            // Preserve it, but do not discard stderr/exit code as 0.5.8 did.
            try { process.StandardInput.Close(); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            { failure ??= e; }
            return failure;
        }
        Task<(string Text, bool Overflow)> stdout = binaryOutput is null ?
            ReadBounded(process.StandardOutput, 262144) : ReadBinary();
        Task<(string Text, bool Overflow)> stderr = ReadBounded(process.StandardError, 32768);
        Task<Exception?> stdin = SendInput();
        Task exited = process.WaitForExitAsync(token);
        Task all = Task.WhenAll(stdout, stderr, stdin, exited);
        bool completed = false;
        try
        {
            await all.WaitAsync(token).ConfigureAwait(false);
            completed = true;
            var (output, outOverflow) = await stdout.ConfigureAwait(false);
            var (error, errOverflow) = await stderr.ConfigureAwait(false);
            Exception? pipe = await stdin.ConfigureAwait(false);
            int exit = process.ExitCode;
            string detail = (input is not null ? output + "\n" : "") + error;
            if (errOverflow) detail += "\n[stderr truncated]";
            if (pipe is not null) detail += "\nInput pipe: " + pipe.GetType().Name + " / " + pipe.Message;
            if (exit != 0)
                throw new ManagerProcessException(exit, name + " process exit", detail,
                    IsSsh(name) && ManagerProcessException.IsTransientSsh(exit, error, pipe is not null));
            if (pipe is not null)
                throw new ManagerProcessException(exit, name + " input pipe closed", detail, IsSsh(name));
            if (outOverflow)
                throw new ManagerProcessException(exit, name + " output limit", "Command response exceeded its bounded limit.", false);
            return output.Trim();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new ManagerProcessException(null, name + " timeout",
                "Deadline expired. A mutating remote operation may still be active; inspect before retry.", IsSsh(name));
        }
        catch (ManagerProcessException) { throw; }
        catch (Exception e)
        {
            throw new ManagerProcessException(null, name + " transport",
                e.GetType().Name + ": " + e.Message, false);
        }
        finally
        {
            if (!completed)
            {
                deadline.Cancel();
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                // Never block forever on a dead process or a descendant holding a pipe.
                try { await all.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch { _ = all.Exception; }
            }
        }
    }
    private static bool IsSsh(string name) => name.Equals("ssh.exe", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("ssh", StringComparison.OrdinalIgnoreCase);

    internal static async Task<T> ReadOnlyRetryAsync<T>(Func<Task<T>> operation, Action<string>? progress = null,
        Func<TimeSpan, Task>? delay = null)
    {
        delay ??= t => Task.Delay(t);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                progress?.Invoke("Read-only SSH attempt " + attempt + "/3");
                return await operation().ConfigureAwait(false);
            }
            catch (ManagerProcessException e) when (e.Transient && attempt < 3)
            {
                progress?.Invoke("Temporary SSH failure (" + e.Stage + ", exit " +
                    (e.ExitCode?.ToString() ?? "unknown") + "); retrying read-only query");
                await delay(TimeSpan.FromSeconds(attempt == 1 ? 1 : 3)).ConfigureAwait(false);
            }
        }
    }
}
