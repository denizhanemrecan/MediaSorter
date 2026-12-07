# MediaSorter

[![build](https://github.com/denizhanemrecan/MediaSorter/actions/workflows/build.yml/badge.svg)](https://github.com/denizhanemrecan/MediaSorter/actions/workflows/build.yml)

Windows tool that sorts photo and video archives by capture date, detects broken files and rebuilds
interrupted / carved MP4 and MOV recordings.

```
Gallery/
  2008/
    Photos/
      03 March/
      05 May/
    Videos/
      03 March/
Broken/
  Photos/
  Videos/
Recovered/
```

## Features

- **Real format detection** by magic bytes (JPEG, PNG, GIF, WebP, HEIC, AVIF, TIFF/RAW, MP4, MOV, 3GP, AVI, MKV, WMV, MPEG-PS/TS, FLV).
  Mismatched extensions are fixed on copy.
- **Date resolution**, first match wins: EXIF / QuickTime / MP4 metadata, then file name patterns
  (`IMG_20170211_155100`, `VID-20170211-WA0001`, `11_February_2017_15.51`, Turkish month names), then last-modified time.
- **Configurable layout** with tokens: `{Year}` `{Month}` `{MonthNum}` `{MonthName}` `{Day}` `{Kind}` `{Source}` `{Format}`.
  `{Source}` expands to `Taken` or `Modified` depending on whether a capture date was found.
- **Health checks**: truncated JPEG/PNG, ISO-BMFF atoms that run past end of file, missing `moov`, and (on by default)
  a full ffmpeg decode of every photo. The decode pass matters for carved files whose markers are intact but whose
  image data belongs to other files; structure checks alone pass those. Optional ffprobe verify for videos.
- **Duplicate detection** (size, then SHA-256) against both the run and what is already in the target.
- **Copy by default**, move optional. Every run writes a journal to `.mediasorter/` and can be undone.
- **Video recovery** for H.264 MP4/MOV files without a `moov` atom:
  - walks length-prefixed NAL units through `mdat`, resyncing over interleaved audio chunks,
  - infers slice-header syntax (frame_num / POC width, entropy coder, deblocking control) from the first GOP,
    rejecting candidates that break frame_num continuity or yield an illegal CABAC initial offset,
  - brute-forces profile / transform 8x8 / init QP / resolution using ffmpeg as a decode oracle,
  - decodes interleaved raw AAC by wrapping each chunk in Matroska and letting libavcodec walk the frames,
  - estimates frame rate from keyframe interval and audio length, then muxes a playable MP4.
    Orientation lived in the lost `moov`, so portrait clips need `--rotate 90` (or the Rotate option in the app).

  Verified on a Samsung 4K30 recording and an iPhone 1080p30 recording, both carved without `moov`.

  HEVC and legacy codecs (Sorenson, MPEG-4 Part 2) are reported but not rebuilt.
- **Photo salvage** for damaged JPEGs (the missing data is gone, so this saves what is left):
  - the largest intact embedded preview from the EXIF/APPn segments (`*_preview.jpg`, typically 160x120 to 570x375),
  - the intact top region of the main image (`*_partial.jpg`), cut at the first MCU row where decoded luma shows a
    discontinuity far above local texture, or where the decoder's flat fill begins.
  Both honour EXIF orientation.

## Requirements

- .NET 8 SDK (build) / runtime (run)
- ffmpeg + ffprobe for deep verify and recovery: `winget install Gyan.FFmpeg`.
  Looked up next to the exe, on `PATH` and in the WinGet package folder.

## Download

Prebuilt Windows x64 builds (no .NET install needed) are on the [Releases](https://github.com/denizhanemrecan/MediaSorter/releases) page: `app/MediaSorter.exe` is the desktop app, `cli/mediasorter.exe` the command line. For semantic search, run `tools/download-models.ps1` once from the extracted folder. ffmpeg is still required for deep verify and recovery.

## Build

```
dotnet build -c Release
dotnet publish src/MediaSorter.App -c Release -r win-x64 --self-contained false -o publish
```

## CLI

```
mediasorter inspect <file>...
mediasorter plan    --source D:\Phone --source E:\Old --target F:\Photos [--template "{Source}/{Year}/{Kind}/{Month}"]
mediasorter run     --source D:\Phone --target F:\Photos [--move]
mediasorter undo    --target F:\Photos
mediasorter recover D:\Photos\Broken [--out-dir D:\Photos\Recovered]      # photos and videos, healthy files skipped
mediasorter recover broken.mp4 [--fps 30] [--size 1920x1080] [--rotate 90]
```

## Semantic search (local AI)

MediaSorter can index a photo library with [CLIP](https://openai.com/research/clip) and search it in plain language.
Everything runs offline: the ONNX models run on your machine and no photo leaves it.

```
pwsh tools/download-models.ps1                          # one-time, ~150 MB
mediasorter index   D:\Gallery                          # incremental; re-run after adding photos
mediasorter search  D:\Gallery "sunset at the beach"
mediasorter search  D:\Gallery --like D:\Gallery\2019\Photos\IMG_0042.jpg
mediasorter similar D:\Gallery --threshold 0.95         # bursts, re-saves, edited copies
```

How it works:

- **Decode** — ffmpeg decodes every format the sorter understands (JPEG, PNG, HEIC, WebP...) and does CLIP's
  resize + center crop, so untrusted files never reach an in-process image parser.
- **Embed** — quantized CLIP ViT-B/32 vision and text encoders through ONNX Runtime; a C# port of CLIP's BPE
  tokenizer for queries. Vectors are L2-normalized, so cosine similarity is a dot product.
- **Index** — a compact binary file in `.mediasorter/clip-index.bin`, keyed by path, size and modified time, so only
  new or changed photos are re-encoded.
- **Search** — SIMD dot products (`TensorPrimitives`) over the whole index; near-duplicate detection compares all
  pairs in parallel.
- **Evaluation** — `tools/eval/eval_search.py` reports recall@k, precision@k and MRR against a hand-labelled query set.

### Search quality

Measured with `tools/eval/eval_search.py` on 206 personal phone wallpapers (landscapes, cities, anime, games, abstract art), 22 queries such as "city at night", "a skull", "minimalist wallpaper". Relevance was labelled by hand on each query's top 20 results.

| Metric | Value |
|---|---|
| Precision@1 | 0.86 |
| Precision@5 | 0.74 |
| MRR | 0.92 |

20 of 22 queries put a correct photo first. The weakest were abstract or stylistic ones: "minimalist wallpaper" (first correct hit at rank 5), "abstract colorful pattern" and "clouds in the sky" (rank 2). Recall is not reported: labels come from the retrieved top 20, so photos the search never returned were never judged.

## License

MIT
