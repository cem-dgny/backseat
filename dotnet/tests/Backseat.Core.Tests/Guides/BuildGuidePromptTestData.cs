using System.Text;

namespace Backseat.Core.Tests.Guides;

internal static class BuildGuidePromptTestData
{
    public static readonly string[] StageTitles =
    [
        "Act 1 - SPARK",
        "Act 2 - SPARK",
        "Act 3 - SPARK",
        "Act 4 - SPARK",
        "Act 5 - SPARK",
        "Act 6 - SPARK",
        "Endgame - CoA Comet",
        "Endgame - Spark Swap",
    ];

    public const string TrailingProfileBullet = "Prefers short spoken answers.";

    public static string StageMarker(int index) => $"STAGE{index + 1}MARKER";

    public static string BuildEightStageGuide()
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Path of Exile 2 Companion Profile");
        builder.AppendLine();
        builder.AppendLine("## Voice & Response Style");
        builder.AppendLine("You are a concise voice companion for Path of Exile 2.");
        builder.AppendLine();
        builder.AppendLine("## Gameplay & Lookup Rules");
        builder.AppendLine("- Compare each item with its equipped slot.");
        builder.AppendLine();
        string filler = "- **Note:** " + new string('a', 104);
        for (int index = 0; index < StageTitles.Length; index++)
        {
            builder.Append("## Active Build: ").AppendLine(StageTitles[index]);
            builder.AppendLine();
            builder.AppendLine("### Skill & Support Progression");
            builder.Append("- **").Append(StageMarker(index)).AppendLine("**: Spark");
            for (int line = 0; line < 50; line++)
            {
                builder.AppendLine(filler);
            }

            builder.AppendLine();
        }

        builder.AppendLine("## Player Profile");
        builder.AppendLine("<!-- backseat:player-profile:start -->");
        builder.Append("- ").AppendLine(TrailingProfileBullet);
        builder.Append("<!-- backseat:player-profile:end -->");
        return builder.ToString();
    }
}
