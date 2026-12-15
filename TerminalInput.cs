using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace SagerNet.Ghostty;

public sealed partial class TerminalView
{
    private const int Shift = 1, Ctrl = 2, Alt = 4;
    private const int Press = 0, Release = 1, Motion = 2;
    private const int Left = 1, Right = 2, Middle = 3, WheelUp = 4, WheelDown = 5;
    private bool composing;
    private string preedit = "";
    private int textKey, textScan, textMods;
    private bool textExtended;
    private int pointerButton, wheelRemainder;
    private bool selecting;

    private void ConnectInput()
    {
        GotFocus += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this)) editor.Focus(FocusState.Programmatic);
        };
        editor.GotFocus += (_, _) => SetFocus(true);
        editor.LostFocus += (_, _) => SetFocus(false);
        editor.TextCompositionStarted += (_, _) => composing = true;
        editor.TextCompositionChanged += (_, _) => SetPreedit(editor.Text);
        editor.TextCompositionEnded += (_, _) =>
        {
            composing = false;
            SetPreedit("");
            textKey = textScan = textMods = 0;
            textExtended = false;
            SendText();
        };
        editor.TextChanged += (_, _) =>
        {
            if (composing) SetPreedit(editor.Text);
            else SendText();
        };
        editor.Paste += (_, e) =>
        {
            e.Handled = true;
            Paste();
        };
        PreviewKeyDown += OnKey;
        PreviewKeyUp += OnKey;
        surface.PointerPressed += OnPress;
        surface.PointerMoved += OnMove;
        surface.PointerReleased += OnRelease;
        surface.PointerCaptureLost += (_, _) =>
        {
            if (selecting && session is not null)
            {
                using (session.Enter()) Native.SelectRelease(session.Handle);
            }
            selecting = false;
            pointerButton = 0;
        };
        surface.PointerWheelChanged += OnWheel;
    }

    private void SetPreedit(string text)
    {
        if (preedit == text) return;
        preedit = text;
        surface.Invalidate();
    }

    private void SetFocus(bool value)
    {
        if (session is null || focused == value) return;
        focused = value;
        using (session.Enter()) Native.Focus(session.Handle, value ? 1 : 0);
        surface.Invalidate();
        Flush();
    }

    private static bool Down(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static int Modifiers() =>
        (Down(VirtualKey.Shift) ? Shift : 0) |
        (Down(VirtualKey.Control) ? Ctrl : 0) |
        (Down(VirtualKey.Menu) ? Alt : 0);

    private unsafe void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (session is null || composing) return;
        int mods = Modifiers();
        bool down = !e.KeyStatus.IsKeyReleased;
        if (down)
        {
            bool shortcut = mods == Ctrl || mods == (Ctrl | Shift);
            if ((e.Key == VirtualKey.V && shortcut) || (e.Key == VirtualKey.Insert && mods == Shift))
            {
                e.Handled = true;
                Paste();
                return;
            }
            if (e.Key == VirtualKey.C && shortcut && Copy())
            {
                e.Handled = true;
                return;
            }
            if (mods == Shift && e.Key is VirtualKey.PageUp or VirtualKey.PageDown)
            {
                Scroll(e.Key == VirtualKey.PageUp ? -Rows : Rows);
                e.Handled = true;
                return;
            }
        }

        bool special = e.Key is VirtualKey.Enter or VirtualKey.Tab or VirtualKey.Escape or
            VirtualKey.Back or VirtualKey.Delete or VirtualKey.Insert or VirtualKey.Home or
            VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Left or
            VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.Clear or
            >= VirtualKey.F1 and <= VirtualKey.F24;
        int scan = (int)e.KeyStatus.ScanCode;
        bool extended = e.KeyStatus.IsExtendedKey;
        if (down && !special && ((mods & (Ctrl | Alt)) == 0 || Down(VirtualKey.RightMenu)))
        {
            textKey = (int)e.Key;
            textScan = scan;
            textExtended = extended;
            textMods = mods & Shift;
            return;
        }
        int action = down ? (e.KeyStatus.WasKeyDown ? 2 : 1) : 0;
        using (session.Enter())
        {
            if (Native.Key(session.Handle, (int)e.Key, scan, extended ? 1 : 0, mods, action, null, 0) == 0) return;
        }
        e.Handled = true;
        Flush(down);
    }

    private unsafe void SendText()
    {
        if (session is null || composing || editor.Text.Length == 0) return;
        string text = editor.Text;
        editor.Text = "";
        if (text.Length == 1 && char.IsControl(text[0])) return;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        bool encoded;
        using (session.Enter())
        {
            fixed (byte* ptr = bytes)
                encoded = Native.Key(session.Handle, textKey, textScan, textExtended ? 1 : 0, textMods, 1, ptr, (nuint)bytes.Length) != 0;
        }
        textKey = textScan = textMods = 0;
        textExtended = false;
        if (encoded)
        {
            Flush(true);
            return;
        }
        Scroll(0);
        Input?.Invoke(bytes);
    }

    public unsafe bool Copy()
    {
        if (session is null) return false;
        string text;
        using (session.Enter())
        {
            nuint length = Native.Copy(session.Handle, out byte* data);
            if (length == 0) return false;
            text = Encoding.UTF8.GetString(data, checked((int)length));
            Native.TextFree(data, length);
        }
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception error)
        {
            UiHandler.ShowError(this, error);
        }
        return true;
    }

    public async void Paste()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            var bytes = Encoding.UTF8.GetBytes(await content.GetTextAsync());
            if (session is null || bytes.Length == 0) return;
            if (!IsSafe(bytes) && !await UiHandler.ConfirmUnsafePasteAsync(this)) return;
            Paste(bytes);
        }
        catch (Exception error)
        {
            UiHandler.ShowError(this, error);
        }
    }

    private static unsafe bool IsSafe(byte[] text)
    {
        fixed (byte* ptr = text) return Native.PasteIsSafe(ptr, (nuint)text.Length) != 0;
    }

    private unsafe void Paste(byte[] text)
    {
        if (session is null) return;
        using (session.Enter())
        {
            fixed (byte* ptr = text) Native.Paste(session.Handle, ptr, (nuint)text.Length);
        }
        Flush(true);
    }

    private void Scroll(int lines)
    {
        using (session!.Enter()) Native.Scroll(session.Handle, lines);
        surface.Invalidate();
    }

    private (float X, float Y) Pixels(Point position) => (
        Math.Clamp((float)position.X / cellWidth * pixelWidth, 0, Columns * pixelWidth - 1),
        Math.Clamp((float)position.Y / cellHeight * pixelHeight, 0, Rows * pixelHeight - 1));

    private bool SendPointer(Point position, int action, int button)
    {
        var (x, y) = Pixels(position);
        using (session!.Enter())
        {
            if (Native.Mouse(session.Handle, action, button, Modifiers(), x, y) == 0) return false;
        }
        Flush();
        return true;
    }

    private void Select(Point position, bool press)
    {
        var (x, y) = Pixels(position);
        using (session!.Enter())
        {
            if (press) Native.SelectPress(session.Handle, x, y);
            else Native.SelectDrag(session.Handle, x, y);
        }
        surface.Invalidate();
    }

    private unsafe Uri? LinkAt(Point position)
    {
        var (x, y) = Pixels(position);
        string text;
        bool hyperlink;
        using (session!.Enter())
        {
            nuint length = Native.Link(session.Handle, x, y, out byte* data, out int explicitLink);
            if (length == 0) return null;
            text = Encoding.UTF8.GetString(data, checked((int)length));
            hyperlink = explicitLink != 0;
            Native.TextFree(data, length);
        }
        return WebLink(hyperlink ? text : text.Trim('<', '>', '(', ')', '[', ']', '“', '”', ',', '.'));
    }

    private static Uri? WebLink(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

    private void ShowContextMenu(Point position)
    {
        bool selected;
        using (session!.Enter()) selected = Native.HasSelection(session.Handle) != 0;
        var menu = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = "Copy", KeyboardAcceleratorTextOverride = "Ctrl+C", IsEnabled = selected };
        copy.Click += (_, _) => Copy();
        var paste = new MenuFlyoutItem { Text = "Paste", KeyboardAcceleratorTextOverride = "Ctrl+V" };
        try { paste.IsEnabled = Clipboard.GetContent().Contains(StandardDataFormats.Text); }
        catch (COMException) { paste.IsEnabled = false; }
        paste.Click += (_, _) => Paste();
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        if (LinkRequested != null && LinkAt(position) is { } link)
        {
            var open = new MenuFlyoutItem { Text = "Open link" };
            open.Click += (_, _) => LinkRequested?.Invoke(link);
            menu.Items.Add(open);
        }
        menu.Closed += (_, _) =>
        {
            if (session is not null) editor.Focus(FocusState.Programmatic);
        };
        menu.ShowAt(surface, position);
    }

    private void OnPress(object sender, PointerRoutedEventArgs e)
    {
        if (session is null) return;
        editor.Focus(FocusState.Pointer);
        var point = e.GetCurrentPoint(surface);
        pointerButton = point.Properties.IsRightButtonPressed ? Right : point.Properties.IsMiddleButtonPressed ? Middle : Left;
        e.Handled = true;
        if (pointerButton == Left && Down(VirtualKey.Control) && LinkRequested != null && LinkAt(point.Position) is { } link)
        {
            pointerButton = 0;
            LinkRequested(link);
            return;
        }
        if (!SendPointer(point.Position, Press, pointerButton))
        {
            if (pointerButton == Right)
            {
                pointerButton = 0;
                ShowContextMenu(point.Position);
                return;
            }
            if (pointerButton == Left)
            {
                selecting = true;
                Select(point.Position, true);
            }
            else Paste();
        }
        surface.CapturePointer(e.Pointer);
    }

    private void OnMove(object sender, PointerRoutedEventArgs e)
    {
        if (session is null) return;
        var point = e.GetCurrentPoint(surface);
        if (selecting) Select(point.Position, false);
        else SendPointer(point.Position, Motion, pointerButton);
    }

    private void OnRelease(object sender, PointerRoutedEventArgs e)
    {
        if (session is null) return;
        if (!selecting && pointerButton != 0) SendPointer(e.GetCurrentPoint(surface).Position, Release, pointerButton);
        surface.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (session is null) return;
        var point = e.GetCurrentPoint(surface);
        if (point.Properties.IsHorizontalMouseWheel) return;
        wheelRemainder += point.Properties.MouseWheelDelta;
        int clicks = wheelRemainder / 120;
        wheelRemainder %= 120;
        for (int i = 0; i < Math.Abs(clicks) && session is not null; i++)
        {
            if (!SendPointer(point.Position, Press, clicks > 0 ? WheelUp : WheelDown))
                Scroll(clicks > 0 ? -3 : 3);
        }
        e.Handled = true;
    }
}
