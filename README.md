# PNGCrushCS

[![License](https://img.shields.io/github/license/Hawkynt/PNGCrushCS)](https://github.com/Hawkynt/PNGCrushCS/blob/main/LICENSE)
[![Language](https://img.shields.io/github/languages/top/Hawkynt/PNGCrushCS?color=8957D5)](https://github.com/Hawkynt/PNGCrushCS)
[![CI](https://github.com/Hawkynt/PNGCrushCS/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Hawkynt/PNGCrushCS/actions/workflows/ci.yml)
![Last Commit](https://img.shields.io/github/last-commit/Hawkynt/PNGCrushCS?branch=main)
![Activity](https://img.shields.io/github/commit-activity/m/Hawkynt/PNGCrushCS)
[![Stars](https://img.shields.io/github/stars/Hawkynt/PNGCrushCS?color=FFD700)](https://github.com/Hawkynt/PNGCrushCS/stargazers)
[![Forks](https://img.shields.io/github/forks/Hawkynt/PNGCrushCS?color=008080)](https://github.com/Hawkynt/PNGCrushCS/network/members)
[![Issues](https://img.shields.io/github/issues/Hawkynt/PNGCrushCS)](https://github.com/Hawkynt/PNGCrushCS/issues)
![Code Size](https://img.shields.io/github/languages/code-size/Hawkynt/PNGCrushCS?color=4CAF50)
![Repo Size](https://img.shields.io/github/repo-size/Hawkynt/PNGCrushCS?color=FF9800)

[![Release](https://img.shields.io/github/v/release/Hawkynt/PNGCrushCS)](https://github.com/Hawkynt/PNGCrushCS/releases/latest)
[![Nightly](https://img.shields.io/github/v/release/Hawkynt/PNGCrushCS?include_prereleases&sort=date&filter=nightly-*&label=nightly&color=FF9800)](https://github.com/Hawkynt/PNGCrushCS/releases)
[![Downloads](https://img.shields.io/github/downloads/Hawkynt/PNGCrushCS/total)](https://github.com/Hawkynt/PNGCrushCS/releases)

[![NuGet Images](https://img.shields.io/nuget/v/Hawkynt.FileFormats.Images?label=Images)](https://www.nuget.org/packages/Hawkynt.FileFormats.Images/)
[![NuGet Video](https://img.shields.io/nuget/v/Hawkynt.FileFormats.Video?label=Video)](https://www.nuget.org/packages/Hawkynt.FileFormats.Video/)
[![NuGet ImageTransformUI](https://img.shields.io/nuget/v/Hawkynt.ImageTransformUI?label=ImageTransformUI)](https://www.nuget.org/packages/Hawkynt.ImageTransformUI/)

> A pure-managed C# image and video format suite plus an exhaustive image optimizer: broad format detection/read/write APIs, container/codec support, and lossless size optimization behind one repository.

![Crush Viewer showing the deterministic screenshot fixture](docs/screenshots/crush-viewer.png)

## 🧭 Vision

One repository that can read, write and shrink image and video formats without leaving managed code —
no native encoder shelled out to, no p/invoke to a library that must be shipped alongside. The format
registry is source-generated and reflection-free, so what is supported is decidable at build time
rather than discovered at runtime.

"Exhaustive" is the standing claim, and it is meant literally: the goal is every format, with the
gaps tracked in the support tables rather than left for a consumer to discover.

## ✨ Features

- Detection, decoding and encoding for a broad set of image formats, plus video containers and codecs
- Lossless optimization per format, searching the encoder's own parameter space rather than guessing
- Cross-format conversion that keeps whichever result is smallest
- A pure-C# compression core — DEFLATE, LZW, PackBits, Zopfli-class parsing
- A cross-platform viewer over the same registry the libraries use
- Published as NuGet packages, with the complete support tables in each package README

## 🧩 Support matrix

| Format | Optimize | Typical search dimensions | Reference |
| --- | :---: | --- | --- |
| [PNG](https://en.wikipedia.org/wiki/PNG) | ✅ | color type × bit depth × filters × DEFLATE × interlace × palette/quantization | [W3C PNG](https://www.w3.org/TR/png-3/) |
| [JPEG](https://en.wikipedia.org/wiki/JPEG) | ✅ | lossless coefficient transcode; optional lossy mode × quality × subsampling × Huffman × metadata | [ITU-T T.81](https://www.itu.int/rec/T-REC-T.81) |
| [GIF](https://en.wikipedia.org/wiki/GIF) | ✅ | palette strategy × global/local tables × disposal × trimming × frame differencing × LZW policy | [GIF89a](https://www.w3.org/Graphics/GIF/spec-gif89a.txt) |
| [TIFF](https://en.wikipedia.org/wiki/TIFF) | ✅ | color mode × compression × predictor × strip/tile layout | [TIFF 6.0](https://www.adobe.io/open/standards/TIFF.html) |
| [BMP](https://en.wikipedia.org/wiki/BMP_file_format) | ✅ | color mode × RLE4/RLE8 × row order × palette ordering | [Microsoft bitmap storage](https://learn.microsoft.com/windows/win32/gdi/bitmap-storage) |
| [TGA](https://en.wikipedia.org/wiki/Truevision_TGA) | ✅ | color mode × pixel width × RLE × origin | [TGA 2.0 overview](https://www.loc.gov/preservation/digital/formats/fdd/fdd000180.shtml) |
| [PCX](https://en.wikipedia.org/wiki/PCX) | ✅ | color mode × plane layout × palette ordering | [PCX format notes](http://fileformats.archiveteam.org/wiki/PCX) |
| [SGI](https://en.wikipedia.org/wiki/Silicon_Graphics_Image) | ✅ | RLE × verbatim rows × 8-bit against 16-bit where the samples fit (through `crush auto`) | [SGI image file format](http://fileformats.archiveteam.org/wiki/SGI_(image_file_format)) |
| [ICO](https://en.wikipedia.org/wiki/ICO_(file_format)) / [CUR](https://en.wikipedia.org/wiki/ICO_(file_format)) | ✅ | per-entry DIB vs PNG choice; CUR hotspot preservation | [Microsoft icons](https://learn.microsoft.com/windows/win32/menurc/about-icons) |
| [ANI](https://en.wikipedia.org/wiki/ANI_(file_format)) | ✅ | embedded cursor choices while preserving RIFF ACON structure | [Microsoft RIFF](https://learn.microsoft.com/windows/win32/xaudio2/resource-interchange-file-format--riff-) |
| [WebP](https://en.wikipedia.org/wiki/WebP) | ✅ | container-level pass-through and metadata stripping; codecs provided by the format library | [WebP RIFF container](https://developers.google.com/speed/webp/docs/riff_container) |

The optimizers ship inside the `crush` CLI and the viewer rather than as packages; the [image package README](Hawkynt.FileFormats.Images/README.md#optimizers) tables what each one searches, strips and leaves alone.

## 📦 Installation

```bash
dotnet add package Hawkynt.FileFormats.Images    # image formats
dotnet add package Hawkynt.FileFormats.Video     # video containers and codecs
dotnet add package Hawkynt.ImageTransformUI      # WinForms color-reduction UI
```

The `crush` CLI and the viewer come from the [latest release](../../releases/latest).

## 🚀 Quick start

```bash
# Auto-detect, try same-format optimization plus cross-format conversion, keep the smallest result
crush auto -i input.png -o output.png
```

The [CLI reference](#-cli-usage) below covers the format-specific verbs.

## 📚 Components

| Component | Kind | Description |
| --- | --- | --- |
| **[`Hawkynt.FileFormats.Images`](Hawkynt.FileFormats.Images/README.md)** | NuGet | Public image-format package with a source-generated, zero-reflection registry. Start here for general image detection/read/write. |
| **[`Hawkynt.FileFormats.Video`](Hawkynt.FileFormats.Video/README.md)** | NuGet | Video containers and codecs with separate demux/decode/encode/mux contracts; decoded frames are `RawImage`s. |
| **[`Hawkynt.ImageTransformUI`](Hawkynt.ImageTransformUI/README.md)** | NuGet | Shared WinForms color-reduction UI backed by FrameworkExtensions quantizer/ditherer registries. |
| **`Crush.Image`** | CLI | Auto-detects input and runs format-specific optimization and optional cross-format conversion. |
| **`Crush.Viewer`** | NativeForms | Ribbon-driven browser and converter: thumbnailed folders, folder walking, zoom and pan, page navigation, transforms, colour correction, resampling and effects with live previews, Save As, and single or batch conversion. |
| **`Compression.Core`** | Library | Pure-C# DEFLATE/LZW/PackBits primitives, including Zopfli-class parsing used by optimizers. |
| **`FileFormat.Core`** | Library | Shared `RawImage`, format contracts, metadata, detection primitives, and pixel conversion infrastructure. |
| **`Optimizer.*`** | Libraries | Per-format lossless optimization engines. What each one does is tabled in the [image package README](Hawkynt.FileFormats.Images/README.md#-format-support). |

The complete image support table (read, write, metadata-only, multi-image, optimizer, per format) lives in the [image package README](Hawkynt.FileFormats.Images/README.md#-format-support). Video container and codec support lives in the [video package README](Hawkynt.FileFormats.Video/README.md#-format--codec-support).

What neither package supports yet — every known image format, video codec and video container that is missing or only partly read — is listed by category, one GitHub issue each, in [`docs/MISSING-FORMATS.md`](docs/MISSING-FORMATS.md).

## 🖥️ Viewer

`Crush.Viewer` is the desktop front end for the same format registry used by the libraries, built on [NativeForms](https://github.com/Hawkynt/NativeForms) over native widgets on Windows and GTK. A ribbon drives it: open a picture or a folder, browse the folder as thumbnails, walk it with the arrow keys — with a **Wrap around** toggle deciding whether the ends join up or stop you — page through multi-image files, extract every page to its own file, rotate, flip, resize, crop, greyscale, invert, reduce colours, save in place or **Save as**, and convert one file or a whole folder into any registered writer's format. The Colour, Resize, Corrections and Effects tabs run the `Hawkynt.ImageProcessing` operations and the colour library's effects: tone and colour correction, resampling through a chosen kernel, pixel-art doubling, sharpening, blurs, stylising and tints, each behind a dialog with a live preview and run off the interface thread, plus red-eye reduction inside an area dragged over the picture. Assembling several pictures back into one multi-page file is the one thing it does not do, and the ribbon says why: the format layer reads multi-page files but has no writer that takes more than one picture. Video files open the same way: every container and codec `Hawkynt.FileFormats.Video` reads is listed by its bytes, thumbnailed by its first frame and paged through frame by frame, with **Play** running it at its own frame rate. A frame converts or saves like any picture, **Extract pages** writes every frame, and **Convert video** writes the whole film into any registered container — copying the coded packets across unchanged when only the container changes, re-encoding with any registered encoder when the codec does.

![Crush Viewer showing the deterministic screenshot fixture](docs/screenshots/crush-viewer.png)

The screenshot is not maintained by hand. Every pull request from a branch of this repository builds the viewer on Windows, opens a folder of deterministic PNG fixtures through the real decoder, captures the window, and commits a changed screenshot back to the pull request's branch. That commit does not trigger another capture.

NativeForms has no capture of its own, so `--screenshot` goes to the platform. On Windows it asks the window itself to draw into a bitmap (`PrintWindow`), which is the window whether or not it is in front; on X11 it reads the screen with `XGetImage`, where the job runs against a headless server with a single client. It refuses rather than writing a picture it cannot vouch for: a flat-colour capture is retried and then reported as a failure, Wayland is rejected outright because a client cannot read back a compositor's screen, and where the screen has to be read the rectangle is declined unless the window in front of it belongs to this process.

### Running it

Each release and nightly carries the viewer as one natively compiled executable per platform, with no .NET installation and nothing beside it: `PNGCrushCS-Viewer-win-x64.exe` and `-win-arm64.exe`, `-linux-x64` and `-linux-arm64`, and `-macos-universal` (Apple silicon and Intel in one file). The Linux and macOS executables come in a `.tar.gz` only so that the executable bit survives the download.

| Platform | Needs |
| --- | --- |
| Windows | Windows 10 or later. |
| Linux | glibc 2.35 or later (Ubuntu 22.04, Debian 12, Fedora 36 and newer) and GTK 3 (`libgtk-3-0` / `gtk3`), which every GTK desktop already has. ICU is used when present for local number formats; without it the viewer runs with invariant formatting. |
| macOS | A macOS release .NET 10 supports. The executable is ad-hoc signed, not notarised: a downloaded copy is quarantined by Gatekeeper until it is cleared with `xattr -d com.apple.quarantine Crush.Viewer` or opened once from Finder with Open. |

The viewer remembers its window size, the thumbnail browser's width and visibility, **Wrap around**, the slideshow rate and the last folder in a small JSON file. A first run writes it with the defaults, and a file that cannot be read is renamed to `.corrupt` and replaced; neither stops the viewer from starting.

| Where | Settings file |
| --- | --- |
| Next to the executable, when `CrushViewer.settings.json` or an empty file named `portable` is there | `CrushViewer.settings.json` (portable use: nothing is written anywhere else) |
| Linux | `$XDG_CONFIG_HOME/CrushViewer/settings.json`, else `~/.config/CrushViewer/settings.json` |
| Windows | `%APPDATA%\CrushViewer\settings.json` |
| macOS | `~/Library/Application Support/CrushViewer/settings.json` |

The thumbnail cache is not settings and stays in the user's cache folder (`$XDG_CACHE_HOME` or `~/.cache`, `~/Library/Caches`, the local application data folder) in portable use too.

### Thumbnail cache

Thumbnails are kept on disk between sessions, in `CrushViewer/thumbnails-v2` under the user's cache directory (`%LOCALAPPDATA%` on Windows, `~/Library/Caches` on macOS, `$XDG_CACHE_HOME` or `~/.cache` elsewhere). Every entry is encrypted; the cache never holds a picture, a file name or a path in the clear, and there is no index.

- **Key.** A random 256-bit key, kept by the operating system: sealed with DPAPI for the current user on Windows, in the kernel's per-user keyring on Linux. Neither writes it to disk in the clear. Where there is no such store (or it refuses), the viewer uses a key that lives only as long as the process and logs that the cache does not survive the session; it never falls back to a key file. The Linux keyring empties at reboot, after which the old entries no longer open and age out.
- **Pepper.** Each clean build compiles in 256 fresh random bits, generated into `obj/` by `build/CachePepper.targets`; they are neither committed nor printed, and deterministic builds do not fix them. The cache directory carries an HMAC of the pepper (which reveals nothing about it); a viewer from another build finds a different marker and deletes the whole cache on start, so every release begins empty.
- **Per-entry keys.** An entry is described by the file's normalised full path (absolute, Unicode NFC, upper case where the file system ignores case), its size, its modification time in ticks and the thumbnail size. With `ikm = key ‖ pepper`, the entry key is `HKDF-SHA256(ikm, salt = SHA-256(description), info = "thumb-v1")`, and the file name is the hex of `HMAC-SHA256(HKDF-SHA256(ikm, info = "name-v1"), description)`. Entries are sealed with AES-256-GCM under a fresh 96-bit nonce, with the name as associated data. An entry that fails authentication is a miss and is deleted, as is one renamed or swapped with another, or one whose file has since changed. Derived keys and plaintext buffers are zeroed after use; the derivations cost some 15–25 µs per entry.
- **Files.** Directories are created `0700` and files `0600` on Unix; on Windows the cache directory gets a protected access list admitting only the current user, which its contents inherit; entries are written to a temporary file of the same protection and moved into place, so no plaintext touches the disk. The cache is capped (512 MiB by default) and trimmed least recently used first. **Clear thumbnail cache** on the View tab deletes the entries and forgets the key, which also makes any copy of them unreadable.

What it protects against: someone who copies the cache directory, a backup of it, or a disk image, learns neither which files were viewed nor what they showed, even if they also obtain the stored key, because the entries are bound to the build's pepper and to the paths, sizes and times of the original files. What it does not protect against: an attacker who can run code as the same user, who can read the key store and the files the thumbnails were made from in the first place.

### Memory

The decoded pictures and the thumbnail list are held to a share of the memory the process may use (`GCMemoryInfo.TotalAvailableMemoryBytes`, which follows container limits and `DOTNET_GCHeapHardLimit`): a quarter for decoded pictures, between 96 MiB and 2 GiB, and up to the picture on screen plus three neighbours, fewer when the pictures are large; a sixteenth for thumbnails, between 300 and 3000. When the runtime reports a high memory load, or Linux reports little memory available, only what is on screen is kept and nothing is decoded ahead. Minimised, or idle for a minute, the window lets go of what is not on screen; the large-object heap is compacted only when that frees a lot at once.

## ⌨️ CLI usage

```bash
# Auto-detect, try same-format optimization plus cross-format conversion, keep the smallest result
crush auto -i input.png -o output.png

# Format-specific verbs
crush png  -i input.png  -o output.png
crush jpeg -i input.jpg  -o output.jpg
crush gif  -i input.gif  -o output.gif
crush tiff -i input.tif  -o output.tif
crush bmp | tga | pcx | ico | cur | ani | webp -i ... -o ...
```

Common options: `--input/-i`, `--output/-o`, `--jobs/-j` (`0` = all cores), and `--verbose/-v`. Run `crush <verb> --help` for format-specific controls.

### Optimization strategy

Every optimizer follows the same basic pipeline:

1. Decode input into platform-independent pixel data or a losslessly editable container representation.
2. Generate valid encoding combinations for that format.
3. Test combinations in parallel with bounded concurrency and pooled buffers where useful.
4. Optionally screen candidates with a cheaper compressor before expensive Ultra/Hyper passes.
5. Return the smallest valid result.

## 🤖 CI

`ci.yml` is the merge gate and runs on pull requests only — nothing runs on a push to `main`, because a pull request has to be green to merge and re-running the same matrix on the merge commit proves nothing. The same pull-request run also compiles the viewer natively on Windows, Linux and macOS (x64 and arm64 each), starts every executable from an empty folder and refreshes the README screenshot. A push to a working branch gets only `smoke.yml`, the fast tier on one runner. `coverage.yml` reports coverage on a daily schedule, gating nobody. `release.yml` handles coordinated releases and NuGet publishing. Version stamping is performed by `.github/workflows/scripts/version.pl --stamp` during CI.

Stable releases are manual. Nightlies are built from `main`, which only ever receives merges of green pull requests. The pipeline is documented in full in [`.github/workflows/README.md`](.github/workflows/README.md).

## 💡 Inspiration

The breadth of format coverage is informed by tools that have spent decades dealing with the less fashionable corners of image-format history:

| Project | Focus | Link |
| --- | --- | --- |
| Tom's Editor | Very broad conversion coverage | [Supported formats](https://tomseditor.com/convert/supported-formats) |
| ImageMagick | General-purpose image processing | [Format list](https://imagemagick.org/script/formats.php) |
| XnView | Broad viewer/converter support | [Formats](https://www.xnview.com/en/xnview/#formats) |
| IrfanView | Viewer with plugin ecosystem | [Formats](https://www.irfanview.com/main_formats.htm) |

These are comparison/inspiration sources, not implementation specifications. Format implementations should cite the normative specification, original paper, or authoritative project where possible.

## ✅ Conformance and scope

Capability claims are kept next to the implementation evidence instead of duplicated as a hand-maintained backlog in this README:

- [`Hawkynt.FileFormats.Images/README.md`](Hawkynt.FileFormats.Images/README.md) is the image support table — read, write, metadata-only, multi-image and optimizer per format — together with the interoperability evidence for the modern codecs (WebP, AVIF, HEIF, JPEG XL, JPEG 2000, JPEG XR) and the oracle-corpus results.
- [`Hawkynt.FileFormats.Video/README.md`](Hawkynt.FileFormats.Video/README.md) is the video support table — demux, mux, decode, encode per container and codec, and what is not decoded with the reason; [`codec-notes.md`](Hawkynt.FileFormats.Video/codec-notes.md) records how each was measured and [`codec-investigations.md`](Hawkynt.FileFormats.Video/codec-investigations.md) what stopped the rest.
- [`docs/MISSING-FORMATS.md`](docs/MISSING-FORMATS.md) is the other side of both tables: every format known to be missing or partial, grouped by category, each with an implementation-ready issue.
- [`Tools/parity/README.md`](Tools/parity/README.md) is how those numbers are measured against RECOIL, ImageMagick, ffmpeg, XnView and IrfanView.

A capability is promoted only when its syntax and behavior have evidence beyond the project's own writer reading its own output. Unsupported profiles stay unadvertised rather than being represented as successful decode/write support.

## 🏗️ Architecture

```text
FileFormat.Core       contracts, RawImage, metadata, detection primitives
Compression.Core      DEFLATE / LZW / PackBits
FileFormat.TextMode   text-screen model and bitmap fonts

Hawkynt.FileFormats.Images
  Formats/<Name>/                 one namespace/folder per image format
  source-generated FormatRegistry / ImageFormat

Hawkynt.FileFormats.Video
  Formats/<Name>/                 container demux/mux
  Codecs/                         codec decode/encode
  source-generated VideoFormatRegistry / VideoFormat

Crush.Core
Optimizer.*                        exhaustive per-format optimizers
Crush.Image                        unified CLI
Crush.Viewer                       NativeForms viewer / converter
```

Key design rules:

- Image/video format libraries are managed C# and avoid native dependencies.
- Demuxing and decoding are separate; a remux does not imply decode/re-encode.
- `RawImage` is the common decoded-frame/image representation.
- Registry population happens at compile time rather than through runtime reflection.
- Writers are added only when external/reference tooling can validate the generated files.

[`FileFormat.md`](FileFormat.md) is the long form of that: the intermediate representation, the interface stack, and the attribute language the header serializer generator reads — which is the one part of this codebase a new format's author has to know and cannot read off the formats themselves.

## 🛠️ Building

PNGCrushCS can optionally consume the sibling `CompressionWorkbench` checkout for linked-source primitives:

```text
work/
├─ PNGCrushCS/
└─ CompressionWorkbench/
```

```bash
git clone https://github.com/Hawkynt/PNGCrushCS.git
git clone https://github.com/Hawkynt/CompressionWorkbench.git
cd PNGCrushCS

# Build
dotnet build PngCrush.slnx -c Release

# Required test tier (same category policy as CI)
for proj in Tests/*/*.csproj; do
  dotnet test "$proj" --filter "TestCategory!=Regression&TestCategory!=Performance"
done

# Run the unified CLI
dotnet run --project Crush.Image -- auto -i input.png -o output.png

# Run the viewer
dotnet run --project Crush.Viewer -- input.png

# Compile the viewer to one native executable (needs the platform's C toolchain: clang and zlib on
# Linux, Xcode's command-line tools on macOS, Visual Studio's C++ build tools on Windows)
dotnet publish Crush.Viewer -c Release -r linux-x64   # or win-x64, osx-arm64, ...
```

The cross-repo links are conditional; consumers of the published packages do not need the sibling checkout.

## ❤️ Support

If this project saves you time or money, consider supporting its development:

[![GitHub Sponsors](https://img.shields.io/badge/GitHub-Sponsor-EA4AAA?logo=githubsponsors)](https://github.com/sponsors/Hawkynt)
[![PayPal](https://img.shields.io/badge/PayPal-Donate-00457C?logo=paypal)](https://www.paypal.me/hawkynt)

## 📜 License

Licensed under LGPL-3.0-or-later — see [LICENSE](LICENSE).
