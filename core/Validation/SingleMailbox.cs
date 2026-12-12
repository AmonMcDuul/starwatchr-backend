using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Mail;

namespace Core.Validation;

/// <summary>
/// Accepts exactly one bare mailbox (<c>name@example.com</c>) and nothing that
/// System.Net.Mail could read as a list, a display name or a header continuation.
/// Used for every recipient address that comes from a request: in model validation
/// and again right before sending.
/// </summary>
public static class SingleMailbox
{
    public const int MaxLength = 254;
    public const int MaxLocalPartLength = 64;

    // List separators, display-name/route syntax, quoting and comments.
    private const string ForbiddenCharacters = ",;<>()[]\"\\:";

    public static bool TryParse([NotNullWhen(true)] string? input, [NotNullWhen(true)] out MailAddress? address)
    {
        address = null;
        if (input is null)
            return false;

        var value = input.Trim();
        if (value.Length is 0 or > MaxLength)
            return false;

        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || ForbiddenCharacters.Contains(c))
                return false;

            // Invisible formatting (e.g. right-to-left override, zero-width joiners).
            if (char.GetUnicodeCategory(c) == UnicodeCategory.Format)
                return false;
        }

        var at = value.IndexOf('@');
        if (at <= 0 || at != value.LastIndexOf('@'))
            return false;

        var local = value[..at];
        var domain = value[(at + 1)..];
        if (local.Length > MaxLocalPartLength || !IsDotSeparated(local))
            return false;

        // Rejects single-label hosts such as root@localhost.
        if (!domain.Contains('.') || !IsDotSeparated(domain))
            return false;

        if (!MailAddress.TryCreate(value, out var parsed) ||
            parsed.DisplayName.Length != 0 ||
            !string.Equals(parsed.Address, value, StringComparison.Ordinal))
            return false;

        address = parsed;
        return true;
    }

    private static bool IsDotSeparated(string part) =>
        part.Length > 0 && !part.StartsWith('.') && !part.EndsWith('.') && !part.Contains("..");
}

/// <summary>Model validation for <see cref="SingleMailbox"/>. Combine with [Required].</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class SingleMailboxAttribute : ValidationAttribute
{
    public SingleMailboxAttribute() : base("Enter exactly one email address.") { }

    public override bool IsValid(object? value) =>
        value is null || value is string text && SingleMailbox.TryParse(text, out _);
}
