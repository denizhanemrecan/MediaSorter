Bring in photos from a memory card, name files by date, and find duplicate videos too. Every feature now covers every photo and video format the app detects.

| System | Download |
| --- | --- |
| Windows 10 and 11, x64 | `win-x64.zip` |
| Linux x64 | `linux-x64.tar.gz` |
| macOS 12 or later, Apple silicon (beta) | `osx-arm64.zip` |
| macOS 12 or later, Intel (beta) | `osx-x64.zip` |

## New

- **Import from a card:** connect a memory card and copy only what your gallery does not have yet. Every copy is checked and the card is never changed.
- **Names by date:** turns names like `IMG_0001.jpg` into `14 Jan 2016 11.52.jpg`, with or without the time and with your own text in front. Off until you turn it on.
- **Duplicates, videos too:** finds look-alike videos, such as one that shrank on its way through WhatsApp. A clearly shortened video is not listed as a copy.
- **Which one is the original:** look-alikes name the original when the camera data proves it strongly, and say so when it is not certain.
- **Why sizes differ:** each copy says whether it has stronger compression, fewer pixels, a lower bit rate or just more file info.
- **Delete duplicates for good:** extras are still set aside by default. Permanent deletion asks first, cannot be undone, and checks the kept copy right before deleting.
- **Reasons for skipped files:** files that can't be handled are listed in one place with the reason. You can open a report on GitHub if you like. It holds no names, folders, dates or places, and nothing is sent unless you submit it. The offer can be turned off in Settings.

## Fixed

- Olympus ORF, Panasonic RW2 and JPEG XL files were not recognised, and some AVIF files were taken for HEIC.
- Capture dates were not read from MKV, WebM, AVI, WMV, FLV and MTS/M2TS videos or from AVIF photos.
- Cut-off HEIC, AVIF, WebP, GIF, BMP, TIFF, RAW, AVI, MKV and WMV files could pass as healthy.
- Recovery only worked on JPEG, MP4 and MOV. It now saves what is readable from the other formats, within the limits listed in the README.
- The search for same-content and similar files skipped videos, animated GIFs and RAW photos.
- Videos and RAW photos had no preview, and screen recordings and blurry videos were not set aside.
- Phone inbox could not name files by date or keep screenshots and WhatsApp files apart.
- A file that was open in another program was reported as damaged.
- FFmpeg 6.1 could hang on JPEG XL photos.

## Tried only with generated files

- RAW photos (NEF, CR2, CR3, ARW, ORF, RW2, RAF and others), AVIF, JPEG XL and MTS/M2TS were tested with files made for the tests, not with files from real cameras.
- Card import was tested with a simulated card, not a real one. Phones connected by USB are not supported yet.
- The macOS version is built, tested and started automatically, but has not been used on a personal Mac yet.

Comparing HEIC photos needs FFmpeg 7 or later. If something looks wrong with your files, please open an issue.
