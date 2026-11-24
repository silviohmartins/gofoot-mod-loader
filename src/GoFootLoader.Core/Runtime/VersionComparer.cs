namespace GoFootLoader.Runtime;

internal static class VersionComparer
{
    public static bool TryParse(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        int cut = cleaned.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0)
        {
            cleaned = cleaned[..cut];
        }

        string[] parts = cleaned.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 4)
        {
            return false;
        }

        int[] nums = new int[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out int val) || val < 0)
            {
                return false;
            }
            nums[i] = val;
        }

        version = new Version(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }

    public static bool IsAtLeast(Version actual, string? minRequired, out Version parsedMin)
    {
        if (string.IsNullOrWhiteSpace(minRequired))
        {
            parsedMin = new Version(0, 0, 0, 0);
            return true;
        }

        if (!TryParse(minRequired, out parsedMin))
        {
            return true;
        }

        Version normalizedActual = Normalize(actual);
        return normalizedActual >= parsedMin;
    }

    public static bool IsAtLeast(string? actualRaw, string? minRequired, out Version parsedActual, out Version parsedMin)
    {
        parsedActual = new Version(0, 0, 0, 0);
        parsedMin = new Version(0, 0, 0, 0);

        if (string.IsNullOrWhiteSpace(minRequired) || !TryParse(minRequired, out parsedMin))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(actualRaw) || !TryParse(actualRaw, out parsedActual))
        {
            return true;
        }

        return parsedActual >= parsedMin;
    }

    public static Version Normalize(Version v)
    {
        return new Version(
            Math.Max(0, v.Major),
            Math.Max(0, v.Minor),
            Math.Max(0, v.Build),
            Math.Max(0, v.Revision));
    }
}
