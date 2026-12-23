using System.Diagnostics.CodeAnalysis;

namespace Backseat.Core.Contracts;

public static class ExitCodes
{
    public const int Ok = 0;
    public const int Internal = 1;
    public const int Invalid = 2;
    public const int NeedsConfirmation = 3;
    public const int NotApplicable = 4;
    public const int Unreachable = 5;
    public const int OwnerLocked = 6;
    public const int Io = 7;
}

public static class MemoryErrorCodes
{
    public const string InvalidJson = "invalid_json";
    public const string BadInboxPath = "bad_inbox_path";
    public const string ValidationError = "validation_error";
    public const string NeedsConfirmation = "needs_confirmation";
    public const string NotApplicable = "not_applicable";
    public const string ClipboardUnavailable = "clipboard_unavailable";
    public const string ProfileMismatch = "profile_mismatch";
    public const string UnknownSession = "unknown_session";
    public const string Busy = "busy";
    public const string Forbidden = "forbidden";
    public const string HistoryConflict = "history_conflict";
    public const string HistoryPruned = "history_pruned";
    public const string Unauthorized = "unauthorized";
    public const string Unreachable = "unreachable";
    public const string Timeout = "timeout";
    public const string OwnerLocked = "owner_locked";
    public const string IoError = "io_error";
    public const string InternalError = "internal_error";
    public const string PayloadTooLarge = "payload_too_large";
}

public static class MemoryErrorMap
{
    public static int ExitCodeFor(string? code) => code switch
    {
        MemoryErrorCodes.InvalidJson => ExitCodes.Invalid,
        MemoryErrorCodes.BadInboxPath => ExitCodes.Invalid,
        MemoryErrorCodes.ValidationError => ExitCodes.Invalid,
        MemoryErrorCodes.NeedsConfirmation => ExitCodes.NeedsConfirmation,
        MemoryErrorCodes.NotApplicable => ExitCodes.NotApplicable,
        MemoryErrorCodes.ClipboardUnavailable => ExitCodes.NotApplicable,
        MemoryErrorCodes.ProfileMismatch => ExitCodes.NotApplicable,
        MemoryErrorCodes.UnknownSession => ExitCodes.NotApplicable,
        MemoryErrorCodes.Busy => ExitCodes.NotApplicable,
        MemoryErrorCodes.Forbidden => ExitCodes.NotApplicable,
        MemoryErrorCodes.HistoryConflict => ExitCodes.NotApplicable,
        MemoryErrorCodes.HistoryPruned => ExitCodes.NotApplicable,
        MemoryErrorCodes.Unauthorized => ExitCodes.Unreachable,
        MemoryErrorCodes.Unreachable => ExitCodes.Unreachable,
        MemoryErrorCodes.Timeout => ExitCodes.Unreachable,
        MemoryErrorCodes.OwnerLocked => ExitCodes.OwnerLocked,
        MemoryErrorCodes.IoError => ExitCodes.Io,
        _ => ExitCodes.Internal,
    };

    public static int HttpStatusFor(string? code) => code switch
    {
        MemoryErrorCodes.InvalidJson => 400,
        MemoryErrorCodes.BadInboxPath => 400,
        MemoryErrorCodes.ValidationError => 422,
        MemoryErrorCodes.NeedsConfirmation => 409,
        MemoryErrorCodes.NotApplicable => 412,
        MemoryErrorCodes.ClipboardUnavailable => 412,
        MemoryErrorCodes.ProfileMismatch => 412,
        MemoryErrorCodes.UnknownSession => 412,
        MemoryErrorCodes.Busy => 409,
        MemoryErrorCodes.Forbidden => 403,
        MemoryErrorCodes.HistoryConflict => 409,
        MemoryErrorCodes.HistoryPruned => 409,
        MemoryErrorCodes.Unauthorized => 401,
        MemoryErrorCodes.Unreachable => 503,
        MemoryErrorCodes.Timeout => 504,
        MemoryErrorCodes.OwnerLocked => 423,
        MemoryErrorCodes.IoError => 500,
        MemoryErrorCodes.PayloadTooLarge => 413,
        _ => 500,
    };
}

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Domain memory errors always carry a contract error code.")]
public sealed class MemoryOpError : Exception
{
    public MemoryOpError(
        string code,
        string message,
        string hint = "",
        IReadOnlyDictionary<string, object?>? details = null)
        : base(message)
    {
        Code = code;
        Hint = hint;
        Details = details;
    }

    public string Code { get; }

    public string Hint { get; }

    public IReadOnlyDictionary<string, object?>? Details { get; }

    public int ExitCode => MemoryErrorMap.ExitCodeFor(Code);

    public int HttpStatus => MemoryErrorMap.HttpStatusFor(Code);
}
