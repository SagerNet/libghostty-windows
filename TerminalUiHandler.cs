using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SagerNet.Ghostty;

public interface ITerminalUiHandler
{
    Task<bool> ConfirmUnsafePasteAsync(TerminalView view);

    void ShowError(TerminalView view, Exception error);
}

public class TerminalDialogUiHandler : ITerminalUiHandler
{
    public virtual async Task<bool> ConfirmUnsafePasteAsync(TerminalView view)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = view.XamlRoot,
            Title = "Paste into terminal?",
            Content = "The clipboard contains line breaks or control characters that can run commands immediately.",
            PrimaryButtonText = "Paste",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public virtual async void ShowError(TerminalView view, Exception error)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = view.XamlRoot,
            Title = "Error",
            Content = new TextBlock
            {
                Text = error.Message,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            },
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        };
        await dialog.ShowAsync();
    }
}
