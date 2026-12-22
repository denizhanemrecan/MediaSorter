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
- Every skipped file is listed with the reason, and you can report it if you like. A report holds no names, folders, dates or places and is only sent when you submit it. The offer can be turned off in Settings
- Thumbnails for formats such as HEIC and TIFF when ffmpeg is installed

Fixed since 1.2.0, every feature now covers every format:

- Recording dates of MKV, WebM, AVI, WMV, FLV and camcorder videos, and capture dates of AVIF photos, were ignored
- ORF, RW2 and JPEG XL photos were not recognised, and some AVIF photos were taken for HEIC
- Cut-off HEIC, AVIF, WebP, GIF, BMP, TIFF, RAW, AVI, MKV and WMV files could pass as healthy
- Recovery only worked for JPEG, MP4 and MOV
- Videos and RAW photos had no preview, and screen recordings and blurry videos were not set aside
- A file in use by another program was treated as damaged
- Phone inbox could not name files by date or keep screenshots and WhatsApp files apart
- Cards from camcorders without a DCIM folder were not found

The macOS version is built and started automatically for every change, but it has not been used on a personal Mac yet. Please report anything that looks wrong.

## Next version

Fixed:

- Duplicates skipped videos, animations and RAW files when it looked for the same content and for look-alikes. Every photo and video format the app detects is now compared
- Panasonic RW2 and Olympus ORF photos were not recognised
- HEIC, AVIF, TIFF, GIF, BMP and RAW files, and videos, now say why their size differs and which one looks like the original
- Files whose picture can't be compared are counted in the result instead of being left out silently

New:

- Look-alike videos: finds the same video saved again smaller, with another codec or in another container. A shortened video is not listed as a copy, and one that is only a moment shorter is never suggested as the one to keep
