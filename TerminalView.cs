using System.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace SagerNet.Ghostty;

public sealed partial class TerminalView : UserControl, IDisposable
{
    private TerminalTheme lightTheme = TerminalTheme.Catalog["Alabaster"];
    private TerminalTheme darkTheme = TerminalTheme.Catalog["Afterglow"];

    public TerminalTheme LightTheme
    {
        get => lightTheme;
        set { lightTheme = value; SetTheme(); }
    }

    public TerminalTheme DarkTheme
    {
        get => darkTheme;
        set { darkTheme = value; SetTheme(); }
    }

    public ITerminalUiHandler UiHandler { get; set; } = new TerminalDialogUiHandler();

    private readonly DispatcherQueue dispatcher;
    private readonly CanvasControl surface = new();
    private readonly CanvasTextFormat[] formats = new CanvasTextFormat[4];
    private readonly TextBox editor = new()
    {
        Opacity = 0,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        IsSpellCheckEnabled = false,
        IsTextPredictionEnabled = false,
        MinWidth = 1,
        MinHeight = 1,
        Padding = new Thickness(0),
        BorderThickness = new Thickness(0),
    };

    private TerminalSession? session;
    private CanvasRenderTarget? backing;
    private Size backingSize;
    private XamlRoot? root;
    private double scale = 1;
    private float cellWidth = 9;
    private float cellHeight = 20;
    private int pixelWidth = 9;
    private int pixelHeight = 20;
    private bool focused;
    private Native.Frame frame;
    private string cursorText = "";

    public int Columns { get; private set; } = 80;
    public int Rows { get; private set; } = 24;
    public int WidthPixels => Columns * pixelWidth;
    public int HeightPixels => Rows * pixelHeight;
    public event Action<string>? TitleChanged;
    public event Action<string, string>? Notification;
    public event Action<Uri>? LinkRequested;
    public event Action<byte[]>? Input;
    public event Action<int, int>? Resized;

