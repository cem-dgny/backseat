using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;

namespace Backseat.App.ViewModels;

/// <summary>
/// Shared one-step Quick Add Game state used by the General Gaming Live welcome
/// card, the Companion stateless Memory sub-view, and the Profile Switcher popup.
/// </summary>
public sealed class QuickAddGameViewModel : ObservableObject
{
    public const int MaxGameNameLength = 60;
    public const string PlaceholderText = "Game name (e.g. Elden Ring, Factorio)";
    public const string CompactPlaceholderText = "Add a game (e.g. Elden Ring)";
    public const string EmptyNameError = "Enter a game name.";
    public const string UnavailableError = "Adding a game is unavailable right now.";

    private readonly IUiDispatcher _dispatcher;
    private readonly ToastService? _toasts;
    private readonly Func<string, CancellationToken, Task<ProfileRecord>>? _createQuickGame;
    private readonly Action<ProfileRecord>? _onAdded;

    private string _gameName = string.Empty;
    private bool _isAddingGame;
    private string _errorMessage = string.Empty;

    public QuickAddGameViewModel(
        IUiDispatcher dispatcher,
        ToastService? toasts = null,
        Func<string, CancellationToken, Task<ProfileRecord>>? createQuickGame = null,
        Action<ProfileRecord>? onAdded = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
        _toasts = toasts;
        _createQuickGame = createQuickGame;
        _onAdded = onAdded;
        SubmitCommand = new AsyncRelayCommand(
            () => Track(SubmitAsync()),
            () => CanSubmit);
    }

    public string GameName
    {
        get => _gameName;
        set
        {
            string next = value ?? string.Empty;
            if (!SetProperty(ref _gameName, next))
            {
                return;
            }

            OnPropertyChanged(nameof(HasGameName));
            if (HasError)
            {
                ErrorMessage = string.Empty;
            }
        }
    }

    public bool HasGameName => !string.IsNullOrEmpty(_gameName);

    public bool IsAddingGame
    {
        get => _isAddingGame;
        private set
        {
            if (SetProperty(ref _isAddingGame, value))
            {
                OnPropertyChanged(nameof(CanSubmit));
                OnPropertyChanged(nameof(SubmitButtonText));
                OnPropertyChanged(nameof(CompactSubmitButtonText));
                SubmitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    public bool IsAvailable => _createQuickGame is not null;

    public bool CanSubmit => !_isAddingGame;

    public string SubmitButtonText => _isAddingGame ? "Adding..." : "Add game";

    public string CompactSubmitButtonText => _isAddingGame ? "..." : "Add";

    public AsyncRelayCommand SubmitCommand { get; }

    internal Task PendingOperation { get; private set; } = Task.CompletedTask;

    public void Clear()
    {
        GameName = string.Empty;
        ErrorMessage = string.Empty;
    }

    public async Task<ProfileRecord?> SubmitAsync(CancellationToken ct = default)
    {
        if (_isAddingGame)
        {
            return null;
        }

        string trimmed = (_gameName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            await OnUiAsync(() => ErrorMessage = EmptyNameError).ConfigureAwait(true);
            return null;
        }

        if (trimmed.Length > MaxGameNameLength)
        {
            await OnUiAsync(() => ErrorMessage = "Game name must be 60 characters or fewer.").ConfigureAwait(true);
            return null;
        }

        if (_createQuickGame is null)
        {
            await OnUiAsync(() => ErrorMessage = UnavailableError).ConfigureAwait(true);
            return null;
        }

        await OnUiAsync(() =>
        {
            ErrorMessage = string.Empty;
            IsAddingGame = true;
        }).ConfigureAwait(true);

        try
        {
            ProfileRecord record = await _createQuickGame(trimmed, ct).ConfigureAwait(true);
            await OnUiAsync(() =>
            {
                GameName = string.Empty;
                ErrorMessage = string.Empty;
                _onAdded?.Invoke(record);
                _toasts?.ShowSuccess($"Added game: {record.DisplayName}");
            }).ConfigureAwait(true);
            return record;
        }
        catch (Exception ex)
        {
            string message = RelativeTimeFormatter.ErrorText(ex);
            await OnUiAsync(() => ErrorMessage = message).ConfigureAwait(true);
            return null;
        }
        finally
        {
            await OnUiAsync(() => IsAddingGame = false).ConfigureAwait(true);
        }
    }

    private Task Track(Task operation)
    {
        PendingOperation = operation;
        return operation;
    }

    private Task OnUiAsync(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return _dispatcher.InvokeAsync(action);
    }
}
