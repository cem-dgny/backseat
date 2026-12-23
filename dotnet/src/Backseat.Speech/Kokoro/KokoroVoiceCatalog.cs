using Backseat.Core.Contracts;

namespace Backseat.Speech.Kokoro;

/// <summary>
/// Merges installed or bundled Kokoro voice IDs with curated friendly labels
/// and preserves an explicitly configured voice even when no file is present.
/// </summary>
public sealed class KokoroVoiceCatalog : IVoiceCatalog
{
    private static readonly IReadOnlyDictionary<string, string> DefaultFriendlyLabels =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["af_heart"] = "Heart, US Female",
            ["af_bella"] = "Bella, US Female",
            ["af_nicole"] = "Nicole, US Female",
            ["af_sarah"] = "Sarah, US Female",
            ["af_sky"] = "Sky, US Female",
            ["am_adam"] = "Adam, US Male",
            ["am_michael"] = "Michael, US Male",
            ["bf_emma"] = "Emma, UK Female",
            ["bf_isabella"] = "Isabella, UK Female",
            ["bm_george"] = "George, UK Male",
            ["bm_lewis"] = "Lewis, UK Male",
        };

    private static readonly IReadOnlyDictionary<string, string> DefaultVoiceSuffixes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["af"] = "US Female",
            ["am"] = "US Male",
            ["bf"] = "UK Female",
            ["bm"] = "UK Male",
            ["ef"] = "Spanish Female",
            ["em"] = "Spanish Male",
            ["ff"] = "French Female",
            ["fm"] = "French Male",
            ["hf"] = "Hindi Female",
            ["hm"] = "Hindi Male",
            ["if"] = "Italian Female",
            ["im"] = "Italian Male",
            ["jf"] = "Japanese Female",
            ["jm"] = "Japanese Male",
            ["pf"] = "Portuguese Female",
            ["pm"] = "Portuguese Male",
            ["zf"] = "Chinese Female",
            ["zm"] = "Chinese Male",
        };

    private readonly KokoroModelStore _store;
    private readonly IReadOnlyDictionary<string, string> _friendlyLabels;
    private readonly bool _deriveDefaultLabels;

    public KokoroVoiceCatalog(
        KokoroModelStore? modelStore = null,
        IReadOnlyDictionary<string, string>? friendlyLabels = null)
    {
        _store = modelStore ?? new KokoroModelStore();
        _friendlyLabels = friendlyLabels ?? DefaultFriendlyLabels;
        _deriveDefaultLabels = friendlyLabels is null;
    }

    public IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null)
    {
        IReadOnlyList<string> installed = _store.ListInstalledVoiceIds();
        var ids = new List<string>(installed.Count + 1);
        ids.AddRange(installed);

        if (!string.IsNullOrWhiteSpace(includeVoiceId)
            && !ids.Contains(includeVoiceId, StringComparer.Ordinal))
        {
            ids.Add(includeVoiceId);
        }

        var options = new List<VoiceOption>(ids.Count);
        foreach (string id in ids)
        {
            options.Add(new VoiceOption(id, BuildLabel(id)));
        }

        return options;
    }

    private string BuildLabel(string id)
    {
        if (_friendlyLabels.TryGetValue(id, out string? friendly))
        {
            return $"{id} ({friendly})";
        }

        if (_deriveDefaultLabels && TryDeriveLabel(id, out string derived))
        {
            return $"{id} ({derived})";
        }

        return id;
    }

    private static bool TryDeriveLabel(string id, out string label)
    {
        label = string.Empty;
        const int PrefixLength = 2;
        if (id.Length <= PrefixLength + 1
            || id[PrefixLength] != '_')
        {
            return false;
        }

        string prefix = id[..PrefixLength];
        if (!DefaultVoiceSuffixes.TryGetValue(prefix, out string? suffix))
        {
            return false;
        }

        string name = FormatVoiceName(id[(PrefixLength + 1)..]);
        if (name.Length == 0)
        {
            return false;
        }

        label = $"{name}, {suffix}";
        return true;
    }

    private static string FormatVoiceName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        var words = new List<string>();
        foreach (string part in rawName.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] hyphenParts = part.Split('-', StringSplitOptions.RemoveEmptyEntries);
            if (hyphenParts.Length == 0)
            {
                continue;
            }

            for (int index = 0; index < hyphenParts.Length; index++)
            {
                string segment = hyphenParts[index];
                if (segment.Length == 0)
                {
                    continue;
                }

                hyphenParts[index] = char.ToUpperInvariant(segment[0]) + segment[1..];
            }

            words.Add(string.Join('-', hyphenParts));
        }

        return string.Join(' ', words);
    }
}
