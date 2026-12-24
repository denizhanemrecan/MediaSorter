# MediaSorter

**Give it a folder, get an organised gallery.** MediaSorter is a desktop app for Windows, Linux and macOS (beta) that sorts photos and videos by the date they were taken, finds the people in them, sets duplicates aside and rescues damaged files. Everything runs on your computer; nothing is uploaded.

[![build](https://github.com/denizhanemrecan/MediaSorter/actions/workflows/build.yml/badge.svg)](https://github.com/denizhanemrecan/MediaSorter/actions/workflows/build.yml) [![release](https://img.shields.io/github/v/release/denizhanemrecan/MediaSorter)](https://github.com/denizhanemrecan/MediaSorter/releases) [![license](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

![The summary after checking a folder](docs/review.png)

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

Your originals are safe: sorting copies files by default, and every run can be undone. Nothing is deleted unless you choose to delete duplicates and confirm it.

## Features

| | |
|---|---|
| **Sort by date** | Uses the capture date in the file, then the file name, then the file's own dates. |
| **Choose the layout** | Pick a ready-made layout or build one from tokens such as `{Year}`, `{Month}`, `{Kind}` and `{City}`. |
| **City folders** | Adds a city folder under the month, like `09 September/Istanbul`, from the location saved in the photo or video. Districts go to their city. The city is looked up on your computer, offline. Files without a location stay in the month folder. Off until you turn it on. |
| **Name files by date** | Turns names like `IMG_0001.jpg` into `14 Jan 2016 11.52.jpg`, with or without the time and with your own text in front. Files without a reliable date keep their name. Off until you turn it on. |
| **Find duplicates** | Three lists: exact copies, the same content with different file info, and similar photos and videos, such as a video that shrank on its way through WhatsApp. A shortened video is not listed as a copy. Extras are set aside, or deleted for good if you confirm it, and you decide on the similar ones. For those it names the original when the camera data proves it strongly, and says so when it is not certain. Each copy says why its size differs: stronger compression, fewer pixels, a lower bit rate, a hidden video or just more file info. Covers every photo and video format the app detects, including animations and RAW. |
| **Find people** | Finds faces in photos and videos and puts the same person together. Name each person once, then see all their pictures or copy them to `People/<name>`. The groups are guesses, so you can join two or take wrong pictures out. Runs only when you start it. Faces and names stay on your computer, and one button deletes them all. |
| **Import from a card** | Connect a memory card and copy only what your gallery does not have yet. Every copy is checked and the card is never changed. Photos you removed after an earlier import stay away. |
| **Phone inbox** | Pick a folder your phone copies to. New files are moved from there into the gallery in the background, named by date and with screenshots and WhatsApp files kept apart if you like. Off until you turn it on. |
| **Set aside clutter** | Keeps screenshots, screen recordings, WhatsApp files and possibly blurry photos and videos out of the gallery, in their own folders. |
| **Spot damaged files** | Checks photos and videos to catch files that look fine but are cut off or corrupt inside. |
| **Fix wrong extensions** | Detects the real format from the content and corrects the name of the copy. |
| **Recover videos** | Rebuilds H.264 MP4 and MOV recordings that were cut off before they were finished, and saves the readable part of damaged MKV, WebM, AVI, WMV, FLV, MPEG and camcorder videos. |
| **Salvage photos** | Saves the intact part of a damaged JPEG, PNG, HEIC, AVIF, WebP, TIFF, GIF or BMP, and the built-in preview of a JPEG or RAW photo. |
| **Say why a file was skipped** | Files that can't be handled are listed in one place with the reason. You can send a report about them if you like: it holds the format, the reason and the app version, never names, folders, dates or places, and nothing is sent unless you submit it yourself. The offer can be turned off in Settings. |
| **Search in plain language** | Finds photos and videos from a description such as "sunset at the beach", fully offline (command line). Videos are found by one frame. |

### Formats

Photos: JPEG, PNG, GIF, WebP, BMP, TIFF, HEIC/HEIF, AVIF, JPEG XL and RAW (NEF, CR2, CR3, ARW, DNG, RAF, ORF, RW2, PEF and others). Videos: MP4, MOV, M4V, 3GP, MKV, WebM, AVI, WMV, FLV, MPEG, TS and MTS/M2TS.

An automated test checks dates, locations, previews, health, recovery and faces for every one of them. What a format can't do is shown when you point at a file in the app:

| Format | Limit |
|---|---|
| HEIC, AVIF, JPEG XL | Previews, look-alikes and faces need FFmpeg 7 or later for HEIC and a build with libjxl for JPEG XL; repairing AVIF needs one with libdav1d (the full Windows build has all of them) |
| RAW | Damage inside the raw picture data can't be noticed or repaired |
| JPEG XL | A damaged picture can't be repaired |
| BMP, GIF, MPEG | No field for a capture date or location |
| AVI, TS, MTS/M2TS | No field for a location |
| MPEG, TS, MTS/M2TS, FLV | A missing end can go unnoticed |
| BMP, AVI, MPEG | Small damage can go unnoticed |
| HEVC in MP4 and MOV | Can't be rebuilt when the index is missing |

## Install

Download the file for your system from [Releases](https://github.com/denizhanemrecan/MediaSorter/releases). No .NET install is needed. FFmpeg is needed for checking, recovery and finding people.

| System | Start | FFmpeg |
|---|---|---|
| **Windows** x64 | Unzip and open `app\MediaSorter.exe` | `winget install Gyan.FFmpeg` |
| **Linux** x64 | Unpack and run `./install.sh`, then open MediaSorter from the app menu (`--uninstall` removes it) | `sudo apt install ffmpeg` |
| **macOS** 12 or later (beta) | Unzip and move `MediaSorter.app` to Applications. It is not signed by Apple, so allow it once under System Settings › Privacy & Security | `brew install ffmpeg` |

To build from source on Windows with shortcuts, install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and run this in the project folder (`-Uninstall` removes it):

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1
```

## Command line

```
mediasorter plan       --source <dir> --target <dir>     preview, changes nothing
mediasorter run        --source <dir> --target <dir>     sort, add --move to move instead of copy,
                                                         --rename day to name files by date,
                                                         --cities for city folders under the month
mediasorter undo       --target <dir>                    reverse the last run
mediasorter duplicates <dir>                             list exact, same-content and similar files
mediasorter people     <dir>                             find faces and list the people
mediasorter people     --name 3 Ann | --copy Ann --target <dir> | --forget
mediasorter import     --from <dir> --target <dir>       copy only new files from a card or folder
mediasorter inbox      --inbox <dir> --target <dir>      sort an inbox folder once
mediasorter recover    <file or dir>                     rebuild videos, salvage photos
mediasorter inspect    <file>                            show type, date and health
mediasorter index      <dir>                             prepare a library for search
mediasorter search     <dir> "sunset at the beach"       find photos by description
mediasorter similar    <dir>                             find bursts and edited copies
```

Skipped files are always printed with their reason; add `--report` to also get a report you can submit yourself.

Run `mediasorter` without arguments for all options.

<details>
<summary>How recovery works</summary>

**Videos.** An MP4 or MOV without its `moov` index cannot be played. MediaSorter finds the H.264 frames in the raw data, works out the missing decoder settings using FFmpeg as a check, restores the AAC audio and writes a playable MP4. The original orientation is lost with the index, so portrait clips may need the Rotate option. HEVC and older codecs are reported but not rebuilt.

**Photos.** Data that is gone cannot be brought back. MediaSorter saves the largest intact embedded preview (`*_preview.jpg`) and the undamaged top part of the image (`*_partial.jpg`).

</details>

<details>
<summary>How search works</summary>

Run `tools/download-models.ps1` (`.sh` on Linux and macOS) once (about 150 MB). Photos are then indexed on your PC with a quantized CLIP ViT-B/32 model through ONNX Runtime, and only new or changed files are indexed again.

On a hand-labelled set of 206 images and 22 queries, the first result was correct for 20 queries (MRR 0.92, precision@5 0.74).

</details>

<details>
<summary>How finding people works</summary>

![The People screen with two generated faces](docs/people.png)

Faces are found with YuNet and compared with SFace, two small models from [OpenCV Zoo](https://github.com/opencv/opencv_zoo) that come with the app and run on the processor through ONNX Runtime. Videos are checked at 3 to 12 moments, depending on their length. Two faces in the same picture are never put together, and unchanged files are not looked at again.

Very small faces, faces seen from the side and faces lying sideways can be missed or end up in a group of their own. Brothers, sisters and childhood photos can be mixed up. Names, faces and groups are saved in one folder of your user account (`%LOCALAPPDATA%\MediaSorter\people` on Windows) and are never part of a report.

</details>

## Project structure

| Project | Purpose |
|---|---|
| `MediaSorter.Core` | Detection, dates, planning, duplicates, people, import, inbox, search and recovery |
| `MediaSorter.App` | Desktop app for all three systems, built with Avalonia |
| `MediaSorter.Cli` | Command line tool |
| `MediaSorter.Core.Tests` | Tests for sorting, dates, undo, duplicates, people, import and the inbox |
| `MediaSorter.App.Tests` | Tests that use the real interface without a screen |

Build with `dotnet build -c Release` and test with `dotnet test`. `packaging/package.sh linux-x64 1.0.0` builds the Linux package; `osx-arm64` and `osx-x64` build the macOS ones on a Mac. Every push is built, tested and started on all three systems.

## License

[MIT](LICENSE). Icons, face models and the city list: [third-party notices](THIRD-PARTY-NOTICES.md).
