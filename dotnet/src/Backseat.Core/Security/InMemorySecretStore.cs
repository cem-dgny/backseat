using System.Collections.Concurrent;
using Backseat.Core.Contracts;

namespace Backseat.Core.Security;

/// <summary>
/// Thread-safe in-memory <see cref="ISecretStore"/> for unit tests and
/// non-persistent scenarios. Secrets are held only for the process lifetime.
/// </summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new(StringComparer.Ordinal);

    public bool IsPersistent => false;

    public string StoreDescription => "In-memory (test)";

    public bool HasSecret(string key)
    {
        ValidateKey(key);
        return _secrets.ContainsKey(key);
    }

    public string? GetSecret(string key)
    {
        ValidateKey(key);
        return _secrets.TryGetValue(key, out string? value) ? value : null;
    }

    public void SetSecret(string key, string value)
    {
        ValidateKey(key);
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        if (value.Length == 0)
        {
            throw new ArgumentException("Secret value must not be empty.", nameof(value));
        }

        _secrets[key] = value;
    }

    public bool DeleteSecret(string key)
    {
        ValidateKey(key);
        return _secrets.TryRemove(key, out _);
    }

    public IReadOnlyList<string> ListKnownPresentKeys(IEnumerable<string> candidateKeys)
    {
        if (candidateKeys is null)
        {
            throw new ArgumentNullException(nameof(candidateKeys));
        }

        var present = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string candidate in candidateKeys)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !seen.Add(candidate))
            {
                continue;
            }

            if (_secrets.ContainsKey(candidate))
            {
                present.Add(candidate);
            }
        }

        return present;
    }

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Secret key must not be empty or whitespace.", nameof(key));
        }
    }
}
