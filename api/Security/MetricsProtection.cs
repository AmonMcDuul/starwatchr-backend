using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;

namespace Api.Security;

/// <summary>
/// Requires the metrics read key as "Authorization: Bearer". Runs before model binding and before
/// the controller is created, so a rejected call never reaches the database. A missing setting
/// gives the same 401 as a wrong key.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireMetricsReadKeyAttribute : Attribute, IAuthorizationFilter
{
    public const string ConfigurationKey = "Metrics:ReadKey";
    private const string Scheme = "Bearer ";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var header = context.HttpContext.Request.Headers.Authorization.ToString();
        var supplied = header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) ? header[Scheme.Length..] : null;

        if (!SharedKey.Matches(configuration, ConfigurationKey, supplied))
            context.Result = new UnauthorizedResult();
    }
}

/// <summary>Per-client limits for the metrics endpoints, next to the mail limits in MailProtection.</summary>
public static class MetricsProtection
{
    public const string ReadPolicy = "metrics-read";
    public const string TrackPolicy = "metrics-track";
    public const int ReadsPerClientPerHour = 30; // Rejected calls count too, which slows down guessing.
    public const int PageViewsPerClientPerHour = 300; // Generous: visitors can share one address.

    public static IServiceCollection AddMetricsProtection(this IServiceCollection services) =>
        services.Configure<RateLimiterOptions>(options =>
        {
            options.AddPolicy(ReadPolicy, context => MailProtection.PerClientPerHour(context, ReadsPerClientPerHour));
            options.AddPolicy(TrackPolicy, context => MailProtection.PerClientPerHour(context, PageViewsPerClientPerHour));
        });
}
