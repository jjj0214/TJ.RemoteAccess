// SPDX-License-Identifier: GPL-2.0-or-later
// Pre-admission authentication over the already identity-bound inner TLS channel.
// Never carries a screen/input/file packet before one explicit authorization succeeds.
namespace TJ.RemoteAccess.Lab;

internal sealed record LabInteractiveGrant(LabRole Role, string? PasswordVerifier = null);
internal sealed record LabInteractiveAdmission(LabInteractiveGrant Grant, LabPacket Hello);

// One atomic decision, shared by the local UI and password verifier.
// Once accepted or rejected no later click or password can change the result.
internal sealed class LabInteractiveDecision
{
    private readonly TaskCompletionSource<LabInteractiveGrant?> _choice =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<LabInteractiveGrant?> Completion => _choice.Task;
    internal bool TryLocal(LabRole? role) =>
        _choice.TrySetResult(role is { } value ? new LabInteractiveGrant(value) : null);
    internal bool TryPassword(LabInteractiveGrant grant) => _choice.TrySetResult(grant);
}

internal static class LabInteractiveAuth
{
    internal const byte Reject = 0, Accept = 1, Retry = 2, PasswordUnavailable = 3, AcceptPassword = 4, AcceptLocal = 5;
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

    internal static async Task<LabInteractiveAdmission> AuthenticateServerAsync(
        Stream tls, bool passwordAvailable,
        Action<LabInteractiveDecision, CancellationToken> prompt,
        Func<string, LabInteractiveGrant?> verifyPassword,
        CancellationToken stop, TimeSpan? timeout = null, bool passwordRequired = false, bool reportMethod = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(timeout ?? Deadline);
        var ct = deadline.Token;
        using var promptStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var writer = new SemaphoreSlim(1, 1);
        var decision = new LabInteractiveDecision();
        Task<LabPacket>? pending = null;
        try
        {
            var start = await LabWire.ReadAsync(tls, ct, LabWire.MaxControlPacketBytes)
                .WaitAsync(ct).ConfigureAwait(false);
            if (start.Type != LabMessage.InteractiveStart || start.Payload.Length != 0)
                throw new InvalidDataException("Interactive authentication start required.");

            // Password-only is an explicit Server policy, not a fallback
            // to approval when throttled. Keep the original wire challenge
            // so previous Viewers can still authenticate.
            if (!passwordRequired) prompt(decision, promptStop.Token);
            await LabWire.WriteAsync(tls, writer, LabMessage.InteractiveChallenge,
                reportMethod ? new byte[] { passwordAvailable ? (byte)1 : (byte)0, passwordRequired ? (byte)0 : (byte)1 } :
                    new byte[] { passwordAvailable ? (byte)1 : (byte)0 }, ct).ConfigureAwait(false);
            if (passwordRequired && !passwordAvailable)
            {
                await Result(Reject).ConfigureAwait(false);
                throw new System.Security.Authentication.AuthenticationException("ID password access temporarily unavailable.");
            }

            int attempts = 0;
            while (!decision.Completion.IsCompleted)
            {
                pending ??= LabWire.ReadAsync(tls, ct, LabWire.MaxPasswordPacketBytes);
                await Task.WhenAny(decision.Completion, pending).WaitAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (decision.Completion.IsCompleted) break;
                var packet = await pending.ConfigureAwait(false);
                pending = null;
                if (packet.Type != LabMessage.PasswordLogin || !passwordAvailable || ++attempts > 5)
                    throw new InvalidDataException("Unexpected interactive authentication packet.");
                LabInteractiveGrant? verified;
                try { verified = verifyPassword(LabWire.ParsePasswordLogin(packet.Payload)); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(packet.Payload); }
                ct.ThrowIfCancellationRequested();
                if (verified is not null) decision.TryPassword(verified);
                else if (!decision.Completion.IsCompleted)
                {
                    if (attempts == 5)
                    {
                        passwordAvailable = false;
                        if (passwordRequired)
                        {
                            await Result(Reject).ConfigureAwait(false);
                            throw new System.Security.Authentication.AuthenticationException("ID password attempts exhausted.");
                        }
                    }
                    await Result(passwordAvailable ? Retry : PasswordUnavailable).ConfigureAwait(false);
                }
            }
            var grant = await decision.Completion.WaitAsync(ct).ConfigureAwait(false);
            promptStop.Cancel();
            if (grant is null)
            {
                await Result(Reject).ConfigureAwait(false);
                throw new System.Security.Authentication.AuthenticationException("Server rejected the request.");
            }

            await Result(reportMethod ? (grant.PasswordVerifier is null ? AcceptLocal : AcceptPassword) : Accept).ConfigureAwait(false);
            // The Viewer closes its prompt and serializes its final Hello after
            // any in-flight password write. Never start a second concurrent read.
            // Ignore at most one late password (the last UI submission).
            var next = await (pending ?? LabWire.ReadAsync(tls, ct, LabWire.MaxPasswordPacketBytes))
                .WaitAsync(ct).ConfigureAwait(false);
            pending = null;
            if (next.Type == LabMessage.PasswordLogin)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(next.Payload);
                next = await LabWire.ReadAsync(tls, ct, LabWire.MaxControlPacketBytes)
                    .WaitAsync(ct).ConfigureAwait(false);
            }
            if (next.Type != LabMessage.Hello)
                throw new InvalidDataException("Expected authenticated Viewer Hello.");
            ct.ThrowIfCancellationRequested();
            return new(grant, next);
        }
        finally
        {
            // Explicitly cancel prompt even if linked cancellation callbacks
            // race with disposal. Never leave a consent window after failure.
            decision.TryLocal(null);
            promptStop.Cancel();
            deadline.Cancel();
            if (pending is not null)
                _ = pending.ContinueWith(t => {
                    if (t.Status == TaskStatus.RanToCompletion && t.Result.Type == LabMessage.PasswordLogin)
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(t.Result.Payload);
                    else if (t.IsFaulted) _ = t.Exception;
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        Task Result(byte code) => LabWire.WriteAsync(tls, writer, LabMessage.InteractiveResult,
            new byte[] { code }, ct);
    }
}
