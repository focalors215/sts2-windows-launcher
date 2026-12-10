namespace Sts2Launcher.Core;

/// <summary>Compares version strings such as "v0.113.1" or "1.2"; non-numeric parts are ignored.</summary>
public static class GameVersion
{
    public static int[]? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string trimmed = text.Trim().TrimStart('v', 'V');
        int cut = trimmed.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) trimmed = trimmed[..cut];
        var parts = trimmed.Split('.');
        var numbers = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out numbers[i])) return null;
        }
        return numbers;
    }

    /// <summary>Negative, zero or positive like <see cref="IComparer{T}"/>; null when either side is not a version.</summary>
    public static int? Compare(string? left, string? right)
    {
        var a = Parse(left);
        var b = Parse(right);
        if (a == null || b == null) return null;
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int x = i < a.Length ? a[i] : 0;
            int y = i < b.Length ? b[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }
}
