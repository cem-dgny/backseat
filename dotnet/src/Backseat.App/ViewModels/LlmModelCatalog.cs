using Backseat.Core.Config;
using Backseat.Core.Llm;

namespace Backseat.App.ViewModels;

public sealed record LocalServerPresetOption(string Key, string Label, string BaseUrl)
{
    public override string ToString() => Label;
}

public static class LlmModelCatalog
{
    public const string DefaultModel = "gemini-4-neon-low";
    public const string LocalPresetOllama = "ollama";
    public const string LocalPresetLmStudio = "lmstudio";
    public const string LocalPresetCustom = "custom";
    public const string LocalVisionCaption =
        "Use a vision-capable model for screenshots; text-only models answer without them.";

    public static IReadOnlyList<LocalServerPresetOption> LocalServerPresets { get; } =
    [
        new(
            LocalPresetOllama,
            "Ollama",
            LlmProviderCatalog.LocalDefaultBaseEndpoint),
        new(
            LocalPresetLmStudio,
            "LM Studio",
            LlmProviderCatalog.LocalStudioBaseEndpoint),
        new(
            LocalPresetCustom,
            "Custom local",
            string.Empty),
    ];

    private static readonly Dictionary<string, IReadOnlyList<SettingOption>> OptionsByProvider =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, IReadOnlyList<string>> IdsByProvider =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool HasEffortSuffix(string? model) => AgyCommand.HasEffortSuffix(model);

    public static bool SupportsEffort(string? provider, string? model)
        => LlmProviderCatalog.SupportsEffortSelection(NormalizeProvider(provider), model);

    public static IReadOnlyList<SettingOption> ModelOptions { get; } = BuildOptions(LlmProviderCatalog.Agy);

    public static IReadOnlyList<string> ModelIds { get; } =
        [.. ModelOptions.Select(option => option.Value)];

    public static IReadOnlyList<SettingOption> ProviderOptions { get; } =
        [.. LlmProviderCatalog.Providers.Select(profile => new SettingOption(profile.Key, profile.DisplayName))];

    static LlmModelCatalog()
    {
        OptionsByProvider[LlmProviderCatalog.Agy] = ModelOptions;
        IdsByProvider[LlmProviderCatalog.Agy] = ModelIds;
        foreach (LlmProviderProfile profile in LlmProviderCatalog.Providers)
        {
            if (!OptionsByProvider.ContainsKey(profile.Key))
            {
                IReadOnlyList<SettingOption> options = BuildOptions(profile.Key);
                OptionsByProvider[profile.Key] = options;
                IdsByProvider[profile.Key] = [.. options.Select(option => option.Value)];
            }
        }
    }

    public static IReadOnlyList<SettingOption> OptionsFor(
        string? provider,
        LlmModelDiscoverySnapshot? discovery = null)
    {
        string key = NormalizeProvider(provider);
        IReadOnlyList<SettingOption>? discovered = TryBuildDiscoveredOptions(key, discovery);
        if (discovered is not null)
        {
            return discovered;
        }

        return OptionsByProvider.TryGetValue(key, out IReadOnlyList<SettingOption>? options)
            ? options
            : ModelOptions;
    }

    public static IReadOnlyList<string> IdsFor(
        string? provider,
        LlmModelDiscoverySnapshot? discovery = null)
    {
        string key = NormalizeProvider(provider);
        if (TryBuildDiscoveredOptions(key, discovery) is { } discovered)
        {
            return [.. discovered.Select(option => option.Value)];
        }

        return IdsByProvider.TryGetValue(key, out IReadOnlyList<string>? ids)
            ? ids
            : ModelIds;
    }

    public static string DefaultModelFor(string? provider)
        => LlmProviderCatalog.DefaultModelFor(NormalizeProvider(provider));

    public static string LabelFor(string? model, LlmModelDiscoverySnapshot? discovery = null)
    {
        string id = (model ?? string.Empty).Trim();
        foreach (SettingOption option in OptionsFor(LlmProviderCatalog.Agy, discovery))
        {
            if (string.Equals(option.Value, id, StringComparison.Ordinal))
            {
                return option.Label;
            }
        }

        return id;
    }

