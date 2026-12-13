using System.Globalization;
using Windows.UI;

namespace SagerNet.Ghostty;

public sealed class TerminalTheme
{
    internal readonly uint[] Colors;
    public string Name { get; }
    public Color Foreground => TerminalView.ColorOf(Colors[0]);
    public Color Background => TerminalView.ColorOf(Colors[1]);
    public bool IsDark => (299 * Background.R + 587 * Background.G + 114 * Background.B) < 128000;

    private TerminalTheme(string name, uint[] colors) => (Name, Colors) = (name, colors);

    public static IReadOnlyDictionary<string, TerminalTheme> Catalog { get; } = LoadCatalog();

    private static Dictionary<string, TerminalTheme> LoadCatalog()
    {
        var themes = new Dictionary<string, TerminalTheme>();
        using var reader = new StreamReader(typeof(TerminalTheme).Assembly.GetManifestResourceStream("Themes.txt")!);
        while (reader.ReadLine() is { } line)
        {
            int separator = line.IndexOf('\t');
            string name = line[..separator];
            var colors = line[(separator + 1)..].Split(' ').Select(value => Convert.ToUInt32(value, 16)).ToArray();
            themes.Add(name, new TerminalTheme(name, colors));
        }
        return themes;
    }

    public TerminalTheme WithOverrides(string config)
    {
        var colors = (uint[])Colors.Clone();
        foreach (string line in config.Split('\n'))
        {
            int equals = line.IndexOf('=');
            if (equals < 0) continue;
            string value = line[(equals + 1)..].Trim();
            int index = line[..equals].Trim() switch
            {
                "foreground" => 0,
                "background" => 1,
                "cursor-color" => 18,
                "cursor-text" => 19,
                "selection-background" => 20,
                "selection-foreground" => 21,
                "palette" => PaletteIndex(ref value),
                _ => -1,
            };
            if (index < 0) continue;
            value = value.TrimStart('#');
            if (value.Length != 6 || !uint.TryParse(value, NumberStyles.HexNumber, null, out uint rgb))
                throw new FormatException($"Invalid terminal color in “{line.Trim()}”. Use #RRGGBB.");
            colors[index] = rgb;
        }
        return new TerminalTheme(Name, colors);
    }

    private static int PaletteIndex(ref string value)
    {
        int equals = value.IndexOf('=');
        if (equals <= 0 || !int.TryParse(value[..equals], out int slot) || slot is < 0 or > 15)
            throw new FormatException("Use palette = N=#RRGGBB with N from 0 to 15.");
        value = value[(equals + 1)..].Trim();
        return slot + 2;
    }
}