    public TerminalView()
    {
        dispatcher = DispatcherQueue;
        FontFamily = new FontFamily("Consolas");
        FontSize = 16;
        IsTabStop = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Content = new Grid { Children = { editor, surface } };
        AutomationProperties.SetName(editor, "Terminal");

        nint handle = Native.Create((ushort)Columns, (ushort)Rows, pixelWidth, pixelHeight);
        if (handle == 0) throw new InvalidOperationException("Could not create the Ghostty terminal.");
        session = new TerminalSession(handle, dispatcher, OnOutput);
        SetTheme();
        ActualThemeChanged += (_, _) => SetTheme();
        Loaded += (_, _) =>
        {
            root = XamlRoot;
            root.Changed += OnRootChanged;
            MeasureFont();
        };
        Unloaded += (_, _) =>
        {
            if (root is null) return;
            root.Changed -= OnRootChanged;
            root = null;
        };
        surface.CreateResources += (_, _) =>
        {
            backing?.Dispose();
            backing = null;
            MeasureFont();
        };
        surface.SizeChanged += (_, _) => Resize();
        surface.Draw += Draw;
        RegisterPropertyChangedCallback(FontFamilyProperty, (_, _) => MeasureFont());
        RegisterPropertyChangedCallback(FontSizeProperty, (_, _) => MeasureFont());
        ConnectInput();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale != scale) MeasureFont();
    }

    private unsafe void SetTheme()
    {
        if (session is null) return;
        bool dark = ActualTheme == ElementTheme.Dark;
        uint[] colors = (dark ? darkTheme : lightTheme).Colors;
        using (session.Enter())
        {
            fixed (uint* palette = colors) Native.Theme(session.Handle, dark ? 1 : 0, palette);
        }
        Native.FrameInvalidate(session.Handle);
        surface.ClearColor = ColorOf(colors[1]);
        surface.Invalidate();
    }

    private void MeasureFont()
    {
        if (session is null || !surface.ReadyToDraw) return;
        for (int i = 0; i < formats.Length; i++)
        {
            formats[i]?.Dispose();
            formats[i] = new CanvasTextFormat
            {
                FontFamily = FontFamily.Source,
                FontSize = (float)FontSize,
                FontWeight = (i & 1) != 0 ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                FontStyle = (i & 2) != 0 ? FontStyle.Italic : FontStyle.Normal,
                WordWrapping = CanvasWordWrapping.NoWrap,
            };
        }
        scale = XamlRoot?.RasterizationScale ?? 1;
        using var layout = new CanvasTextLayout(surface, "M", formats[0], 0, 0);
        cellWidth = (float)layout.LayoutBounds.Width;
        cellHeight = (float)(Math.Ceiling(layout.LayoutBounds.Height * scale) / scale);
        editor.FontFamily = FontFamily;
        editor.FontSize = FontSize;
        editor.Height = cellHeight;
        Native.FrameInvalidate(session.Handle);
        Resize();
        surface.Invalidate();
    }

    private void Resize()
    {
        if (session is null || surface.ActualWidth < cellWidth || surface.ActualHeight < cellHeight) return;
        int columns = Math.Clamp((int)(surface.ActualWidth / cellWidth), 1, ushort.MaxValue);
        int rows = Math.Clamp((int)(surface.ActualHeight / cellHeight), 1, ushort.MaxValue);
        int width = Math.Max(1, (int)Math.Round(cellWidth * scale));
        int height = Math.Max(1, (int)Math.Round(cellHeight * scale));
        bool changed = columns != Columns || rows != Rows;
        if (!changed && width == pixelWidth && height == pixelHeight) return;
        using (session.Enter())
        {
            if (Native.Resize(session.Handle, (ushort)columns, (ushort)rows, width, height) == 0)
                throw new InvalidOperationException("Could not resize the Ghostty terminal.");
        }
        Columns = columns;
        Rows = rows;
        pixelWidth = width;
        pixelHeight = height;
        surface.Invalidate();
        Resized?.Invoke(columns, rows);
        Flush();
    }

    /// <summary>
    /// Queues terminal output for parsing. Off the UI thread, blocks while the parser is too far behind.
    /// </summary>
    public void Write(ReadOnlySpan<byte> data) => session?.Write(data, !dispatcher.HasThreadAccess);

    private void OnOutput()
    {
        if (session is null) return;
        surface.Invalidate();
        int events;
        string title = "", heading = "", body = "";
        using (session.Enter())
        {
            events = Native.Events(session.Handle, out var newTitle, out var newHeading, out var newBody);
            if ((events & 1) != 0) title = newTitle.ToString();
            if ((events & 2) != 0)
            {
                heading = newHeading.ToString();
                body = newBody.ToString();
            }
        }
        if ((events & 1) != 0) TitleChanged?.Invoke(title);
        if ((events & 2) != 0) Notification?.Invoke(heading, body);
        Flush();
    }

    private unsafe void Flush(bool typing = false)
    {
        if (session is null) return;
        byte[] bytes;
        using (session.Enter())
        {
            nuint length = Native.Output(session.Handle, out byte* data);
            if (length == 0) return;
            bytes = new ReadOnlySpan<byte>(data, checked((int)length)).ToArray();
            if (typing) Native.Scroll(session.Handle, 0);
        }
        if (typing) surface.Invalidate();
        Input?.Invoke(bytes);
    }

    internal static Color ColorOf(uint rgb, byte alpha = 255) =>
        Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private unsafe void Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (session is null || sender.Size.Width < 1 || sender.Size.Height < 1) return;
        if (formats[0] is null) MeasureFont();
        if (backing is null || backingSize != sender.Size || backing.Dpi != sender.Dpi)
        {
            backing?.Dispose();
            backing = new CanvasRenderTarget(sender, sender.Size);
            backingSize = sender.Size;
            Native.FrameInvalidate(session.Handle);
        }
        bool updated;
        using (session.Enter()) updated = Native.FrameBegin(session.Handle) != 0;
        if (updated && Native.RenderFrame(session.Handle, out var next, focused ? 1 : 0) != 0)
        {
            DrawRows(next);
            frame = next;
            cursorText = Encoding.UTF8.GetString(new ReadOnlySpan<byte>(next.Text + next.CursorCell.Offset, next.CursorCell.Length));
        }

        var drawing = args.DrawingSession;
        var background = ColorOf(frame.Background);
        drawing.Clear(background);
        drawing.DrawImage(backing);
        float cx = frame.CursorX * cellWidth, cy = frame.CursorY * cellHeight;
        if (frame.CursorStyle >= 0 && (editor.Margin.Left != cx || editor.Margin.Top != cy))
            editor.Margin = new Thickness(cx, cy, 0, 0);
        if (preedit.Length > 0)
        {
            using var layout = new CanvasTextLayout(sender, preedit, formats[0], 0, 0);
            float width = (float)layout.LayoutBounds.Width;
            float x = Math.Min((float)editor.Margin.Left, (float)sender.Size.Width - width), y = (float)editor.Margin.Top;
            var foreground = ColorOf(frame.Foreground);
            drawing.FillRectangle(x, y, width, cellHeight, background);
            drawing.DrawTextLayout(layout, x, y, foreground);
            drawing.FillRectangle(x, y + cellHeight - 1, width, 1, foreground);
            drawing.FillRectangle(x + width, y, 2, cellHeight, ColorOf(frame.Cursor));
            return;
        }
        if (frame.CursorStyle < 0) return;
        var cursor = ColorOf(frame.Cursor);
        float cursorWidth = frame.CursorCell.Width * cellWidth;
        switch (frame.CursorStyle)
        {
            case 0: drawing.FillRectangle(cx, cy, 2, cellHeight, cursor); break;
            case 1:
                drawing.FillRectangle(cx, cy, cursorWidth, cellHeight, cursor);
                drawing.DrawText(cursorText, cx, cy, ColorOf(frame.CursorText), formats[frame.CursorCell.Flags & 3]);
                break;
            case 2: drawing.FillRectangle(cx, cy + cellHeight - 2, cursorWidth, 2, cursor); break;
            case 3: drawing.DrawRectangle(cx + .5f, cy + .5f, cursorWidth - 1, cellHeight - 1, cursor); break;
        }
    }

    private unsafe void DrawRows(in Native.Frame frame)
    {
        if (frame.RowCount == 0) return;
        using var drawing = backing!.CreateDrawingSession();
        drawing.Antialiasing = CanvasAntialiasing.Aliased;
        if (frame.Full != 0) drawing.Clear(ColorOf(frame.Background));
        var runs = new ReadOnlySpan<Native.Run>(frame.Runs, frame.RunCount);
        int index = 0;
        foreach (ushort y in new ReadOnlySpan<ushort>(frame.Rows, frame.RowCount))
        {
            float top = y * cellHeight;
            var bounds = new Rect(0, top, backingSize.Width, cellHeight);
            using var clip = drawing.CreateLayer(1, bounds);
            drawing.FillRectangle(bounds, ColorOf(frame.Background));
            for (; index < runs.Length && runs[index].Y == y; index++)
            {
                ref readonly var run = ref runs[index];
                float x = run.X * cellWidth, width = run.Width * cellWidth;
                if (run.Background != frame.Background)
                    drawing.FillRectangle(x, top, width, cellHeight, ColorOf(run.Background));
                var foreground = ColorOf(run.Foreground, (run.Flags & 4) == 0 ? (byte)255 : (byte)150);
                var text = new ReadOnlySpan<byte>(frame.Text + run.Offset, run.Length).TrimEnd((byte)' ');
                if (!text.IsEmpty)
                    drawing.DrawText(Encoding.UTF8.GetString(text), x, top, foreground, formats[run.Flags & 3]);
                if ((run.Flags & 0x700) != 0)
                    drawing.FillRectangle(x, top + cellHeight - 2, width, 1, foreground);
                if ((run.Flags & 64) != 0)
                    drawing.FillRectangle(x, top + cellHeight / 2, width, 1, foreground);
                if ((run.Flags & 128) != 0)
                    drawing.FillRectangle(x, top, width, 1, foreground);
            }
        }
    }

    public void Dispose()
    {
        if (session is null) return;
        session.Dispose();
        session = null;
        surface.Draw -= Draw;
        surface.RemoveFromVisualTree();
        backing?.Dispose();
        foreach (var format in formats) format?.Dispose();
        Input = null;
        TitleChanged = null;
        LinkRequested = null;
        Notification = null;
        Resized = null;
    }
}
