// SPDX-License-Identifier: GPL-2.0-or-later
using System.Security.Cryptography;

namespace TJ.RemoteAccess.Lab;

internal enum LabPresenceKind { NotChecked, Registered, NotRegistered, Unknown, IdentityInvalid, DirectOnly }
internal sealed record LabPresence(LabPresenceKind Kind, DateTimeOffset CheckedUtc, DateTimeOffset ValidUntil)
{
    internal LabPresenceKind At(DateTimeOffset now) =>
        Kind is LabPresenceKind.NotChecked or LabPresenceKind.DirectOnly || now < ValidUntil ? Kind : LabPresenceKind.Unknown;
    internal string Text(DateTimeOffset now) => At(now) switch {
        LabPresenceKind.Registered => "Directory registered",
        LabPresenceKind.NotRegistered => "Not registered",
        LabPresenceKind.IdentityInvalid => "Identity invalid",
        LabPresenceKind.DirectOnly => "Direct IP / not monitored",
        LabPresenceKind.Unknown => "Status unknown",
        _ => "Not checked"
    };
}
internal static class LabRecentPresence
{
    // Registration, not an assertion of TCP reachability or approval.
    // No connection to the stored server address and no P2P offer.
    internal static async Task<LabPresence> CheckAsync(LabRecentServer entry, CancellationToken stop,
        Func<string, LabIdDirectoryClient>? clientFactory = null)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        if (!entry.IsId) return new(LabPresenceKind.DirectOnly, checkedAt, DateTimeOffset.MaxValue);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            using var client = clientFactory?.Invoke(entry.Directory) ?? new LabIdDirectoryClient(entry.Directory);
            var endpoint = await client.ResolveRegisteredAsync(entry.ServerId, entry.Pin, limit.Token).ConfigureAwait(false);
            checkedAt = DateTimeOffset.UtcNow;
            return endpoint is null ? new(LabPresenceKind.NotRegistered, checkedAt, checkedAt.AddSeconds(60)) :
                new(LabPresenceKind.Registered, checkedAt,
                    DateTimeOffset.FromUnixTimeSeconds(endpoint.ExpiresUnix));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (CryptographicException)
        { return new(LabPresenceKind.IdentityInvalid, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(60)); }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or
            OperationCanceledException or ArgumentException or FormatException or System.Text.Json.JsonException)
        { return new(LabPresenceKind.Unknown, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(60)); }
    }
}
