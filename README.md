# ShortDeck

A frameless Windows desktop widget for pinning files and folders. Rounded corners and the shadow are drawn with per-pixel transparency, so the card sits directly on the desktop.

![ShortDeck on the desktop](docs/preview.png)

![A file pinned on the widget](docs/file.png)

## Download

The [latest release](https://github.com/dnrjke/ShortDeck/releases/latest) has `ShortDeck.exe`. Open that file. It does not need Node.js or a .NET install.

Windows 10 or later is enough. Current Windows already includes the WebView2 runtime through Microsoft Edge. If it is missing, the program installs it.

## Features

- Drag the card across monitors. The point under the cursor stays put when the display scale changes.
- Right-click for edit mode, a dark theme, opacity, background-only opacity, English or Korean, starting with Windows, and close.
- The widget stays in the notification area instead of on the taskbar.
- Add files and folders, reorder rows, and open them the same way File Explorer does. Renaming changes only the label on the widget. The file or folder on disk keeps its name, and opening still uses the original path.
- The window position and options come back the next time the widget opens.
- Click anywhere outside an open menu to close it.

## Requirements for a source build

- Windows 10 or later
- [Node.js](https://nodejs.org/)
- [.NET 9 SDK](https://dotnet.microsoft.com/download)
- Microsoft Edge WebView2 Runtime, which current versions of Edge already include

## Build from source

Double-click `start.bat` in the project folder.

The script installs dependencies when they are missing, builds the page, starts a local server, and publishes the native window host on first launch. Leave the console window open. Closing it stops the widget.

## License

Released under the [MIT License](LICENSE).