    public static string LabelFor(
        string? provider,
        string? model,
        LlmModelDiscoverySnapshot? discovery = null)
    {
        string id = (model ?? string.Empty).Trim();
        foreach (SettingOption option in OptionsFor(provider, discovery))
        {
            if (string.Equals(option.Value, id, StringComparison.Ordinal))
            {
                return option.Label;
            }
        }

        return id;
    }

    public static string ProviderLabel(string? provider)
        => LlmProviderCatalog.LabelForProvider(NormalizeProvider(provider));

    public static string ResolveModelAfterProviderSwitch(
        string? previousProvider,
        string? nextProvider,
        string? currentModel,
        bool keepCustomModel)
        => LlmProviderCatalog.ResolveModelAfterProviderSwitch(
            NormalizeProvider(previousProvider),
            NormalizeProvider(nextProvider),
            currentModel,
            keepCustomModel);

    public static string ResolveEffortAfterModelSwitch(
        string? provider,
        string? model,
        string? currentEffort)
        => LlmProviderCatalog.ResolveEffortAfterModelSwitch(
            NormalizeProvider(provider),
            model,
            currentEffort);

    public static IReadOnlyList<SettingOption> EffortOptions { get; } =
    [
        new("", "Model default"),
        new("none", "None"),
        new("low", "Low"),
        new("medium", "Medium"),
        new("high", "High"),
        new("xhigh", "XHigh"),
        new("max", "Max"),
    ];

    public static string EffortLabel(string? effort)
    {
        string normalized = (effort ?? string.Empty).Trim().ToLowerInvariant();
        foreach (SettingOption option in EffortOptions)
        {
            if (string.Equals(option.Value, normalized, StringComparison.Ordinal))
            {
                return option.Label;
            }
        }

        return "Model default";
    }

    public static LocalServerPresetOption? FindLocalServerPreset(string? key)
    {
        string normalized = (key ?? string.Empty).Trim();
        foreach (LocalServerPresetOption preset in LocalServerPresets)
        {
            if (string.Equals(preset.Key, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return null;
    }

    public static string ResolveLocalServerPresetKey(string? apiBaseUrl)
    {
        string normalized = (apiBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (normalized.Length == 0
            || string.Equals(
                normalized,
                LlmProviderCatalog.LocalDefaultBaseEndpoint,
                StringComparison.OrdinalIgnoreCase))
        {
            return LocalPresetOllama;
        }

        if (string.Equals(
            normalized,
            LlmProviderCatalog.LocalStudioBaseEndpoint,
            StringComparison.OrdinalIgnoreCase))
        {
            return LocalPresetLmStudio;
        }

        return LocalPresetCustom;
    }

    public static bool IsLocalLoopbackBaseUrl(string? apiBaseUrl)
    {
        try
        {
            return ConfigValidator.ValidateLocalApiBaseUrlValue(apiBaseUrl).Length > 0;
        }
        catch (ConfigValidationException)
        {
            return false;
        }
    }

    private static string NormalizeProvider(string? provider)
    {
        string key = LlmProviderCatalog.NormalizeKey(provider);
        return LlmProviderCatalog.IsKnown(key) ? key : LlmProviderCatalog.DefaultProviderKey;
    }

    private static IReadOnlyList<SettingOption>? TryBuildDiscoveredOptions(
        string providerKey,
        LlmModelDiscoverySnapshot? discovery)
    {
        if (discovery is null
            || discovery.Models is not { Count: > 0 } models
            || !string.Equals(
                NormalizeProvider(discovery.Provider),
                providerKey,
                StringComparison.Ordinal))
        {
            return null;
        }

        var options = new List<SettingOption>(models.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (DiscoveredLlmModel model in models)
        {
            if (model is null)
            {
                continue;
            }

            string id = (model.Id ?? string.Empty).Trim();
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(model.Label) ? id : model.Label.Trim();
            options.Add(new SettingOption(id, label));
        }

        return options.Count > 0 ? options : null;
    }

    private static IReadOnlyList<SettingOption> BuildOptions(string provider)
    {
        var options = new List<SettingOption>();
        foreach (LlmModelOption model in LlmProviderCatalog.ModelsFor(provider))
        {
            options.Add(new SettingOption(model.Value, model.Label));
        }

        return options;
    }
}
