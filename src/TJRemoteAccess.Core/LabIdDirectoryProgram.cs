// SPDX-License-Identifier: GPL-2.0-or-later
// Self-hosted rendezvous directory: bounded HTTPS metadata only. No relay endpoint.
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using TJ.RemoteAccess.Lab;

#if !TJRA_TEST
if (args.Length > 0 && args[0] == "--enrollment-admin")
{
    Environment.ExitCode = LabEnrollmentStore.Admin(args[1..], Console.Out, Console.Error);
    return;
}
await LabIdDirectoryHost.Create(args).RunAsync();
#endif

internal static class LabIdDirectoryHost
{
    internal static WebApplication Create(string[] args,
        Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(o => {
            o.Limits.MaxRequestBodySize = LabP2pWire.MaxBody;
            o.Limits.MaxConcurrentConnections = 256;
            o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
        });
        configure?.Invoke(builder);
        // Default to explicit enrollment. An operator may opt into open
        // registration on a restricted test network, never implicitly.
        string[] pins = (builder.Configuration["Directory:AllowedServerPins"] ?? "")
            .Split(new[] { ',', ';', ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (pins.Any(p => p.Length != 64 || !p.All(Uri.IsHexDigit)))
            throw new InvalidOperationException("Directory:AllowedServerPins requires full SHA-256 certificate pins.");
        var allowed = new HashSet<string>(pins, StringComparer.OrdinalIgnoreCase);
        bool open = string.Equals(builder.Configuration["Directory:AllowOpenRegistration"],
            "true", StringComparison.OrdinalIgnoreCase);
        string? statePath = builder.Configuration["Directory:EnrollmentStatePath"];
        LabEnrollmentStore? enrollment = null;
        if (!string.IsNullOrWhiteSpace(statePath))
        {
            enrollment = new LabEnrollmentStore(statePath);
            enrollment.Validate(); // no implicit recreation of lost/corrupt state
        }
        if (open && enrollment is not null)
            throw new InvalidOperationException("Open registration and managed enrollment cannot be combined.");
        if (allowed.Count == 0 && !open && enrollment is null)
            throw new InvalidOperationException("Configure an initialized enrollment state or enroll Server SHA-256 pins.");
        builder.Services.AddSingleton(new LabIdLeaseStore(
            allowPin: pin => open || allowed.Contains(pin) || enrollment?.IsEnrolled(pin) == true));
        builder.Services.AddSingleton(sp => new LabP2pMailbox(sp.GetRequiredService<LabIdLeaseStore>()));
        builder.Services.AddRateLimiter(o => {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddFixedWindowLimiter("enrollment", options => {
                options.PermitLimit = 12;
                options.Window = TimeSpan.FromMinutes(1);
                options.QueueLimit = 0;
            });
            // A bounded global limiter avoids allocating an unbounded
            // dictionary keyed by remote (potentially spoofed) identities.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                RateLimitPartition.GetFixedWindowLimiter("directory",
                    _ => new FixedWindowRateLimiterOptions {
                        PermitLimit = 1200, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
                    }));
        });
        var app = builder.Build();
        app.Use(async (ctx, next) => {
            ctx.Response.Headers.CacheControl = "no-store";
            if (!ctx.Request.IsHttps)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            await next();
        });
        app.UseRateLimiter();
        app.MapGet("/health", () =>
        {
            try { enrollment?.Validate(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                System.Text.Json.JsonException or InvalidDataException)
            { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
            return Results.Ok(new { status = "ready", relay = false, enrollment = enrollment is not null });
        });
        if (enrollment is not null)
        {
            app.MapPost("/v1/enrollment", (LabEnrollmentRequest proof) =>
            {
                try
                {
                    return enrollment.Redeem(proof, DateTimeOffset.UtcNow)
                        ? Results.NoContent() : Results.StatusCode(StatusCodes.Status403Forbidden);
                }
                catch (Exception ex) when (ex is InvalidDataException or CryptographicException or FormatException or ArgumentException)
                { return Results.BadRequest(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    System.Text.Json.JsonException or InvalidOperationException)
                { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
            }).RequireRateLimiting("enrollment");
        }
        app.MapGet("/v1/address", (HttpContext ctx) =>
            ctx.Connection.RemoteIpAddress is { } ip ?
                Results.Text(ip.ToString()) : Results.BadRequest());
        app.MapPost("/v1/leases", (LabIdLease lease, LabIdLeaseStore store) => {
            try
            {
                store.Register(lease, DateTimeOffset.UtcNow);
                return Results.NoContent();
            }
            catch (Exception ex) when (ex is InvalidDataException or CryptographicException or
                FormatException or ArgumentException)
            { return Results.BadRequest(new { error = "Invalid or stale lease" }); }
            catch (UnauthorizedAccessException)
            { return Results.StatusCode(StatusCodes.Status403Forbidden); }
            catch (InvalidOperationException)
            { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
        });
        app.MapGet("/v1/leases/{id}", (string id, LabIdLeaseStore store) => {
            try
            {
                var lease = store.Resolve(id, DateTimeOffset.UtcNow);
                return lease is null ? Results.NotFound() : Results.Json(lease);
            }
            catch (InvalidDataException)
            { return Results.BadRequest(); }
        });
        app.MapPost("/v1/p2p/{action}", (string action, LabP2pSignal signal, LabP2pMailbox mailbox) =>
        {
            try
            {
                if (action != signal.Kind) return Results.BadRequest();
                var now = DateTimeOffset.UtcNow;
                switch (action)
                {
                    case "offer": mailbox.Offer(signal, now); return Results.NoContent();
                    case "answer":
                    case "reject": mailbox.Answer(signal, now); return Results.NoContent();
                    case "poll":
                        var offer = mailbox.Poll(signal, now);
                        return offer is null ? Results.NoContent() : Results.Json(offer);
                    case "fetch":
                        var answer = mailbox.Fetch(signal, now);
                        return answer is null ? Results.NoContent() : Results.Json(answer);
                    default: return Results.BadRequest();
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or CryptographicException or
                FormatException or ArgumentException)
            { return Results.BadRequest(); }
            catch (InvalidOperationException)
            { return Results.StatusCode(StatusCodes.Status409Conflict); }
        });
        return app;
    }
}
