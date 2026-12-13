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
    private int textKey, textMods;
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
        editor.TextCompositionStarted += (_, _) =>
        {
            composing = true;
            Canvas.SetZIndex(editor, 1);
            editor.Opacity = 1;
        };
        editor.TextCompositionEnded += (_, _) =>
        {
            composing = false;
            Canvas.SetZIndex(editor, 0);
            editor.Opacity = 0;
            textKey = textMods = 0;
            SendText();
        };
        editor.TextChanged += (_, _) => SendText();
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
            selecting = false;
            pointerButton = 0;
        };
        surface.PointerWheelChanged += OnWheel;
    }

    private void SetFocus(bool value)
    {
        if (session == 0 || focused == value) return;
        focused = value;
        Native.Focus(session, value ? 1 : 0);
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
        if (session == 0 || composing) return;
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
            VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or >= VirtualKey.F1 and <= VirtualKey.F24;
        if (down && !special && ((mods & (Ctrl | Alt)) == 0 || Down(VirtualKey.RightMenu)))
        {
            textKey = (int)e.Key;
            textMods = mods & Shift;
            return;
        }
        int action = down ? (e.KeyStatus.WasKeyDown ? 2 : 1) : 0;
        if (Native.Key(session, (int)e.Key, mods, action, null, 0) == 0) return;
        e.Handled = true;
        Flush(down);
    }

    private unsafe void SendText()
    {
        if (session == 0 || composing || editor.Text.Length == 0) return;
        string text = editor.Text;
        editor.Text = "";
        if (text.Length == 1 && char.IsControl(text[0])) return;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        fixed (byte* ptr = bytes)
        {
            if (Native.Key(session, textKey, textMods, 1, ptr, (nuint)bytes.Length) != 0)
                Flush(true);
            else
            {
                Scroll(0);
                Input?.Invoke(bytes);
            }
        }
        textKey = textMods = 0;
    }

    public unsafe bool Copy()
    {
        if (session == 0) return false;
        nuint length = Native.Copy(session, out byte* data);
        if (length == 0) return false;
        try
        {
            var package = new DataPackage();
            package.SetText(Encoding.UTF8.GetString(data, checked((int)length)));
            Clipboard.SetContent(package);
            Native.ClearSelection(session);
            surface.Invalidate();
        }
        catch (COMException) { }
        finally
        {
            Native.CopyFree(data, length);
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
            if (session == 0 || bytes.Length == 0) return;
            int result;
            unsafe
            {
                fixed (byte* ptr = bytes) result = Native.Paste(session, ptr, (nuint)bytes.Length, 0);
            }
            if (result == 0)
            {
                var confirmation = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "Paste into terminal?",
                    Content = "The clipboard contains line breaks or control characters that can run commands immediately.",
                    PrimaryButtonText = "Paste",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await confirmation.ShowAsync() != ContentDialogResult.Primary || session == 0) return;
                unsafe
                {
                    fixed (byte* ptr = bytes) Native.Paste(session, ptr, (nuint)bytes.Length, 1);
                }
            }
            Flush(true);
        }
        catch (COMException) { }
    }

    private void Scroll(int lines)
    {
        Native.Scroll(session, lines);
        surface.Invalidate();
    }

    private bool SendPointer(Point position, int action, int button)
    {
        float x = Math.Clamp((float)position.X / cellWidth * pixelWidth, 0, Columns * pixelWidth - 1);
        float y = Math.Clamp((float)position.Y / cellHeight * pixelHeight, 0, Rows * pixelHeight - 1);
        if (Native.Mouse(session, action, button, Modifiers(), x, y) == 0) return false;
        Flush();
        return true;
    }

    private void Select(Point position, bool start)
    {
        int column = Math.Clamp((int)(position.X / cellWidth), 0, Columns - 1);
        int row = Math.Clamp((int)(position.Y / cellHeight), 0, Rows - 1);
        Native.Select(session, (ushort)column, (ushort)row, start ? 1 : 0);
        surface.Invalidate();
    }

    private unsafe Uri? LinkAt(Point position)
    {
        int x = Math.Clamp((int)(position.X / cellWidth), 0, Columns - 1);
        int y = Math.Clamp((int)(position.Y / cellHeight), 0, Rows - 1);
        byte* buffer = stackalloc byte[4096];
        int length = (int)Native.Link(session, (ushort)x, (ushort)y, buffer, 4096);
        if (length != 0) return WebLink(Encoding.UTF8.GetString(buffer, length));
        if (Native.Render(session, out var frame, focused ? 1 : 0) == 0) return null;
        var row = new StringBuilder();
        int offset = -1;
        foreach (var run in new ReadOnlySpan<Native.Run>(frame.Runs, frame.Count))
        {
            if (run.Y != y) continue;
            if (x >= run.X && x < run.X + run.Width) offset = row.Length + (run.Length == run.Width ? x - run.X : 0);
            row.Append(Encoding.UTF8.GetString(frame.Text + run.Offset, run.Length));
        }
        if (offset < 0) return null;
        int start = offset, end = offset;
        while (start > 0 && !char.IsWhiteSpace(row[start - 1])) start--;
        while (end < row.Length && !char.IsWhiteSpace(row[end])) end++;
        return WebLink(row.ToString(start, end - start).Trim('<', '>', '(', ')', '[', ']', '“', '”', ',', '.'));
    }

    private static Uri? WebLink(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

    private void ShowContextMenu(Point position)
    {
        var menu = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = "Copy", KeyboardAcceleratorTextOverride = "Ctrl+C", IsEnabled = Native.HasSelection(session) != 0 };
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
            if (session != 0) editor.Focus(FocusState.Programmatic);
        };
        menu.ShowAt(surface, position);
    }

    private void OnPress(object sender, PointerRoutedEventArgs e)
    {
        if (session == 0) return;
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
        if (session == 0) return;
        var point = e.GetCurrentPoint(surface);
        if (selecting) Select(point.Position, false);
        else SendPointer(point.Position, Motion, pointerButton);
    }

    private void OnRelease(object sender, PointerRoutedEventArgs e)
    {
        if (session == 0) return;
        if (!selecting && pointerButton != 0) SendPointer(e.GetCurrentPoint(surface).Position, Release, pointerButton);
        surface.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (session == 0) return;
        var point = e.GetCurrentPoint(surface);
        if (point.Properties.IsHorizontalMouseWheel) return;
        wheelRemainder += point.Properties.MouseWheelDelta;
        int clicks = wheelRemainder / 120;
        wheelRemainder %= 120;
        for (int i = 0; i < Math.Abs(clicks) && session != 0; i++)
        {
            if (!SendPointer(point.Position, Press, clicks > 0 ? WheelUp : WheelDown))
                Scroll(clicks > 0 ? -3 : 3);
        }
        e.Handled = true;
    }
}
