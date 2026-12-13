using System.Text;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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

    private nint session;
    private float cellWidth = 9;
    private float cellHeight = 20;
    private int pixelWidth = 9;
    private int pixelHeight = 20;
    private bool focused;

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

        session = Native.Create((ushort)Columns, (ushort)Rows, pixelWidth, pixelHeight);
        if (session == 0) throw new InvalidOperationException("Could not create the Ghostty terminal.");
        SetTheme();
        ActualThemeChanged += (_, _) => SetTheme();
        Loaded += (_, _) => Resize();
        surface.CreateResources += (_, _) => MeasureFont();
        surface.SizeChanged += (_, _) => Resize();
        surface.Draw += Draw;
        RegisterPropertyChangedCallback(FontFamilyProperty, (_, _) => MeasureFont());
        RegisterPropertyChangedCallback(FontSizeProperty, (_, _) => MeasureFont());
        ConnectInput();
    }

    private unsafe void SetTheme()
    {
        if (session == 0) return;
        bool dark = ActualTheme == ElementTheme.Dark;
        uint[] colors = (dark ? darkTheme : lightTheme).Colors;
        fixed (uint* palette = colors) Native.Theme(session, dark ? 1 : 0, palette);
        surface.ClearColor = ColorOf(colors[1]);
        surface.Invalidate();
    }

    private void MeasureFont()
    {
        if (session == 0 || !surface.ReadyToDraw) return;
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
        using var layout = new CanvasTextLayout(surface, "M", formats[0], 0, 0);
        cellWidth = (float)layout.LayoutBounds.Width;
        cellHeight = (float)Math.Ceiling(layout.LayoutBounds.Height);
        Resize();
        surface.Invalidate();
    }

    private void Resize()
    {
        if (session == 0 || surface.ActualWidth < cellWidth || surface.ActualHeight < cellHeight) return;
        int columns = Math.Clamp((int)(surface.ActualWidth / cellWidth), 1, ushort.MaxValue);
        int rows = Math.Clamp((int)(surface.ActualHeight / cellHeight), 1, ushort.MaxValue);
        double scale = XamlRoot?.RasterizationScale ?? 1;
        int width = Math.Max(1, (int)Math.Round(cellWidth * scale));
        int height = Math.Max(1, (int)Math.Round(cellHeight * scale));
        bool changed = columns != Columns || rows != Rows;
        if (!changed && width == pixelWidth && height == pixelHeight) return;
        if (Native.Resize(session, (ushort)columns, (ushort)rows, width, height) == 0)
            throw new InvalidOperationException("Could not resize the Ghostty terminal.");
        Columns = columns;
        Rows = rows;
        pixelWidth = width;
        pixelHeight = height;
        surface.Invalidate();
        Resized?.Invoke(columns, rows);
        Flush();
    }

    public void Write(byte[] data)
    {
        if (!dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => Write(data));
            return;
        }
        if (session == 0) return;
        unsafe
        {
            fixed (byte* ptr = data) Native.Write(session, ptr, (nuint)data.Length);
        }
        surface.Invalidate();
        int events = Native.Events(session, out var title, out var heading, out var body);
        if (events != 0)
        {
            string newTitle = (events & 1) == 0 ? "" : title.ToString();
            string notificationTitle = (events & 2) == 0 ? "" : heading.ToString();
            string notificationBody = (events & 2) == 0 ? "" : body.ToString();
            if ((events & 1) != 0) TitleChanged?.Invoke(newTitle);
            if ((events & 2) != 0) Notification?.Invoke(notificationTitle, notificationBody);
        }
        Flush();
    }

    private unsafe void Flush(bool typing = false)
    {
        if (session == 0) return;
        nuint length = Native.Output(session, out byte* data);
        if (length == 0) return;
        var bytes = new ReadOnlySpan<byte>(data, checked((int)length)).ToArray();
        if (typing)
        {
            Native.Scroll(session, 0);
            surface.Invalidate();
        }
        Input?.Invoke(bytes);
    }

    internal static Color ColorOf(uint rgb, byte alpha = 255) =>
        Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private unsafe void Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (session == 0) return;
        if (formats[0] is null) MeasureFont();
        if (Native.Render(session, out var frame, focused ? 1 : 0) == 0) return;
        var drawing = args.DrawingSession;
        drawing.Clear(ColorOf(frame.Background));
        foreach (ref readonly var run in new ReadOnlySpan<Native.Run>(frame.Runs, frame.Count))
        {
            float x = run.X * cellWidth, y = run.Y * cellHeight, width = run.Width * cellWidth;
            if (run.Background != frame.Background)
                drawing.FillRectangle(x, y, width, cellHeight, ColorOf(run.Background));
            var foreground = ColorOf(run.Foreground, (run.Flags & 4) == 0 ? (byte)255 : (byte)150);
            var text = new ReadOnlySpan<byte>(frame.Text + run.Offset, run.Length).TrimEnd((byte)' ');
            if (!text.IsEmpty)
                drawing.DrawText(Encoding.UTF8.GetString(text), x, y, foreground, formats[run.Flags & 3]);
            if ((run.Flags & 0x700) != 0)
                drawing.FillRectangle(x, y + cellHeight - 2, width, 1, foreground);
            if ((run.Flags & 64) != 0)
                drawing.FillRectangle(x, y + cellHeight / 2, width, 1, foreground);
            if ((run.Flags & 128) != 0)
                drawing.FillRectangle(x, y, width, 1, foreground);
        }

        if (frame.CursorStyle < 0) return;
        float cx = frame.CursorX * cellWidth, cy = frame.CursorY * cellHeight;
        var cursor = ColorOf(frame.Cursor);
        switch (frame.CursorStyle)
        {
            case 0: drawing.FillRectangle(cx, cy, 2, cellHeight, cursor); break;
            case 2: drawing.FillRectangle(cx, cy + cellHeight - 2, cellWidth, 2, cursor); break;
            case 3: drawing.DrawRectangle(cx + .5f, cy + .5f, cellWidth - 1, cellHeight - 1, cursor); break;
        }
        editor.Margin = new Thickness(cx, cy, 0, 0);
    }

    public void Dispose()
    {
        if (session == 0) return;
        Native.Free(session);
        session = 0;
        surface.Draw -= Draw;
        surface.RemoveFromVisualTree();
        foreach (var format in formats) format?.Dispose();
        Input = null;
        TitleChanged = null;
        LinkRequested = null;
        Notification = null;
        Resized = null;
    }
}
