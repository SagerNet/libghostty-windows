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
        public byte* Text;
        public int Count;
        public uint Background, Cursor;
        public int CursorX, CursorY, CursorStyle;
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

    [LibraryImport(Library, EntryPoint = "terminal_link")]
    internal static partial nuint Link(nint terminal, ushort x, ushort y, byte* bytes, nuint capacity);

    [LibraryImport(Library, EntryPoint = "terminal_has_selection")]
    internal static partial int HasSelection(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_clear_selection")]
    internal static partial void ClearSelection(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_new")]
    internal static partial nint Create(ushort columns, ushort rows, int width, int height);

    [LibraryImport(Library, EntryPoint = "terminal_free")]
    internal static partial void Free(nint terminal);

    [LibraryImport(Library, EntryPoint = "terminal_resize")]
    internal static partial int Resize(nint terminal, ushort columns, ushort rows, int width, int height);

    [LibraryImport(Library, EntryPoint = "terminal_theme")]
    internal static partial void Theme(nint terminal, int dark, uint* palette);

    [LibraryImport(Library, EntryPoint = "terminal_render")]
    internal static partial int Render(nint terminal, out Frame frame, int focused);

    [LibraryImport(Library, EntryPoint = "terminal_write")]
    internal static partial void Write(nint terminal, byte* data, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_output")]
    internal static partial nuint Output(nint terminal, out byte* data);

    [LibraryImport(Library, EntryPoint = "terminal_scroll")]
    internal static partial void Scroll(nint terminal, int lines);

    [LibraryImport(Library, EntryPoint = "terminal_select")]
    internal static partial void Select(nint terminal, ushort column, ushort row, int start);

    [LibraryImport(Library, EntryPoint = "terminal_copy")]
    internal static partial nuint Copy(nint terminal, out byte* data);

    [LibraryImport(Library, EntryPoint = "terminal_copy_free")]
    internal static partial void CopyFree(byte* data, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_paste")]
    internal static partial int Paste(nint terminal, byte* text, nuint length, int confirmed);

    [LibraryImport(Library, EntryPoint = "terminal_focus")]
    internal static partial void Focus(nint terminal, int focused);

    [LibraryImport(Library, EntryPoint = "terminal_key")]
    internal static partial int Key(nint terminal, int key, int mods, int action, byte* text, nuint length);

    [LibraryImport(Library, EntryPoint = "terminal_mouse")]
    internal static partial int Mouse(nint terminal, int action, int button, int mods, float x, float y);
}
