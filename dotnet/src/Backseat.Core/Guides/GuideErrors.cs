using System.Diagnostics.CodeAnalysis;

namespace Backseat.Core.Guides;

/// <summary>
/// Base error for build guide operations, mapped to an HTTP status code by the UI layer.
/// Mirrors <c>game_copilot.ui.guides.GuideError</c>.
/// </summary>
[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Guide exceptions always carry an HTTP status code.")]
public abstract class GuideException : Exception
{
    protected GuideException(string message, int statusCode)
        : base(message)
    {
        StatusCode = statusCode;
    }

    protected GuideException(string message, int statusCode, Exception innerException)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Guide validation errors always map to HTTP 400.")]
public sealed class GuideValidationException : GuideException
{
    public GuideValidationException(string message)
        : base(message, 400)
    {
    }

    public GuideValidationException(string message, Exception innerException)
        : base(message, 400, innerException)
    {
    }
}

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Guide path errors always map to HTTP 403.")]
public sealed class GuidePathException : GuideException
{
    public GuidePathException(string message)
        : base(message, 403)
    {
    }

    public GuidePathException(string message, Exception innerException)
        : base(message, 403, innerException)
    {
    }
}

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Missing guide errors always map to HTTP 404.")]
public sealed class GuideNotFoundException : GuideException
{
    public GuideNotFoundException(string message)
        : base(message, 404)
    {
    }

    public GuideNotFoundException(string message, Exception innerException)
        : base(message, 404, innerException)
    {
    }
}
