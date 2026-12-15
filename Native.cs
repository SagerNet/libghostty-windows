using System.Runtime.InteropServices;

namespace SagerNet.Ghostty;

internal static unsafe partial class Native
{
    private const string Library = "ghostty-windows";

    [StructLayout(LayoutKind.Sequential)]
    internal struct Run
    {
        public uint Foreground, Background;
        public int Offset, Length;
        public ushort X, Y, Width, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Frame
    {
        public Run* Runs;
        public ushort* Rows;
        public byte* Text;
        public int RunCount, RowCount;
        public uint Background, Foreground, Cursor, CursorText;
        public int CursorX, CursorY, CursorStyle, Full;
        public Run CursorCell;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Text
    {
        private readonly byte* data;
        private readonly nuint length;
        public override string ToString() => length == 0 ? "" : System.Text.Encoding.UTF8.GetString(data, checked((int)length));
    }

    [LibraryImport(Library, EntryPoint = "terminal_events")]
    internal static partial int Events(nint terminal, out Text title, out Text heading, out Text body);

    [LibraryImport(Library, EntryPoint = "terminal_new")]
    internal static partial nint Create(ushort columns, ushort rows, int width, int height);

    [LibraryImport(Library, EntryPoint = "terminal_free")]
    internal static partial void Free(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_resize")]
    internal static partial int Resize(nint terminal, ushort columns, ushort rows, int width, int height);

    [LibraryImport(Library, EntryPoint = "terminal_theme")]
    internal static partial void Theme(nint terminal, int dark, uint* palette);

    [LibraryImport(Library, EntryPoint = "terminal_write")]
    internal static partial void Write(nint terminal, byte* data, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_output")]
    internal static partial nuint Output(nint terminal, out byte* data);

    [LibraryImport(Library, EntryPoint = "terminal_focus")]
    internal static partial void Focus(nint terminal, int focused);

    [LibraryImport(Library, EntryPoint = "terminal_scroll")]
    internal static partial void Scroll(nint terminal, int lines);

    [LibraryImport(Library, EntryPoint = "terminal_paste_is_safe")]
    internal static partial int PasteIsSafe(byte* text, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_paste")]
    internal static partial void Paste(nint terminal, byte* text, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_key")]
    internal static partial int Key(nint terminal, int key, int scanCode, int extended, int mods, int action, byte* text, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_mouse")]
    internal static partial int Mouse(nint terminal, int action, int button, int mods, float x, float y);

    [LibraryImport(Library, EntryPoint = "terminal_select_press")]
    internal static partial void SelectPress(nint terminal, float x, float y);

    [LibraryImport(Library, EntryPoint = "terminal_select_drag")]
    internal static partial void SelectDrag(nint terminal, float x, float y);

    [LibraryImport(Library, EntryPoint = "terminal_select_release")]
    internal static partial void SelectRelease(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_has_selection")]
    internal static partial int HasSelection(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_copy")]
    internal static partial nuint Copy(nint terminal, out byte* data);

    [LibraryImport(Library, EntryPoint = "terminal_link")]
    internal static partial nuint Link(nint terminal, float x, float y, out byte* data, out int hyperlink);

    [LibraryImport(Library, EntryPoint = "terminal_text_free")]
    internal static partial void TextFree(byte* data, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_frame_begin")]
    internal static partial int FrameBegin(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_frame_invalidate")]
    internal static partial void FrameInvalidate(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_frame")]
    internal static partial int RenderFrame(nint terminal, out Frame frame, int focused);
}
