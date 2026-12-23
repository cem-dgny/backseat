using System.Windows.Input;

namespace Backseat.App.Infrastructure;

public enum ToastKind
{
    Info,
    Success,
    Error,
}

public sealed class ToastItem : ObservableObject
{
    public ToastItem(long id, string message, ToastKind kind, string? key = null, Action<ToastItem>? onDismiss = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        Id = id;
        Message = message;
        Kind = kind;
        Key = key;
        DismissCommand = new RelayCommand(() => onDismiss?.Invoke(this));
    }

    public long Id { get; }

    public string Message { get; }

    public ToastKind Kind { get; }

    public string? Key { get; }

    public ICommand DismissCommand { get; }
}
