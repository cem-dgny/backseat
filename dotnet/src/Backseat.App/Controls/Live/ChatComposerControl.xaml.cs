using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Backseat.App.ViewModels;

namespace Backseat.App.Controls.Live;

public partial class ChatComposerControl : UserControl
{
    public ChatComposerControl()
    {
        InitializeComponent();
        ComposerBox.PreviewKeyDown += OnComposerPreviewKeyDown;
        DataObject.AddPastingHandler(ComposerBox, OnComposerPasting);
    }

    private LiveViewModel? ViewModel => DataContext as LiveViewModel;

    internal bool HandleComposerKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.ImeProcessed)
        {
            return false;
        }

        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            LiveViewModel? viewModel = ViewModel;
            if (viewModel is { CanCancelTurn: true })
            {
                viewModel.CancelTurnCommand.Execute(null);
                return true;
            }

            return false;
        }

        if (key == Key.Enter)
        {
            if ((modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                return false;
            }

            if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
            {
                return false;
            }

            LiveViewModel? viewModel = ViewModel;
            if (viewModel is not null && viewModel.SendComposerCommand.CanExecute(null))
            {
                viewModel.SendComposerCommand.Execute(null);
            }

            return true;
        }

        if (key == Key.V && (modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (ViewModel is null)
            {
                return false;
            }

            RoutePaste(modifiers);
            return true;
        }

        return false;
    }

    internal void RoutePaste(ModifierKeys modifiers)
    {
        LiveViewModel? viewModel = ViewModel;
        if (viewModel is null)
        {
            return;
        }

        if ((modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            _ = viewModel.PastePlainTextAsync(InsertAtCaret);
        }
        else
        {
            _ = viewModel.SmartPasteAsync(InsertAtCaret);
        }
    }

    private void OnComposerPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = HandleComposerKey(e.Key, Keyboard.Modifiers);
    }

    private void OnComposerPasting(object sender, DataObjectPastingEventArgs e)
    {
        e.Handled = true;
        e.CancelCommand();
        RoutePaste(Keyboard.Modifiers);
    }

    private void InsertAtCaret(string text)
    {
        LiveViewModel? viewModel = ViewModel;
        if (viewModel is null || string.IsNullOrEmpty(text))
        {
            return;
        }

        string current = viewModel.ComposerText ?? string.Empty;
        int start;
        int length;
        if (ComposerBox.SelectionLength > 0)
        {
            start = Math.Clamp(ComposerBox.SelectionStart, 0, current.Length);
            length = Math.Clamp(ComposerBox.SelectionLength, 0, current.Length - start);
        }
        else
        {
            start = Math.Clamp(ComposerBox.CaretIndex, 0, current.Length);
            length = 0;
        }

        string updated = current.Remove(start, length).Insert(start, text);
        viewModel.ComposerText = updated;
        int caret = start + text.Length;
        ComposerBox.CaretIndex = caret;
        ComposerBox.SelectionLength = 0;
        ComposerBox.Focus();
    }
}
