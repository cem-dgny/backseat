namespace Backseat.Core.Profiles;

/// <summary>User-facing profile validation or profile operation error.</summary>
public sealed class ProfileValidationException : Exception
{
    public ProfileValidationException(string message) : base(message) { }

    public ProfileValidationException(string message, Exception innerException) : base(message, innerException) { }
}
