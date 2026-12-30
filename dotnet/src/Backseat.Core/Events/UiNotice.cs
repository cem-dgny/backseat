namespace Backseat.Core.Events;

/// <summary>
/// Quiet non-fatal notice surfaced by the orchestrator for transient UI feedback
/// such as a skipped F10 clipboard attachment.
/// </summary>
public sealed record UiNotice(string Message, string Severity = "warning");

/// <summary>
/// Optional notice channel implemented by orchestrators that surface non-fatal
/// warnings to the UI without entering the error state.
/// </summary>
public interface IUiNoticeSource
{
    event Action<UiNotice>? NoticeRaised;
}
