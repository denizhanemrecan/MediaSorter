# MediaSorter

**Give it a folder, get an organised gallery.** MediaSorter is a Windows app that sorts photos and videos by the date they were taken, sets duplicates aside and rescues damaged files. Everything runs on your PC; nothing is uploaded.

[![build](https://github.com/denizhanemrecan/MediaSorter/actions/workflows/build.yml/badge.svg)](https://github.com/denizhanemrecan/MediaSorter/actions/workflows/build.yml) [![release](https://img.shields.io/github/v/release/denizhanemrecan/MediaSorter)](https://github.com/denizhanemrecan/MediaSorter/releases) [![license](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

## How it works

1. Drop your photo and video folders on the window.
2. MediaSorter checks every file and shows a short summary.
3. Press the button. Healthy files go to `Gallery`, damaged ones to `Broken`.

```
Gallery/
  2020/
    Photos/
      09 September/
    Videos/
      09 September/
Set aside/
  Screenshots/
  WhatsApp/
  Maybe blurry/
Broken/
Recovered/
```

Your originals are safe: sorting copies files by default, nothing is deleted, and every run can be undone.

## Features

| | |
|---|---|
| **Sort by date** | Uses the capture date in the file, then the file name, then the file's own dates. |
| **Choose the layout** | Pick a ready-made layout or build one from tokens such as `{Year}`, `{Month}` and `{Kind}`. |
| **Find duplicates** | Three lists: exact copies, the same picture with different file info, and similar photos. Extras are set aside, and you decide on the similar ones. |
| **Phone inbox** | Pick a folder your phone copies to. New files are moved from there into the gallery in the background. Off until you turn it on. |
| **Set aside clutter** | Keeps screenshots, WhatsApp images and possibly blurry photos out of the gallery, in their own folders. |
| **Spot damaged files** | Opens every photo to catch files that look fine but are corrupt inside. |
| **Fix wrong extensions** | Detects the real format from the content and corrects the name of the copy. |
| **Recover videos** | Rebuilds H.264 MP4 and MOV recordings that were cut off before they were finished. |
| **Salvage photos** | Saves the intact part and the embedded preview of a damaged JPEG. |
| **Search in plain language** | Finds photos from a description such as "sunset at the beach", fully offline (command line). |

## Install

Download the latest Windows x64 build from [Releases](https://github.com/denizhanemrecan/MediaSorter/releases). No .NET install is needed. FFmpeg is needed for checking and recovery:

```powershell
winget install Gyan.FFmpeg
```

To build from source with shortcuts, install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and run this in the project folder (`-Uninstall` removes it):

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

## Command line

```
mediasorter plan       --source <dir> --target <dir>     preview, changes nothing
mediasorter run        --source <dir> --target <dir>     sort, add --move to move instead of copy
mediasorter undo       --target <dir>                    reverse the last run
mediasorter duplicates <dir>                             list exact, same-picture and similar files
mediasorter inbox      --inbox <dir> --target <dir>      sort an inbox folder once
mediasorter recover    <file or dir>                     rebuild videos, salvage photos
mediasorter inspect    <file>                            show type, date and health
mediasorter index      <dir>                             prepare a library for search
mediasorter search     <dir> "sunset at the beach"       find photos by description
mediasorter similar    <dir>                             find bursts and edited copies
```

Run `mediasorter` without arguments for all options.

<details>
<summary>How recovery works</summary>

**Videos.** An MP4 or MOV without its `moov` index cannot be played. MediaSorter finds the H.264 frames in the raw data, works out the missing decoder settings using FFmpeg as a check, restores the AAC audio and writes a playable MP4. The original orientation is lost with the index, so portrait clips may need the Rotate option. HEVC and older codecs are reported but not rebuilt.

**Photos.** Data that is gone cannot be brought back. MediaSorter saves the largest intact embedded preview (`*_preview.jpg`) and the undamaged top part of the image (`*_partial.jpg`).

</details>

<details>
<summary>How search works</summary>

Run `tools/download-models.ps1` once (about 150 MB). Photos are then indexed on your PC with a quantized CLIP ViT-B/32 model through ONNX Runtime, and only new or changed files are indexed again.

On a hand-labelled set of 206 images and 22 queries, the first result was correct for 20 queries (MRR 0.92, precision@5 0.74).

</details>

## Project structure

| Project | Purpose |
|---|---|
| `MediaSorter.Core` | Detection, dates, planning, duplicates, inbox, search and recovery |
| `MediaSorter.App` | WPF desktop app |
| `MediaSorter.Cli` | Command line tool |
| `MediaSorter.Core.Tests` | Tests for sorting, dates, undo, duplicates and the inbox |

Build with `dotnet build -c Release` and test with `dotnet test`. Core, the command line tool and the tests also run on Linux and macOS in CI; the app itself is Windows only for now.

## License

[MIT](LICENSE)
