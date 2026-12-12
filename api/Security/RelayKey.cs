using System.Security.Cryptography;
using System.Text;

namespace Api.Security;

/// <summary>Shared secret between the notification worker and this API.</summary>
public static class RelayKey
{
    public const string HeaderName = "X-Notification-Key";
    public const string ConfigurationKey = "NotificationDelivery:ApiKey";
    private const int MinimumLength = 32;

    public static bool IsConfigured(IConfiguration configuration) =>
        configuration[ConfigurationKey] is { Length: >= MinimumLength } key && !string.IsNullOrWhiteSpace(key);

    public static bool Matches(IConfiguration configuration, string? supplied)
    {
        if (!IsConfigured(configuration))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(configuration[ConfigurationKey]!)),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied ?? string.Empty)));
    }
}
