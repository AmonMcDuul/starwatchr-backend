using System.Text;

namespace Core.Validation;

/// <summary>Cleans text before it goes into a mail header or plain-text body.</summary>
public static class MailText
{
    /// <summary>Every control or line-break character becomes a space, so a subject can never start a new header.</summary>
    public static string Subject(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var result = new StringBuilder(value.Length);
        foreach (var c in value)
            result.Append(IsLineBreakOrControl(c) ? ' ' : c);

        return result.ToString().Trim();
    }

    /// <summary>Keeps only \n and \t as control characters; \r\n and \r become \n.</summary>
    public static string Body(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var normalized = value.Replace("\r\n", "\n").Replace('\r', '\n');
        var result = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (c is '\n' or '\t')
                result.Append(c);
            else if (c is '\u2028' or '\u2029')
                result.Append('\n');
            else if (!char.IsControl(c))
                result.Append(c);
        }

        return result.ToString();
    }

    private static bool IsLineBreakOrControl(char c) =>
        char.IsControl(c) || c is '\u2028' or '\u2029';
}
