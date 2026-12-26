namespace Core.Validation;

/// <summary>Path of a page view, without the query string and fragment: those can hold personal links or tokens.</summary>
public static class PagePath
{
    public const int MaxLength = 200;

    public static string WithoutQuery(string path)
    {
        var end = path.AsSpan().IndexOfAny('?', '#');
        return end < 0 ? path : path[..end];
    }

    /// <summary>Path to store, cut off at <see cref="MaxLength"/>. False when it is not a site path.</summary>
    public static bool TryClean(string input, out string path)
    {
        path = WithoutQuery(input);
        if (!path.StartsWith('/') || path.Any(char.IsControl))
            return false;

        if (path.Length > MaxLength)
            path = path[..MaxLength];
        return true;
    }
}
