namespace Backseat.Core.Contracts;

public sealed record GuideFilePayload
{
    public string Name { get; init; } = "";

    public string Content { get; init; } = "";
}

public sealed record GuideWritePayload
{
    public string? Name { get; init; }

    public string? Content { get; init; }

    public IReadOnlyList<GuideFilePayload>? Files { get; init; }

    public string? Source { get; init; }

    public bool Activate { get; init; } = true;
}

public sealed record GuideSummary
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string Source { get; init; } = "";

    public double UpdatedAt { get; init; }

    public int SizeBytes { get; init; }

    public bool IsActive { get; init; }
}

public sealed record GuideMutation
{
    public GuideSummary? Guide { get; init; }

    public string? ActiveGuideId { get; init; }

    public IReadOnlyList<GuideSummary> Guides { get; init; } = [];

    public string Content { get; init; } = "";

    public bool PromptChanged { get; init; }

    public string? DeletedId { get; init; }
}

public sealed record AudioDeviceInfo
{
    public int Index { get; init; }

    public string Name { get; init; } = "";

    public bool IsDefault { get; init; }
}

public sealed record DevicesResponse
{
    public IReadOnlyList<AudioDeviceInfo> Inputs { get; init; } = [];

    public IReadOnlyList<AudioDeviceInfo> Outputs { get; init; } = [];
}
