using System.Text;

namespace Backseat.Core.Contracts;

/// <summary>
/// Reads the byte-identical embedded copies of the Backseat agent skill files.
/// The canonical copies live in src/game_copilot/agent_skills/&lt;name&gt;/SKILL.md
/// and are embedded under Resources/Skills/&lt;name&gt;/SKILL.md.
/// </summary>
public static class EmbeddedSkills
{
    public const string GearLocker = "gear-locker";
    public const string CharacterMemory = "character-memory";
    public const string PlayerProfile = "player-profile";
    public const string Memory = "memory";
    public const string SessionCompact = "session-compact";

    public static IReadOnlyList<string> Names { get; } = [GearLocker, CharacterMemory, SessionCompact];

    public static byte[] ReadBytes(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var assembly = typeof(EmbeddedSkills).Assembly;
        string normalizedName = name.Replace('-', '_');
        string suffix = $".skills.{normalizedName}.skill.md";
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            string normalized = resource.Replace('\\', '.').Replace('/', '.');
            if (normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                using Stream? stream = assembly.GetManifestResourceStream(resource);
                if (stream is null)
                {
                    break;
                }

                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        throw new KeyNotFoundException($"Embedded skill resource not found: '{name}'.");
    }

    public static string ReadText(string name)
    {
        byte[] bytes = ReadBytes(name);
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(bytes);
    }

    public static bool TryReadBytes(string name, out byte[]? bytes)
    {
        try
        {
            bytes = ReadBytes(name);
            return true;
        }
        catch (KeyNotFoundException)
        {
            bytes = null;
            return false;
        }
    }
}
