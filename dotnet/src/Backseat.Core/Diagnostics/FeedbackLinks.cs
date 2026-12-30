using System.Net;
using System.Net.Sockets;

namespace Backseat.Core.Diagnostics;

/// <summary>
/// Configurable external feedback destinations. Defaults keep optional Web Form
/// and Discord links hidden until real public URLs are supplied.
/// </summary>
public sealed record FeedbackLinkOptions(
    string GitHubNewIssueUrl = FeedbackLinks.GitHubNewIssueUrl,
    string? WebFormUrl = FeedbackLinks.WebFormUrl,
    string? DiscordInviteUrl = FeedbackLinks.DiscordInviteUrl)
{
    public static FeedbackLinkOptions Default { get; } = new();
}

/// <summary>
/// Public links for bug reports and community feedback plus strict external
/// HTTPS URI validation for opening them in the system browser.
/// </summary>
public static class FeedbackLinks
{
    public const string GitHubNewIssueUrl = "https://github.com/cem-dgny/backseat/issues/new/choose";

    // Drop Cem's Tally or Google Form HTTPS URL here to enable the Web Form button.
    public const string? WebFormUrl = null;

    // Drop Cem's permanent Discord invite HTTPS URL here to enable the Discord button.
    public const string? DiscordInviteUrl = null;

    private const int MaxUriLength = 2048;

    /// <summary>
    /// Accepts only absolute https:// external links without whitespace,
    /// embedded credentials, UNC paths, or loopback hosts.
    /// </summary>
    public static bool TryParseExternalHttpsUri(string? raw, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxUriLength)
        {
            return false;
        }

        foreach (char c in raw)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return false;
            }
        }

        if (raw.StartsWith("//", StringComparison.Ordinal)
            || raw.StartsWith(@"\\", StringComparison.Ordinal)
            || raw.Contains('\\'))
        {
            return false;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? parsed) || parsed is null)
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        string host = parsed.Host;
        if (string.IsNullOrWhiteSpace(host) || host.StartsWith('.') || host.EndsWith('.'))
        {
            return false;
        }

        if (parsed.IsLoopback)
        {
            return false;
        }

        string normalizedHost = host.Trim('[', ']');
        if (string.Equals(normalizedHost, "localhost", StringComparison.OrdinalIgnoreCase)
            || normalizedHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(normalizedHost, out IPAddress? address)
            && IsLoopbackOrUnspecified(address))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static bool IsLoopbackOrUnspecified(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address)
            || address.Equals(IPAddress.Any)
            || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = address.GetAddressBytes();
            return bytes.Length == 4 && bytes[0] == 127;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] bytes = address.GetAddressBytes();
            if (bytes.Length != 16)
            {
                return true;
            }

            for (int index = 0; index < 12; index++)
            {
                if (bytes[index] != 0)
                {
                    return false;
                }
            }

            return true;
        }

        return true;
    }
}
