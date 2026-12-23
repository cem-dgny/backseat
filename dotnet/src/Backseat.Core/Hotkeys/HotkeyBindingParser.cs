using System.Collections.Generic;

namespace Backseat.Core.Hotkeys;

/// <summary>
/// Parses key binding expressions such as CTRL+SHIFT+X into Win32 virtual-key codes.
/// </summary>
public static class HotkeyBindingParser
{
    public static int[] Parse(string? expr)
    {
        string text = (expr ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return [];
        }

        var vks = new List<int>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var seenVks = new HashSet<int>();

        foreach (string rawToken in text.Split('+'))
        {
            string token = rawToken.Trim();
            string name = token.ToUpperInvariant();
            if (!VkMap.TryGet(name, out int vk))
            {
                throw new ArgumentException($"Unknown key name in hotkey binding: '{token}'");
            }

            string canonical = VkMap.CanonicalModifierName(name) ?? name;
            if (!seenNames.Add(canonical) || !seenVks.Add(vk))
            {
                throw new ArgumentException($"Duplicate key '{token}' in hotkey binding: '{text}'");
            }

            vks.Add(vk);
        }

        bool allModifiers = true;
        foreach (int vk in vks)
        {
            if (!VkMap.IsModifier(vk))
            {
                allModifiers = false;
                break;
            }
        }

        if (allModifiers)
        {
            throw new ArgumentException($"Modifier-only hotkey binding is not allowed: '{text}'");
        }

        return [.. vks];
    }
}
