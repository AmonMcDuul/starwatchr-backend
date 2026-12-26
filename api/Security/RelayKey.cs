namespace Api.Security;

/// <summary>Shared secret between the notification worker and this API.</summary>
public static class RelayKey
{
    public const string HeaderName = "X-Notification-Key";
    public const string ConfigurationKey = "NotificationDelivery:ApiKey";

    public static bool IsConfigured(IConfiguration configuration) =>
        SharedKey.IsConfigured(configuration, ConfigurationKey);

    public static bool Matches(IConfiguration configuration, string? supplied) =>
        SharedKey.Matches(configuration, ConfigurationKey, supplied);
}
