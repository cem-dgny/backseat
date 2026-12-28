using System.Globalization;
using System.Numerics;
using System.Reflection;

namespace Backseat.Core.Updates;

/// <summary>
/// Strict SemVer 2.0 version value with optional leading "v" parsing.
/// Build metadata is preserved on the value but ignored for precedence and
/// equality, matching the SemVer 2.0 specification.
/// </summary>
public readonly record struct SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    private static readonly SemVer FallbackVersion = new(0, 1, 0, ["alpha", "1"]);

    public SemVer(
        int major,
        int minor,
        int patch,
        IReadOnlyList<string>? preRelease = null,
        string? buildMetadata = null)
    {
        if (major < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(major), "Major version cannot be negative.");
        }

        if (minor < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minor), "Minor version cannot be negative.");
        }

        if (patch < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(patch), "Patch version cannot be negative.");
        }

        string[] identifiers = preRelease is null || preRelease.Count == 0
            ? []
            : preRelease.ToArray();
        foreach (string identifier in identifiers)
        {
            if (!IsValidIdentifier(identifier, allowLeadingZeroes: false))
            {
                throw new ArgumentException($"Invalid SemVer pre-release identifier '{identifier}'.", nameof(preRelease));
            }
        }

        if (buildMetadata is not null)
        {
            if (buildMetadata.Length == 0 || !ValidateIdentifierList(buildMetadata, allowLeadingZeroes: true))
            {
                throw new ArgumentException("Invalid SemVer build metadata.", nameof(buildMetadata));
            }
        }

        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = identifiers;
        BuildMetadata = buildMetadata;
    }

    public int Major { get; }

    public int Minor { get; }

    public int Patch { get; }

    public IReadOnlyList<string> PreRelease { get; }

    public string? BuildMetadata { get; }

    public bool IsPrerelease => PreRelease is { Count: > 0 };

    public static bool TryParse(string? input, out SemVer version)
    {
        version = default;
        if (string.IsNullOrEmpty(input))
        {
            return false;
        }

        foreach (char c in input)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return false;
            }
        }

        int start = 0;
        if (input[0] is 'v' or 'V')
        {
            start = 1;
            if (start >= input.Length)
            {
                return false;
            }
        }

        string candidate = input[start..];

        string? buildMetadata = null;
        string mainPart = candidate;
        int plusIndex = candidate.IndexOf('+', StringComparison.Ordinal);
        if (plusIndex >= 0)
        {
            buildMetadata = candidate[(plusIndex + 1)..];
            mainPart = candidate[..plusIndex];
            if (buildMetadata.Length == 0 || !ValidateIdentifierList(buildMetadata, allowLeadingZeroes: true))
            {
                return false;
            }
        }

        string? prerelease = null;
        string corePart = mainPart;
        int dashIndex = mainPart.IndexOf('-', StringComparison.Ordinal);
        if (dashIndex >= 0)
        {
            prerelease = mainPart[(dashIndex + 1)..];
            corePart = mainPart[..dashIndex];
            if (prerelease.Length == 0)
            {
                return false;
            }
        }

        string[] coreIdentifiers = corePart.Split('.');
        if (coreIdentifiers.Length != 3)
        {
            return false;
        }

        if (!TryParseNumericIdentifier(coreIdentifiers[0], out int major)
            || !TryParseNumericIdentifier(coreIdentifiers[1], out int minor)
            || !TryParseNumericIdentifier(coreIdentifiers[2], out int patch))
        {
            return false;
        }

        string[] preIdentifiers = [];
        if (prerelease is not null)
        {
            string[] parts = prerelease.Split('.');
            foreach (string part in parts)
            {
                if (!IsValidIdentifier(part, allowLeadingZeroes: false))
                {
                    return false;
                }
            }

            preIdentifiers = parts;
        }

        version = new SemVer(major, minor, patch, preIdentifiers, buildMetadata);
        return true;
    }

    public static SemVer Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!TryParse(input, out SemVer version))
        {
            throw new FormatException($"'{input}' is not a valid SemVer 2.0 version.");
        }

        return version;
    }

    public static SemVer GetCurrentAppVersion(Assembly? assembly = null)
    {
        Assembly target = assembly ?? Assembly.GetEntryAssembly() ?? typeof(SemVer).Assembly;
        try
        {
            AssemblyInformationalVersionAttribute? attribute = target
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            string? informational = attribute?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational)
                && TryParse(informational.Trim(), out SemVer parsed))
            {
                return parsed;
            }
        }
        catch (Exception ex) when (
            ex is TypeLoadException
                or FileNotFoundException
                or FileLoadException
                or BadImageFormatException
                or AmbiguousMatchException
                or TargetInvocationException
                or InvalidOperationException
                or System.Security.SecurityException)
        {
            // Fall through to the assembly version fallback.
        }

        try
        {
            Version? assemblyVersion = target.GetName().Version;
            if (assemblyVersion is not null
                && assemblyVersion.Major >= 0
                && assemblyVersion.Minor >= 0
                && assemblyVersion.Build >= 0
                && !(assemblyVersion.Major == 0
                    && assemblyVersion.Minor == 0
                    && assemblyVersion.Build == 0))
            {
                return new SemVer(assemblyVersion.Major, assemblyVersion.Minor, assemblyVersion.Build);
            }
        }
        catch (Exception ex) when (
            ex is TypeLoadException
                or FileNotFoundException
                or FileLoadException
                or BadImageFormatException
                or InvalidOperationException
                or System.Security.SecurityException)
        {
            // Fall through to the built-in fallback version.
        }

        return FallbackVersion;
    }

    public string ToTagString()
    {
        string prerelease = IsPrerelease ? "-" + string.Join('.', PreRelease ?? []) : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"v{Major}.{Minor}.{Patch}{prerelease}");
    }

    public override string ToString()
    {
        string prerelease = IsPrerelease ? "-" + string.Join('.', PreRelease ?? []) : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}{prerelease}");
    }

    public bool IsNewerThan(SemVer other) => CompareTo(other) > 0;

    public int CompareTo(SemVer other)
    {
        int result = Major.CompareTo(other.Major);
        if (result != 0)
        {
            return result;
        }

        result = Minor.CompareTo(other.Minor);
        if (result != 0)
        {
            return result;
        }

        result = Patch.CompareTo(other.Patch);
        if (result != 0)
        {
            return result;
        }

        bool thisPre = IsPrerelease;
        bool otherPre = other.IsPrerelease;
        if (thisPre != otherPre)
        {
            // Stable versions have higher precedence than pre-release versions.
            return thisPre ? -1 : 1;
        }

        if (!thisPre)
        {
            return 0;
        }

        IReadOnlyList<string> left = PreRelease ?? [];
        IReadOnlyList<string> right = other.PreRelease ?? [];
        int shared = Math.Min(left.Count, right.Count);
        for (int i = 0; i < shared; i++)
        {
            result = ComparePrereleaseIdentifier(left[i], right[i]);
            if (result != 0)
            {
                return result;
            }
        }

        return left.Count.CompareTo(right.Count);
    }

    public bool Equals(SemVer other)
    {
        if (Major != other.Major || Minor != other.Minor || Patch != other.Patch)
        {
            return false;
        }

        IReadOnlyList<string> left = PreRelease ?? [];
        IReadOnlyList<string> right = other.PreRelease ?? [];
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        // Build metadata is intentionally ignored per SemVer 2.0.
        return true;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Patch);
        foreach (string identifier in PreRelease ?? [])
        {
            hash.Add(identifier, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    private static int ComparePrereleaseIdentifier(string left, string right)
    {
        bool leftNumeric = IsAsciiDigits(left);
        bool rightNumeric = IsAsciiDigits(right);
        if (leftNumeric && rightNumeric)
        {
            // Numeric identifiers have no leading zeroes by validation, so a
            // zero-free digit string comparison matches numeric ordering even
            // for values larger than 64 bits.
            BigInteger leftValue = BigInteger.Parse(left, CultureInfo.InvariantCulture);
            BigInteger rightValue = BigInteger.Parse(right, CultureInfo.InvariantCulture);
            return leftValue.CompareTo(rightValue);
        }

        if (leftNumeric)
        {
            return -1;
        }

        if (rightNumeric)
        {
            return 1;
        }

        return StringComparer.Ordinal.Compare(left, right);
    }

    private static bool TryParseNumericIdentifier(string value, out int result)
    {
        result = 0;
        if (string.IsNullOrEmpty(value) || !IsAsciiDigits(value))
        {
            return false;
        }

        if (value.Length > 1 && value[0] == '0')
        {
            return false;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result)
            && result >= 0;
    }

    private static bool ValidateIdentifierList(string value, bool allowLeadingZeroes)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (string part in value.Split('.'))
        {
            if (!IsValidIdentifier(part, allowLeadingZeroes))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidIdentifier(string value, bool allowLeadingZeroes)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (char c in value)
        {
            bool allowed = (c >= '0' && c <= '9')
                || (c >= 'A' && c <= 'Z')
                || (c >= 'a' && c <= 'z')
                || c == '-';
            if (!allowed)
            {
                return false;
            }
        }

        if (!allowLeadingZeroes && IsAsciiDigits(value) && value.Length > 1 && value[0] == '0')
        {
            return false;
        }

        return true;
    }

    private static bool IsAsciiDigits(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }

        return true;
    }
}
