namespace Backseat.Core.Config;

/// <summary>
/// Raised when configuration parsing, type coercion, validation, or patching fails.
/// </summary>
public class ConfigValidationException : Exception
{
    public ConfigValidationException()
    {
    }

    public ConfigValidationException(string message)
        : base(message)
    {
    }

    public ConfigValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Raised when a TOML document is syntactically or semantically malformed.
/// </summary>
public sealed class ConfigParseException : ConfigValidationException
{
    public ConfigParseException()
    {
    }

    public ConfigParseException(string message)
        : base(message)
    {
    }

    public ConfigParseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
