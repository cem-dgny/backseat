namespace Backseat.Core.Updates;

/// <summary>
/// Strict parser for standard sha256sum output ("&lt;64-hex&gt;  &lt;filename&gt;")
/// used by release SHA256SUMS.txt files.
/// </summary>
public static class Sha256SumsParser
{
    private const int Sha256HexLength = 64;

    public static bool TryGetExpectedSha256(string content, string assetFileName, out string normalizedHexHash)
    {
        normalizedHexHash = string.Empty;
        if (content is null || string.IsNullOrEmpty(assetFileName))
        {
            return false;
        }

        if (!TryParse(content, out IReadOnlyDictionary<string, string> parsedEntries))
        {
            return false;
        }

        if (!parsedEntries.TryGetValue(assetFileName, out string? hash))
        {
            return false;
        }

        normalizedHexHash = hash;
        return true;
    }

    public static bool TryParse(string? content, out IReadOnlyDictionary<string, string> entries)
    {
        entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (content is null)
        {
            return false;
        }

        if (content.Length > 0 && content[0] == '\uFEFF')
        {
            content = content[1..];
        }

        var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if (rawLine.Trim().Length == 0)
            {
                continue;
            }

            if (!TryParseLine(rawLine, out string? fileName, out string? hash))
            {
                return false;
            }

            if (parsed.TryGetValue(fileName, out string? existing))
            {
                if (!string.Equals(existing, hash, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                continue;
            }

            parsed[fileName] = hash;
        }

        entries = parsed;
        return true;
    }

    private static bool TryParseLine(string line, out string fileName, out string hash)
    {
        fileName = string.Empty;
        hash = string.Empty;

        int separatorIndex = -1;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] is ' ' or '\t')
            {
                separatorIndex = i;
                break;
            }
        }

        if (separatorIndex <= 0)
        {
            return false;
        }

        string hashPart = line[..separatorIndex];
        if (!IsValidSha256Hex(hashPart))
        {
            return false;
        }

        string remainder = line[separatorIndex..].TrimStart(' ', '\t');
        if (remainder.StartsWith('*'))
        {
            remainder = remainder[1..];
        }

        string candidate = remainder;
        if (candidate.Length == 0 || !IsValidFileName(candidate))
        {
            return false;
        }

        fileName = candidate;
        hash = hashPart.ToLowerInvariant();
        return true;
    }

    private static bool IsValidSha256Hex(string value)
    {
        if (value.Length != Sha256HexLength)
        {
            return false;
        }

        foreach (char c in value)
        {
            bool isHex = (c >= '0' && c <= '9')
                || (c >= 'a' && c <= 'f')
                || (c >= 'A' && c <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidFileName(string fileName)
    {
        if (fileName.Length == 0 || fileName is "." or "..")
        {
            return false;
        }

        if (char.IsWhiteSpace(fileName[0]) || char.IsWhiteSpace(fileName[^1]))
        {
            return false;
        }

        if (fileName.Contains('/', StringComparison.Ordinal)
            || fileName.Contains('\\', StringComparison.Ordinal)
            || fileName.Contains("..", StringComparison.Ordinal)
            || fileName.Contains(':', StringComparison.Ordinal)
            || IsReservedWindowsDeviceName(fileName))
        {
            return false;
        }

        foreach (char c in fileName)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsReservedWindowsDeviceName(string fileName)
    {
        string baseName = fileName;
        int dotIndex = baseName.IndexOf('.');
        if (dotIndex >= 0)
        {
            baseName = baseName[..dotIndex];
        }

        baseName = baseName.TrimEnd(' ');
        if (baseName.Length == 0)
        {
            return false;
        }

        if (string.Equals(baseName, "CON", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "PRN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "AUX", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "NUL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (baseName.Length == 4
            && baseName[3] >= '1'
            && baseName[3] <= '9'
            && (baseName.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || baseName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }
}
