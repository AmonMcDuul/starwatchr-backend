using System.Security.Cryptography;
using System.Text;

namespace Api.Security;

/// <summary>Compares a caller's key with a configured secret. An absent or short secret matches nothing.</summary>
internal static class SharedKey
{
    private const int MinimumLength = 32;

    public static bool IsConfigured(IConfiguration configuration, string configurationKey) =>
        configuration[configurationKey] is { Length: >= MinimumLength } key && !string.IsNullOrWhiteSpace(key);

    public static bool Matches(IConfiguration configuration, string configurationKey, string? supplied)
    {
        if (!IsConfigured(configuration, configurationKey))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(configuration[configurationKey]!)),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied ?? string.Empty)));
    }
}
