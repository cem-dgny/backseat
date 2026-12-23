namespace Backseat.Core.Guides;

public sealed record BuildBullet
{
    public string Label { get; init; } = "";

    public string Detail { get; init; } = "";
}

public sealed record BuildSection
{
    public string Title { get; init; } = "";

    public IReadOnlyList<BuildBullet> Bullets { get; init; } = [];

    public IReadOnlyList<string> Paragraphs { get; init; } = [];
}

public sealed record BuildStage
{
    public string Id { get; init; } = "";

    public string Title { get; init; } = "";

    public string Subtitle { get; init; } = "";

    public IReadOnlyList<BuildSection> Sections { get; init; } = [];
}

public sealed record BuildHighlightSection
{
    public string Heading { get; init; } = "";

    public IReadOnlyList<string> Bullets { get; init; } = [];
}
