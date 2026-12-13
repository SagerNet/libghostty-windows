# libghostty-windows

A WinUI 3 terminal control for [libghostty-vt](https://github.com/ghostty-org/ghostty) on Windows x64 and ARM64.

## Installation

Add the package source alongside nuget.org in your NuGet.Config.

```xml
<configuration>
  <packageSources>
    <add key="libghostty-windows" value="https://raw.githubusercontent.com/SagerNet/libghostty-windows/nuget/index.json" />
  </packageSources>
</configuration>
```

Add the package to a .NET 10 WinUI 3 project targeting Windows SDK 10.0.22621 or later.

```xml
<PackageReference Include="SagerNet.Libghostty.WinUI" Version="0.1.0-alpha.2" />
```

The [release package](https://github.com/SagerNet/libghostty-windows/releases) includes both native libraries.

## Usage

Connect the view to a byte stream supplied by your application.

```csharp
using SagerNet.Ghostty;

var terminal = new TerminalView();
terminal.Input += bytes => session.Write(bytes);
terminal.Resized += (columns, rows) => session.Resize(columns, rows);
session.Output += terminal.Write;
```

Use `Columns` and `Rows` for the initial size. Call `Write` from any thread. The view raises events on the UI thread. Detach the session and call `Dispose` on that thread when closing the view.

The default themes are Alabaster and Afterglow. Assign `LightTheme` and `DarkTheme` from `TerminalTheme.Catalog` or customize a theme with `WithOverrides`. It reads Ghostty foreground, background, cursor, selection and ANSI palette settings. The color catalog is derived from [iTerm2-Color-Schemes](https://github.com/mbadolato/iTerm2-Color-Schemes/tree/8c84dd1a859f36ec8601b082bd97b4ec888f0f4d/ghostty).

## Build

Run `dotnet pack -c Release` with the .NET 10 or 11 SDK and Zig 0.17.1. Zig is only required when building the package.

## License

Ghostty and the color schemes are distributed under their respective MIT licenses. See [Ghostty-LICENSE.txt](Ghostty-LICENSE.txt) and [Themes-LICENSE.txt](Themes-LICENSE.txt).

```
Copyright (C) 2026 by nekohasekai <contact-sagernet@sekai.icu>

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License
along with this program. If not, see <http://www.gnu.org/licenses/>.
```
