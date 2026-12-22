MediaSorter now runs on Windows, Linux and macOS with the same features and the same single screen.

| System | Download |
| --- | --- |
| Windows 10 and 11, x64 | `win-x64.zip` |
| Linux x64 | `linux-x64.tar.gz` |
| macOS 12 or later, Apple silicon (beta) | `osx-arm64.zip` |
| macOS 12 or later, Intel (beta) | `osx-x64.zip` |

New since 1.1.1:

- Linux package with an app menu entry: unpack it and run `./install.sh`
- macOS beta: move `MediaSorter.app` to Applications. It is not signed by Apple, so allow it once under System Settings › Privacy & Security
- Phone inbox also runs in the background on Linux and macOS
- Thumbnails for formats such as HEIC and TIFF when ffmpeg is installed

The macOS version is built and started automatically for every change, but it has not been used on a personal Mac yet. Please report anything that looks wrong.
