using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;

namespace Api.Security;

public enum MailEndpointKind
{
    /// <summary>Anyone can call it; every request may send one mail via our Gmail account.</summary>
    PublicContact,

    /// <summary>Worker relay: limited only when the caller does not present the relay key.</summary>
    WorkerRelay
}

/// <summary>Marks an action that can send mail, so the rate limiter applies to it.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MailEndpointAttribute(MailEndpointKind kind) : Attribute
{
    public MailEndpointKind Kind { get; } = kind;
}

/// <summary>
/// Real client IP behind Azure App Service, plus rate limits on mail endpoints.
/// Limits live in memory: they reset on restart and count per instance.
/// </summary>
public static class MailProtection
{
    public const int RequestsPerClientPerHour = 10;
    public const int ContactMailsPerDay = 200; // Gmail allows ~500/day per account.

    public static IServiceCollection AddMailProtection(this IServiceCollection services)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            // Proto is needed too: App Service terminates TLS, and without it
            // UseHttpsRedirection would redirect every request.
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            // Only the rightmost X-Forwarded-For entry is added by the App Service front end;
            // anything to its left was supplied by the client.
            options.ForwardLimit = 1;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter =
                        Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };

            // Per client first, so a single client cannot use up the daily budget.
            // Runs before model binding: invalid requests count as well.
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(PerClientPartition),
                PartitionedRateLimiter.Create<HttpContext, string>(DailyPartition));
        });

        return services;
    }

    /// <summary>Call first in the pipeline: real client address, and quiet 413/400 for unreadable bodies.</summary>
    public static WebApplication UseForwardedClientAddress(this WebApplication app)
    {
        // Linux App Service sets ASPNETCORE_FORWARDEDHEADERS_ENABLED=true, which already inserts
        // this middleware (with the options above). Running it twice would consume a second,
        // client-supplied X-Forwarded-For entry.
        if (!string.Equals(app.Configuration["FORWARDEDHEADERS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase))
            app.UseForwardedHeaders();

        // Oversized or malformed bodies (e.g. above the 64 KB limit) surface as an exception during
        // model binding. Answer with its status (413/400) instead of logging a stack trace per request.
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = ex.StatusCode;
            }
        });

        return app;
    }

    private static RateLimitPartition<string> PerClientPartition(HttpContext context)
    {
        var kind = MailEndpoint(context);
        if (kind is null)
            return RateLimitPartition.GetNoLimiter(string.Empty);

        if (kind == MailEndpointKind.WorkerRelay &&
            RelayKey.Matches(
                context.RequestServices.GetRequiredService<IConfiguration>(),
                context.Request.Headers[RelayKey.HeaderName].ToString()))
            return RateLimitPartition.GetNoLimiter(string.Empty);

        return PerClientPerHour(context, RequestsPerClientPerHour);
    }

    internal static RateLimitPartition<string> PerClientPerHour(HttpContext context, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter("client:" + ClientKey(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0
            });

    private static RateLimitPartition<string> DailyPartition(HttpContext context) =>
        MailEndpoint(context) == MailEndpointKind.PublicContact
            ? RateLimitPartition.GetFixedWindowLimiter("contact:day", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = ContactMailsPerDay,
                Window = TimeSpan.FromDays(1),
                QueueLimit = 0
            })
            : RateLimitPartition.GetNoLimiter(string.Empty);

    private static MailEndpointKind? MailEndpoint(HttpContext context)
    {
        // CORS preflights never send mail and must keep working.
        if (HttpMethods.IsOptions(context.Request.Method))
            return null;

        return context.GetEndpoint()?.Metadata.GetMetadata<MailEndpointAttribute>()?.Kind;
    }

    private static string ClientKey(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
            return "unknown";

        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4().ToString();

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // One IPv6 client usually controls a whole /64.
            var bytes = address.GetAddressBytes();
            Array.Clear(bytes, 8, 8);
            return new IPAddress(bytes) + "/64";
        }

        return address.ToString();
    }
}
