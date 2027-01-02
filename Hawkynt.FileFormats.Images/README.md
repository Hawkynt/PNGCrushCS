# Hawkynt.FileFormats.Images

[![NuGet](https://img.shields.io/nuget/v/Hawkynt.FileFormats.Images.svg)](https://www.nuget.org/packages/Hawkynt.FileFormats.Images/)
[![NuGet downloads](https://img.shields.io/nuget/dt/Hawkynt.FileFormats.Images.svg)](https://www.nuget.org/packages/Hawkynt.FileFormats.Images/)
[![CI](https://github.com/Hawkynt/PNGCrushCS/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Hawkynt/PNGCrushCS/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/Hawkynt/PNGCrushCS)](https://github.com/Hawkynt/PNGCrushCS/blob/main/LICENSE)
![Target](https://img.shields.io/badge/target-net8.0-blue)
![Formats](https://img.shields.io/badge/formats-850%2B-brightgreen)
![Reflection](https://img.shields.io/badge/runtime%20reflection-zero-success)

> One drop-in pure-C# package for detecting, reading, writing and converting image formats, through
> one source-generated registry and one platform-independent `RawImage` model. The package claims the
> WHOLE domain — every image format, not a selection of it. Where a format is missing or only partly
> supported that is a tracked gap, recorded row by row in [Format support](#-format-support) below.

## 📦 Installation

```bash
dotnet add package Hawkynt.FileFormats.Images
```

The package targets `net8.0`. Format implementations and the support libraries they need are bundled behind the public package API; consumers do not need one NuGet package per image format.

## ✨ Features

- 850+ registered formats spanning web, desktop, scientific, professional, fax, console, retro-computing, texture, icon/cursor, and document-preview formats.
- Source-generated `ImageFormat` enum and `FormatRegistry`; no runtime reflection is needed for registration or dispatch.
- Magic-byte, extension, MIME-type, file, byte-span, and stream detection.
- Common `RawImage` representation for cross-format conversion.
- Runtime read/write capability discovery instead of caller-maintained format lists.
- Multi-image access where a format exposes pages, frames, entries, or embedded images.
- Optional metadata-only `ImageInfo` paths when dimensions/properties can be read without decoding all pixels.
- Per-format `VideoMode` metadata for fixed dimensions, palette restrictions, pixel aspect ratios, and display filters used by historical formats.

## 🧩 Format support

This table is generated from `FormatRegistry.AllFormats`, which is the authoritative package inventory. Every registered image format has one row; extensions and read/write capability come directly from its `FormatEntry`.

`✅` means the corresponding registry operation is available. A registered operation can still have format-specific subset limitations described later in this README; the matrix records capability presence, not a claim that every producer-specific variant is implemented.

The columns are the four things a caller can ask the registry for: **Read** decodes to a `RawImage`; **Write** encodes an arbitrary `RawImage` (a format that can only re-serialise a file it parsed counts as read-only); **Info** answers `ReadImageInfo` — dimensions, depth, colour mode, compression and frame count from the header alone, without decoding pixels; **Multi** exposes pages, frames or entries through the multi-image contract; **Optimizer** means the `Crush.Image` optimizer below rewrites the format losslessly in place instead of converting it.

**Oracle** is a fifth thing, and it is not a capability: it names the program outside this repository that has read what the writer produces. A writer checked only by the reader beside it is worth less than no writer, because the two can share one reading of the format and agree with each other perfectly while nothing else on earth can open the file — which has happened here repeatedly. The claim is declared by `[VerifiedBy]` on the format type, carried into `FormatEntry.VerifiedBy` by the registry generator, and held to what it says: the format is written, the named tool is run over the result, and the picture it rebuilds has to be the picture that went in. `none` is the honest answer wherever nothing has looked, and it is the most useful entry in the column.

<!-- IMAGE-FORMATS:BEGIN generated from FormatRegistry -- do not edit this table by hand -->
| Format | Extensions | Read | Write | Info | Multi | Optimizer | Oracle |
| --- | --- | :---: | :---: | :---: | :---: | :---: | --- |
| Aai | `.aai` | ✅ | ✅ | — | — | — | ImageMagick |
| AccessFax | `.g4`, `.acc` | ✅ | ✅ | — | — | — | none |
| Acorn | `.spr`, `.acorn` | ✅ | ✅ | — | — | — | none |
| AdexImage | `.adx` | ✅ | ✅ | — | — | — | none |
| AdTechFax | `.adt` | ✅ | ✅ | — | — | — | none |
| AdvancedArtStudio | `.ocp`, `.mpi`, `.mpic` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Afli | `.afl` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Ai | `.ai` | ✅ | ✅ | — | — | — | Ghostscript |
| AimGreyScale | `.ima` | ✅ | ✅ | — | — | — | XnView |
| AirNav | `.anv` | ✅ | ✅ | — | — | — | XnView |
| AladdinPaint | `.alp` | ✅ | ✅ | — | — | — | none |
| AliasPix | `.pix`, `.als`, `.alias`, `.img`, `.lux` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| AmecoNew | `.new` | ✅ | — | — | — | — | — |
| AmicaPaint | `.ami` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| AmigaFont | `.font` | ✅ | ✅ | ✅ | ✅ | — | none |
| AmigaIcon | `.info` | ✅ | ✅ | — | — | — | none |
| AmiraMesh | `.am`, `.amiramesh`, `.labels` | ✅ | ✅ | ✅ | ✅ | — | none |
| AmosBank | `.abk` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AmstradCpc | `.cpc` | ✅ | ✅ | — | — | — | none |
| AmstradMode5 | `.cm5` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Analyze | `.hdr`, `.img` | ✅ | ✅ | — | — | — | none |
| AndrewToolkit | `.atk` | ✅ | ✅ | — | — | — | none |
| Ani | `.ani` | ✅ | ✅ | — | ✅ | ✅ | XnView, IrfanView |
| AnimatorCompressor | `.kpr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Anime4Ever | `.a4r` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AnimPainter | `.anp` | ✅ | ✅ | — | — | — | none |
| AnsiArt | `.ans`, `.ansi` | ✅ | ✅ | — | ✅ | — | Ansilove |
| Apac3 | `.ap3`, `.apv`, `.dgi`, `.dgp`, `.esc`, `.ilc`, `.pzm`, `.app`, `.ils` | ✅ | ✅ | — | — | — | recoil2png |
| AperioSvs | `.svs` | ✅ | ✅ | — | ✅ | — | none |
| Apng | `.apng` | ✅ | ✅ | — | ✅ | — | ImageMagick, XnView, IrfanView, ffmpeg |
| ApolloHdru | `.hdru`, `.gn` | ✅ | ✅ | — | — | — | XnView |
| Apple3201 | `.3201` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AppleII | `.hgr`, `.dhgr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AppleIIDhr | `.dhr`, `.a2d` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AppleIIgs | `.shr`, `.c1`, `.pic` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AppleIIHgr | `.hgr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ApplePreferred | `.32k`, `.gs`, `.iigs`, `.shr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AppleSh3 | `.sh3`, `.3200` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AppleShr | `.shr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AppleVolumeLabel | `.disk_label`, `.vollabel` | ✅ | ✅ | ✅ | — | — | none |
| Apx | `.apx` | ✅ | ✅ | — | — | — | XnView |
| ArcInfoAsciiGrid | `.asc`, `.grd` | ✅ | ✅ | ✅ | — | — | GDAL |
| Arf | `.arf` | ✅ | ✅ | — | — | — | XnView |
| Arn | `.arn` | ✅ | ✅ | — | — | — | XnView |
| Arriraw | `.ari` | ✅ | ✅ | ✅ | — | — | none |
| Art | `.art` | ✅ | ✅ | — | — | — | none |
| ArtDirector | `.art` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Artist64 | `.a64` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| ArtMaster88 | `.arv`, `.img` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ArtStudio8 | `.as8` | ✅ | ✅ | — | — | — | none |
| ArtStudioWindow | `.mwi`, `.mwin` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Artworx | `.adf` | ✅ | ✅ | ✅ | — | — | ffmpeg, Ansilove |
| AsciiMaker | `.asc`, `.gr0` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Aseprite | `.aseprite`, `.ase` | ✅ | ✅ | — | — | — | ImageMagick |
| Astc | `.astc` | ✅ | ✅ | — | — | — | none |
| Atari16x16Font | `.sxs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Atari2600 | `.a26`, `.tia` | ✅ | ✅ | — | — | — | none |
| Atari7800 | `.a78`, `.a7800` | ✅ | ✅ | — | — | — | none |
| Atari8Bit | `.gr7`, `.gr8`, `.gr9`, `.gr15`, `.hip`, `.mic`, `.int` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Atari8Missile | `.mis` | ✅ | ✅ | — | — | — | none |
| Atari8Player | `.pla` | ✅ | ✅ | — | — | — | none |
| AtariAgp | `.agp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariAnimation | `.aan` | ✅ | ✅ | — | — | — | none |
| AtariAnticMode | `.ame`, `.anm` | ✅ | ✅ | — | — | — | none |
| AtariArtist | `.aat` | ✅ | ✅ | — | — | — | none |
| AtariCAD | `.drg`, `.acd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariCel | `.cel` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariChampionsInterlace | `.cin`, `.cci` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariCompressed | `.acr`, `.acp` | ✅ | ✅ | — | — | — | none |
| AtariDoodle | `.doo` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariDump | `.asd`, `.adm` | ✅ | ✅ | — | — | — | none |
| AtariFalcon | `.ftc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariFalconXga | `.xga` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariFont | `.fnt8` | ✅ | ✅ | — | — | — | none |
| AtariFontMaker | `.fn2` | ✅ | ✅ | — | — | — | recoil2png |
| AtariGfb | `.gfb` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariGr7 | `.gr7` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariGr8 | `.gr8` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariGrafik | `.pcp` | ✅ | ✅ | — | — | — | none |
| AtariGraphics10 | `.gr10`, `.g10` | ✅ | ✅ | — | — | — | none |
| AtariGraphics11 | `.gr11`, `.g11` | ✅ | ✅ | — | — | — | none |
| AtariGraphics3 | `.gr3`, `.sg3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariGraphics9 | `.gr9`, `.g9`, `.g9s`, `.sfd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariGraphicsStudio | `.ags` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariGrayscale9 | `.bg9`, `.g09` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariHardInterlace | `.hip`, `.hps` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariHighResPage | `.pg3` | ✅ | ✅ | — | — | — | recoil2png |
| AtariHr | `.hr` | ✅ | ✅ | — | — | — | recoil2png |
| AtariHr2 | `.hr2`, `.hci` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariIce | `.ice`, `.icn` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariImageManager | `.im`, `.col` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| AtariMaxi | `.max8`, `.amx` | ✅ | ✅ | — | — | — | none |
| AtariPaintworks | `.cl0`, `.cl1`, `.cl2`, `.pg0`, `.pg1`, `.pg2`, `.pg3`, `.sc0`, `.sc1`, `.sc2` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| AtariPi5 | `.pi5` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariPi8 | `.pi8` | ✅ | ✅ | — | — | — | recoil2png |
| AtariPi9 | `.pi9` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariPicture | `.apc`, `.apa`, `.plm`, `.aps`, `.mga`, `.pls` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariPicworks | `.cp3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariPlayer | `.pmg`, `.plm` | ✅ | ✅ | — | — | — | none |
| AtariPlayerEditor | `.apl` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariSif | `.sif` | ✅ | ✅ | — | — | — | none |
| AtariTools800 | `.4pl`, `.4mi`, `.4pm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariTools800Font | `.acs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AtariTt | `.pi5`, `.pi4`, `.pi6` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| AtariTxs | `.txs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| AttGroup4 | `.att` | ✅ | ✅ | — | — | — | none |
| AutodeskCel | `.cel` | ✅ | ✅ | — | — | — | none |
| AutoFx | `.afx` | ✅ | ✅ | — | — | — | XnView, ffmpeg |
| Autologic | `.gm`, `.gm2`, `.gm4` | ✅ | ✅ | — | — | — | XnView |
| AvhrrImage | `.sst` | ✅ | ✅ | — | — | — | none |
| Avif | `.avif`, `.avifs` | ✅ | ✅ | ✅ | ✅ | — | ImageMagick, XnView, IrfanView, avifdec, ffmpeg |
| Avs | `.avs`, `.x`, `.mbfavs`, `.mbfs` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| AwardBmp | `.epa`, `.awbm` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Awd | `.awd` | ✅ | ✅ | — | — | — | none |
| AxialisScreensaver | `.ssp` | ✅ | ✅ | — | ✅ | — | XnView, IrfanView |
| Bam | `.bam` | ✅ | ✅ | ✅ | — | — | none |
| Basis | `.basis` | ✅ | ✅ | ✅ | ✅ | — | basisu |
| BbcMicro | `.bbc` | ✅ | ✅ | — | — | — | none |
| BbcMicroScreen | `.bb4`, `.bb0`, `.bb1`, `.bb2`, `.bb5` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Bclim | `.bclim` | ✅ | ✅ | ✅ | — | — | none |
| BdfFont | `.bdf` | ✅ | ✅ | ✅ | — | — | none |
| BennetYeeFace | `.ybm` | ✅ | ✅ | — | — | — | none |
| BestPaint | `.bp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Bfli | `.bfl`, `.bfli`, `.flp` | ✅ | ✅ | — | — | — | XnView |
| Bflim | `.bflim` | ✅ | ✅ | ✅ | — | — | none |
| BfxBitware | `.bfx` | ✅ | ✅ | — | — | — | none |
| BigTiff | `.btf`, `.tf8` | ✅ | ✅ | — | ✅ | — | ImageMagick, IrfanView |
| BinaryTerrain | `.bt` | ✅ | ✅ | ✅ | — | — | GDAL |
| BinaryText | `.bin` | ✅ | ✅ | ✅ | — | — | ffmpeg |
| BioRadPic | `.pic` | ✅ | ✅ | — | — | — | XnView |
| BitsVoltsBro | `.bro` | ✅ | — | — | — | — | — |
| BkScreen | `.bks` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Blazing | `.blz`, `.pi` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| BlazingPaddlesWindow | `.wnd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Blazon | `.bpl` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Blp | `.blp` | ✅ | ✅ | — | — | — | none |
| Bmp | `.bmp`, `.bga`, `.rl4`, `.rl8`, `.vga`, `.sys`, `.bum`, `.thb`, `.2d`, `.bmc`, `.stm`, `.upi`, `.msk`, `.flt` | ✅ | ✅ | ✅ | — | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| Bntx | `.bntx` | ✅ | ✅ | ✅ | ✅ | — | none |
| Bob | `.bob` | ✅ | ✅ | — | — | — | XnView |
| BodyPaint3D | `.b3d`, `.b2d` | ✅ | ✅ | — | — | — | XnView |
| BoogieDownPaint | `.bdp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Botticelli | `.p4i` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Bpg | `.bpg` | ✅ | ✅ | — | ✅ | — | none |
| BRenderPix | `.pix` | ✅ | ✅ | ✅ | ✅ | — | none |
| BrooktroutFax | `.brk`, `.301`, `.brt` | ✅ | ✅ | — | — | — | XnView |
| BrotherFax | `.uni` | ✅ | ✅ | — | — | — | none |
| BrotherPmv | `.pmv` | ✅ | — | — | — | — | — |
| Brunsli | `.brn` | ✅ | ✅ | ✅ | — | — | none |
| Brus | `.brus` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Bsave | `.bsv` | ✅ | ✅ | — | — | — | none |
| Bsb | `.kap`, `.bsb` | ✅ | ✅ | — | — | — | none |
| Bti | `.bti` | ✅ | ✅ | ✅ | — | — | none |
| Btpc | `.btpc`, `.btp` | ✅ | ✅ | ✅ | — | — | none |
| BugbiterApac | `.bgp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| BugBitmap | `.bbm`, `.bug` | ✅ | ✅ | — | — | — | none |
| ByLight | `.bif` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| BynGrid | `.byn`, `.err` | ✅ | ✅ | ✅ | — | — | GDAL |
| ByuSir | `.sir` | ✅ | ✅ | — | — | — | none |
| C128 | `.c128`, `.vdc` | ✅ | ✅ | — | — | — | none |
| C128Hires | `.c1h` | ✅ | ✅ | — | — | — | none |
| C128Multi | `.c1m` | ✅ | ✅ | — | — | — | none |
| C128VDC | `.vdc`, `.vdc3` | ✅ | ✅ | — | — | — | none |
| C16Plus4 | `.c16`, `.plus4` | ✅ | ✅ | — | — | — | none |
| C64Multi | `.ocp`, `.hires`, `.ami` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Calamus | `.cpi`, `.crg` | ✅ | ✅ | — | — | — | none |
| Cals | `.cal`, `.cals`, `.gp4`, `.mil` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| CameraRaw | `.cr2`, `.nef`, `.arw`, `.orf`, `.ori`, `.rw2`, `.pef`, `.ptx`, `.raf`, `.raw`, `.srw`, `.dcs`, `.dcr`, `.kdc`, `.srf`, `.sr2`, `.mos`, `.3fr`, `.mef`, `.nrw`, `.rwl`, `.erf` | ✅ | ✅ | ✅ | ✅ | — | ImageMagick, XnView, IrfanView, ffmpeg |
| CanonNavFax | `.can` | ✅ | ✅ | — | — | — | none |
| Canvas | `.cvs` | ✅ | ✅ | — | — | — | none |
| CanvasRaster | `.ful` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CartesMichelin | `.big` | ✅ | ✅ | — | — | — | XnView |
| CasioBay | `.bay` | ✅ | ✅ | ✅ | — | — | none |
| CasioQv | `.cam` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| Ccitt | `.g3`, `.g4`, `.ccitt`, `.fax` | ✅ | ✅ | — | — | — | none |
| Cdr | `.cdr` | ✅ | ✅ | — | — | — | none |
| CDUPaint | `.cdu` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Cdxl | `.cdxl` | ✅ | ✅ | — | — | — | none |
| Cel | `.cel` | ✅ | ✅ | — | — | — | none |
| CelGrey | `.cel` | ✅ | ✅ | — | — | — | XnView |
| Centauri | `.cnt`, `.cen` | ✅ | ✅ | — | — | — | none |
| CentauriLogoEditor | `.cle` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CfliDesigner | `.cfli` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Cgbi | `.cgbi.png` | ✅ | ✅ | ✅ | — | — | none |
| Cgm | `.cgm` | ✅ | ✅ | — | — | — | none |
| ChampionsInterlace | `.cin` | ✅ | ✅ | — | — | — | none |
| CharPad | `.ctm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CharSet64 | `.chr64` | ✅ | ✅ | — | — | — | none |
| Cheese | `.che`, `.chs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ChinonEs1000 | `.cmt` | ✅ | ✅ | — | — | — | XnView |
| ChrDollar | `.ch$` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CImage | `.dsi` | ✅ | ✅ | — | — | — | XnView |
| CinemasterAtari | `.cin8` | ✅ | ✅ | — | — | — | none |
| Cineon | `.cin` | ✅ | ✅ | — | — | — | none |
| CiscoIp | `.cip` | ✅ | ✅ | — | — | — | XnView |
| ClipArtCatalog | `.cat` | ✅ | ✅ | — | ✅ | — | none |
| ClipStudio | `.clip`, `.lip` | ✅ | ✅ | ✅ | — | — | none |
| Cloe | `.clo`, `.cloe` | ✅ | ✅ | — | — | — | none |
| Clp | `.clp` | ✅ | ✅ | — | — | — | XnView, IrfanView |
| Cmu | `.cmu` | ✅ | ✅ | — | — | — | none |
| CmuWindowManager | `.cmu`, `.cmuwm` | ✅ | ✅ | — | — | — | XnView |
| Cmx | `.cmx` | ✅ | ✅ | — | — | — | none |
| CoCo | `.coc` | ✅ | ✅ | — | — | — | none |
| CoCo3 | `.cc3` | ✅ | ✅ | — | — | — | none |
| CoCoMax | `.max`, `.p41` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CocoP11 | `.p11` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CokeAtari | `.tg1` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ColoRix | `.rix`, `.sc0`, `.sc1`, `.sc2`, `.sc3`, `.sc4`, `.sc5`, `.sc6`, `.sc7`, `.sc8`, `.sc9`, `.sca`, `.scb`, `.scc`, `.scd`, `.sce`, `.scf`, `.scg`, `.sch`, `.sci`, `.scj`, `.sck`, `.scl`, `.scm`, `.scn`, `.sco`, `.scp`, `.scq`, `.scr`, `.scs`, `.sct`, `.scu`, `.scv`, `.scw`, `.scx`, `.scy`, `.scz` | ✅ | ✅ | — | — | — | none |
| ColorStar | `.bil` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ColorStarObject | `.obj` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ColrObjectEditor | `.mur` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ComicArchive | `.cbz`, `.cbr`, `.cb7`, `.cbt`, `.cba` | ✅ | ✅ | ✅ | ✅ | — | MuPDF |
| CommandSimulationsIlbm | `.csilbm` | ✅ | ✅ | ✅ | — | — | none |
| Commodore64Font | `.64c`, `.g` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CommodoreGrafix | `.cgx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CommodorePet | `.pet` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CompuServeRle | `.rle` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ComputerEyes | `.ce`, `.ce1`, `.ce2` | ✅ | ✅ | — | — | — | none |
| ComputerEyesSt | `.ce3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CompW | `.wlm` | ✅ | ✅ | — | — | — | none |
| CoreIdc | `.idc` | ✅ | ✅ | — | — | — | XnView |
| CorelGallery | `.bmf` | ✅ | ✅ | — | — | — | none |
| Cp8Gray | `.cp8` | ✅ | ✅ | — | — | — | none |
| CpcAdvanced | `.cpa` | ✅ | ✅ | — | — | — | none |
| CpcFont | `.cpf` | ✅ | ✅ | — | — | — | none |
| CpcOverscan | `.cpo` | ✅ | ✅ | — | — | — | none |
| CpcPlus | `.cpp` | ✅ | ✅ | — | — | — | none |
| CpcSprite | `.cps` | ✅ | ✅ | — | — | — | none |
| Cr3 | `.cr3` | ✅ | ✅ | — | — | — | XnView |
| Crack | `.ca2` | ✅ | ✅ | — | — | — | none |
| CrackArt | `.ca1`, `.ca2`, `.ca3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| CranachPaint | `.esm` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Crd | `.crd` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| CreateWithGarfield | `.cwg` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Cri | `.cri`, `.dvcc` | ✅ | ✅ | ✅ | — | — | none |
| Crunch | `.crn` | ✅ | ✅ | ✅ | ✅ | — | none |
| Crw | `.crw` | ✅ | ✅ | — | — | — | none |
| Csd | `.csd` | ✅ | — | — | — | — | — |
| CsvImage | `.csv` | ✅ | ✅ | — | — | — | none |
| Ctpk | `.ctpk` | ✅ | ✅ | ✅ | ✅ | — | none |
| CupsRaster | `.cups`, `.ras` | ✅ | ✅ | ✅ | ✅ | — | libcups |
| Cur | `.cur` | ✅ | ✅ | — | ✅ | ✅ | ImageMagick, XnView, IrfanView |
| CutCreator | `.cut` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DaisyDotFont | `.nlq` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DaliCompressed | `.lpk`, `.mpk`, `.hpk` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DaliST | `.sd0`, `.sd1`, `.sd2` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| DataStitchStx | `.stx` | ✅ | — | — | — | — | — |
| DbwRender | `.dbw` | ✅ | ✅ | — | — | — | none |
| Dcx | `.dcx` | ✅ | ✅ | — | ✅ | — | ImageMagick, XnView, IrfanView |
| Dds | `.dds` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView, ffmpeg |
| Degas | `.pi1`, `.pi2`, `.pi3`, `.pc1`, `.pc2`, `.pc3`, `.suh` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| DegasBrush | `.bru` | ✅ | ✅ | — | — | — | recoil2png |
| DegasIcon | `.icn` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DelmPaint | `.del`, `.dph` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DeltaVision | `.dv`, `.r3d`, `.r3d_d3d` | ✅ | ✅ | ✅ | ✅ | — | none |
| Deluxe | `.dps`, `.dlx` | ✅ | ✅ | — | — | — | none |
| DeskMatePaint | `.pnt` | ✅ | ✅ | ✅ | — | — | none |
| DGraphCompressed | `.p3c` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DiabloCel | `.cel` | ✅ | ✅ | — | ✅ | — | none |
| DiabloCl2 | `.cl2` | ✅ | ✅ | — | ✅ | — | none |
| Dicom | `.dcm`, `.dicom`, `.acr`, `.dic`, `.dc3` | ✅ | ✅ | — | ✅ | — | ImageMagick, XnView |
| DigiSpec | `.dgs` | ✅ | ✅ | — | — | — | none |
| DigitalFx | `.tdim` | ✅ | ✅ | — | — | — | XnView |
| DigitalMicrograph | `.dm3`, `.dm4` | ✅ | ✅ | ✅ | ✅ | — | none |
| DigiView | `.dgv` | ✅ | ✅ | — | — | — | none |
| Din | `.din` | ✅ | ✅ | — | — | — | none |
| DirLogoMaker | `.dlm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DispThumbnail | `.tnl` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| DivGameMap | `.fpg` | ✅ | ✅ | — | — | — | none |
| DjVu | `.djvu`, `.djv`, `.iw4` | ✅ | ✅ | — | — | — | none |
| Dng | `.dng` | ✅ | ✅ | ✅ | — | — | XnView, ffmpeg |
| DolphinEd | `.dol`, `.bed` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Doodle | `.dd`, `.ddp` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| DoodleAtari | `.doo` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DoodleComp | `.jj` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| DoodlePacked | `.dpk` | ✅ | ✅ | — | — | — | none |
| DoomFlat | `.flat` | ✅ | ✅ | — | — | — | none |
| DoomPicture | `.lmp` | ✅ | ✅ | ✅ | — | — | none |
| DoomWad | `.wad` | ✅ | ✅ | — | ✅ | — | none |
| DosCodePageFont | `.cpi`, `.cpx`, `.cp`, `.cp.gz` | ✅ | ✅ | ✅ | ✅ | — | none |
| Dpx | `.dpx` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| Dragon | `.dgn` | ✅ | ✅ | — | — | — | none |
| DrawIt | `.dit` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Drazlace | `.dlp`, `.drl` | ✅ | ✅ | — | — | — | none |
| DrazPaint | `.drz`, `.drp` | ✅ | ✅ | — | — | — | none |
| DreamcastPvr | `.pvr` | ✅ | ✅ | — | — | — | none |
| DrHalo | `.cut` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| Dst | `.dst` | ✅ | ✅ | ✅ | — | — | pyembroidery |
| Dted | `.dt0`, `.dt1`, `.dt2` | ✅ | ✅ | ✅ | — | — | GDAL |
| DuneGraph | `.dg1`, `.dc1` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Duo | `.duo`, `.du1` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| DuoMedium | `.du2` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Dwg | `.dwg` | ✅ | ✅ | — | — | — | XnView |
| Dxf | `.dxf` | ✅ | ✅ | — | — | — | none |
| DxpImage | `.dxp` | ✅ | ✅ | ✅ | — | — | none |
| EaSsh | `.ssh` | ✅ | ✅ | ✅ | ✅ | — | none |
| Ecat | `.v` | ✅ | ✅ | ✅ | ✅ | — | nibabel |
| EccHeader | `.ecc` | ✅ | ✅ | — | — | — | IrfanView |
| EciGraphicEditor | `.eci`, `.ecp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| EclipseTile | `.tile` | ✅ | ✅ | — | — | — | none |
| Ecw | `.ecw` | ✅ | ✅ | ✅ | ✅ | — | none |
| EdmicsC4 | `.c4` | ✅ | ✅ | — | — | — | none |
| EggPaint | `.trp` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| ElectricImage | `.ei`, `.eidi` | ✅ | ✅ | — | ✅ | — | XnView |
| Electronika | `.bk`, `.ekr` | ✅ | ✅ | — | — | — | none |
| ElnaEmd | `.emd` | ✅ | — | — | — | — | — |
| EltacExy | `.exy`, `.e00`, `.e01`, `.e02` | ✅ | — | — | — | — | — |
| EmbeddedDib | `.dib` | ✅ | ✅ | — | — | — | ImageMagick |
| EmbeddedDibPreview | `.zmf`, `.skf`, `.cad`, `.btn` | ✅ | — | — | — | — | — |
| EmbroideryDat | `.dat` | ✅ | — | ✅ | — | — | — |
| EmcEditor | `.emc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Emf | `.emf` | ✅ | ✅ | — | — | — | LibreOffice |
| Enterprise128 | `.ep`, `.elan` | ✅ | ✅ | — | — | — | none |
| Envi | `.hdr` | ✅ | ✅ | — | — | — | none |
| EpaBios | `.epa` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Eps | `.eps`, `.epsf`, `.epsi`, `.epi`, `.ept` | ✅ | ✅ | — | — | — | Ghostscript |
| ErdasImagine | `.img`, `.ige`, `.rrd`, `.aux` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| Eri | `.eri`, `.mei` | ✅ | ✅ | ✅ | ✅ | — | none |
| Eroiica | `.eif` | ✅ | ✅ | — | ✅ | — | none |
| EscapePaint | `.esp` | ✅ | ✅ | — | — | — | none |
| EsmSoftwarePix | `.pix` | ✅ | ✅ | — | — | — | IrfanView |
| EsriCompactCache | `.tpkx`, `.tpk`, `.bundle`, `.bundlx` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| EsriRaster | `.bil`, `.bip`, `.bsq`, `.flt`, `.hdr` | ✅ | ✅ | — | ✅ | — | GDAL |
| EverexFax | `.efx`, `.ef3` | ✅ | ✅ | — | — | — | none |
| Excel | `.xls`, `.xlt`, `.xlsx`, `.xlsm`, `.xltx`, `.xltm` | ✅ | ✅ | — | ✅ | — | none |
| Exp | `.exp` | ✅ | ✅ | ✅ | — | — | pyembroidery |
| Exr | `.exr` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| ExtendedGemImg | `.ximg` | ✅ | ✅ | — | — | — | none |
| ExtendSuperHires | `.esh` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| EzArt | `.eza` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FacePainter | `.fpt`, `.fcp` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| FaceSaver | `.face`, `.fac` | ✅ | ✅ | — | — | — | none |
| FaceServer | `.fac`, `.face` | ✅ | ✅ | — | — | — | none |
| FalconFuckpaint | `.pi4`, `.pi7`, `.pi9` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FalconPaint | `.fpn` | ✅ | ✅ | — | — | — | none |
| FalconRes | `.frs` | ✅ | ✅ | — | — | — | none |
| FalloutFrm | `.frm`, `.fr0`, `.fr1`, `.fr2`, `.fr3`, `.fr4`, `.fr5` | ✅ | ✅ | ✅ | ✅ | — | none |
| Farbfeld | `.ff`, `.farbfeld` | ✅ | ✅ | — | — | — | ImageMagick |
| FastgraphPixelRun | `.prf` | ✅ | ✅ | — | — | — | none |
| FaxG3 | `.g3` | ✅ | ✅ | — | — | — | none |
| FaxMan | `.fmf` | ✅ | ✅ | — | — | — | none |
| Fbm | `.fbm` | ✅ | ✅ | — | — | — | XnView |
| Fff | `.fff` | ✅ | ✅ | — | — | — | XnView, ffmpeg |
| Ffli | `.ffli`, `.ffl` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Fif | `.fif`, `.fi`, `.fsm` | ✅ | ✅ | — | — | — | none |
| FigletFont | `.flf`, `.tlf` | ✅ | ✅ | ✅ | ✅ | — | none |
| FirstPublisher | `.art` | ✅ | ✅ | — | — | — | XnView |
| Fits | `.fits`, `.fit`, `.fts`, `.fz` | ✅ | ✅ | — | — | — | XnView |
| FitsDocument | `.fits`, `.fit`, `.fts` | ✅ | ✅ | — | ✅ | — | XnView |
| Fl32 | `.fl32` | ✅ | ✅ | — | — | — | ImageMagick |
| FlashImage | `.fi` | ✅ | ✅ | — | — | — | XnView |
| Fli | `.fli`, `.flc` | ✅ | ✅ | — | ✅ | — | XnView, ffmpeg |
| Fli64 | `.fli64` | ✅ | ✅ | — | — | — | none |
| FliDesigner | `.fd2` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FliDesigner2 | `.fd2` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FliEditor | `.fed` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Flif | `.flif` | ✅ | ✅ | — | — | — | none |
| FliGraph | `.flg`, `.bml`, `.fli` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Flimatic | `.flm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Flip64 | `.fbi` | ✅ | ✅ | — | — | — | none |
| FliProfi | `.fpr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Flir | `.csq`, `.fff` | ✅ | — | ✅ | ✅ | — | — |
| FlirFpf | `.fpf` | ✅ | — | ✅ | — | — | — |
| FloorDesigner | `.fge` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FmTowns | `.fmt` | ✅ | ✅ | — | — | — | none |
| FontasyGrafik | `.bsg` | ✅ | ✅ | — | — | — | none |
| FontCollection | `.ttc`, `.otc` | ✅ | ✅ | ✅ | ✅ | — | fontTools |
| FortronFxy | `.fxy`, `.f00`, `.f01`, `.f02` | ✅ | — | — | — | — | — |
| FotomanPixtura | `.pxn` | ✅ | — | ✅ | — | — | — |
| Fpx | `.fpx`, `.mix` | ✅ | ✅ | — | — | — | none |
| FreeHand | `.fhs` | ✅ | ✅ | — | — | — | none |
| FreeSurferMgh | `.mgh`, `.mgz`, `.mgh.gz` | ✅ | ✅ | ✅ | ✅ | — | nibabel |
| FremontFax | `.f96` | ✅ | ✅ | — | — | — | none |
| Fsh | `.fsh` | ✅ | ✅ | — | — | — | none |
| Fuckpaint | `.fp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Fuif | `.fuif` | ✅ | ✅ | ✅ | — | — | none |
| FullscreenKit | `.kid` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FunGraphicsMachine | `.fgs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FunnyPaint | `.fun` | ✅ | ✅ | ✅ | — | — | recoil2png |
| FunPainter | `.fp2`, `.fun` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| FunPhotor | `.fpr` | ✅ | ✅ | — | — | — | XnView, IrfanView |
| FuntasticPaint | `.fun8`, `.ftp` | ✅ | ✅ | — | — | — | none |
| FunWithArt | `.fwa` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| G9b | `.g9b` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Gaf | `.gaf` | ✅ | ✅ | — | — | — | none |
| GameBoyTile | `.2bpp`, `.cgb` | ✅ | ✅ | — | — | — | none |
| GammaFax | `.gmf` | ✅ | ✅ | — | — | — | none |
| GbaTile | `.4bpp`, `.gba` | ✅ | ✅ | — | — | — | none |
| Gbr | `.gbr` | ✅ | ✅ | — | — | — | XnView |
| Gd | `.gd` | ✅ | ✅ | ✅ | — | — | none |
| Gd2 | `.gd2` | ✅ | ✅ | — | — | — | none |
| GedPicture | `.ged` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GeGenesis | `.fre`, `.pd`, `.t1`, `.t2` | ✅ | ✅ | — | — | — | none |
| Gem | `.gem` | ✅ | ✅ | — | — | — | none |
| GemImg | `.img` | ✅ | ✅ | — | — | — | XnView |
| GeoPackage | `.gpkg` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| GeoPaint | `.geo` | ✅ | ✅ | — | — | — | none |
| GephardHires | `.ghg` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GfaPaint | `.gfp` | ✅ | ✅ | — | — | — | none |
| GfaRaytrace | `.sul` | ✅ | ✅ | — | — | — | none |
| Gif | `.gif`, `.giff`, `.bpr` | ✅ | ✅ | — | ✅ | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| Gigacad | `.gcd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GigaPaint | `.gih`, `.gig`, `.rpo` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Gim | `.gim` | ✅ | ✅ | ✅ | ✅ | — | none |
| GimpBrushPipe | `.gih` | ✅ | ✅ | ✅ | ✅ | — | GIMP |
| Gipl | `.gipl`, `.gipl.gz` | ✅ | ✅ | ✅ | ✅ | — | SimpleITK |
| Gnf | `.gnf` | ✅ | ✅ | ✅ | ✅ | — | none |
| GoDot4Bit | `.4bt`, `.4bit`, `.clp` | ✅ | ✅ | — | — | — | XnView |
| GodotTexture | `.ctex`, `.stex` | ✅ | ✅ | ✅ | — | — | none |
| GodPaint | `.gpn`, `.gdp`, `.god` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Gould | `.gould` | ✅ | ✅ | ✅ | — | — | none |
| Gpr | `.gpr` | ✅ | ✅ | ✅ | — | — | none |
| Grafix | `.grx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Graph2Font | `.g2f` | ✅ | ✅ | — | — | — | recoil2png |
| Graph2FontMch | `.mch` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Graph2FontScroll | `.vsc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Graphics10Plus | `.gr10p` | ✅ | ✅ | — | — | — | none |
| Graphics9Plus | `.gr9p` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GraphicsMaster | `.gms`, `.gm8` | ✅ | ✅ | — | — | — | none |
| GraphLogo | `.all` | ✅ | ✅ | — | — | — | recoil2png |
| GraphSaurus | `.sr5`, `.grs`, `.sr8`, `.srs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GraphSaurus6 | `.sr6` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GraphSaurus7 | `.sr7` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GraphSaurusInterlaced | `.sri` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GraspGl | `.gl` | ✅ | ✅ | — | — | — | none |
| GrassAsciiGrid | `.asc`, `.txt` | ✅ | ✅ | ✅ | — | — | GDAL |
| GrassSlideshow | `.hpm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| GreatPaint | `.gpt` | ✅ | ✅ | — | — | — | none |
| GrfBitmap | `.grf` | ✅ | ✅ | — | — | — | none |
| Grib | `.grib`, `.grb`, `.grib2`, `.grb2`, `.grib1`, `.grb1`, `.gb`, `.gb2` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| Grs16 | `.g16` | ✅ | ✅ | — | — | — | none |
| GrubFont | `.pf2` | ✅ | ✅ | ✅ | — | — | none |
| Gtf | `.gtf` | ✅ | ✅ | ✅ | ✅ | — | none |
| Gtx | `.gtx` | ✅ | ✅ | ✅ | ✅ | — | none |
| GunoldStc | `.stc` | ✅ | — | — | — | — | — |
| GunPaint | `.gun`, `.ifl` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Gvr | `.gvr` | ✅ | ✅ | — | — | — | none |
| GxfGrid | `.gxf` | ✅ | ✅ | ✅ | — | — | GDAL |
| Gxt | `.gxt` | ✅ | ✅ | ✅ | ✅ | — | none |
| HalfLifeMdl | `.mdltex` | ✅ | ✅ | — | — | — | none |
| HalfLifeModel | `.mdl` | ✅ | ✅ | — | — | — | XnView |
| HalfLifeSpr | `.spr` | ✅ | ✅ | ✅ | ✅ | — | none |
| HandyScanner | `.hs2` | ✅ | ✅ | — | — | — | recoil2png |
| HappyTap | `.tap` | ✅ | ✅ | — | — | — | none |
| HardColorMap | `.hcm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| HardInterlace | `.hip` | ✅ | ✅ | — | — | — | none |
| HasselbladFff | `.fff` | ✅ | — | ✅ | ✅ | — | — |
| HayesJtfax | `.jtf` | ✅ | ✅ | — | — | — | none |
| HcbEditor | `.hcb` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Hdf5 | `.h5`, `.hdf5`, `.he5`, `.nc` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| Hdr | `.hdr`, `.hdri`, `.rgbe`, `.xyze`, `.rad` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| Heif | `.heic`, `.heif`, `.avci`, `.avcs`, `.heics`, `.heifs`, `.hej2`, `.vvic` | ✅ | ✅ | ✅ | ✅ | — | ImageMagick, XnView, heif-dec, ffmpeg |
| HereticM32 | `.m32` | ✅ | ✅ | — | — | — | none |
| HereticM8 | `.m8` | ✅ | ✅ | — | — | — | XnView |
| Hf2 | `.hf2`, `.hfz`, `.hf2.gz` | ✅ | ✅ | ✅ | — | — | GDAL |
| HfImage | `.hf` | ✅ | ✅ | — | — | — | none |
| HiEddi | `.hed` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| HighResAtari | `.hra` | ✅ | ✅ | — | — | — | none |
| HighresMedium | `.hrm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| HighResST | `.hst`, `.hrs` | ✅ | ✅ | — | — | — | none |
| HinterGrundBild | `.hgb` | ✅ | ✅ | — | — | — | none |
| HiPicCreator | `.hpc`, `.aas` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Hips | `.hips`, `.hips1`, `.hips2` | ✅ | ✅ | ✅ | ✅ | — | none |
| HiresC64 | `.hir`, `.hbm`, `.hpi` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| HiResEditor | `.het`, `.rph` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| HiresFliCrest | `.hfc`, `.hfd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| HiresInterlaceFeniks | `.hlf`, `.hie` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Hireslace | `.hle` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| HiresManager | `.him` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| HomeworldLif | `.lif` | ✅ | ✅ | — | — | — | none |
| Hp48Grob | `.grb`, `.gro` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Hpgl | `.hpgl`, `.hgl`, `.hpg`, `.prn`, `.prt`, `.spl` | ✅ | ✅ | — | — | — | none |
| HpGrob | `.grob`, `.hp`, `.gro2`, `.gro4` | ✅ | ✅ | — | — | — | none |
| Hpi | `.hpi` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| Hru | `.hru` | ✅ | ✅ | — | — | — | XnView |
| Hrz | `.hrz` | ✅ | ✅ | ✅ | — | — | ImageMagick, XnView |
| Hta | `.hta` | ✅ | ✅ | — | ✅ | — | XnView, IrfanView |
| Hus | `.hus` | ✅ | ✅ | ✅ | — | — | pyembroidery |
| IbmKips | `.kps` | ✅ | ✅ | — | — | — | XnView |
| IcDraw | `.ibi`, `.ib3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Ice | `.irg`, `.ir2`, `.icn`, `.imn`, `.ipc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| IceDraw | `.idf` | ✅ | ✅ | ✅ | — | — | Ansilove |
| IcePcinPlus | `.ip2` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Icns | `.icns` | ✅ | ✅ | — | ✅ | — | XnView, IrfanView |
| Ico | `.ico` | ✅ | ✅ | — | ✅ | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| IconLibrary | `.icl` | ✅ | ✅ | — | ✅ | — | IrfanView |
| Ics | `.ics` | ✅ | ✅ | — | — | — | none |
| IffAcbm | `.acbm`, `.iff`, `.blk` | ✅ | ✅ | — | — | — | recoil2png, ffmpeg, IrfanView |
| IffAnim | `.anim` | ✅ | ✅ | — | — | — | ffmpeg |
| IffAnim8 | `.an8`, `.anim8` | ✅ | ✅ | — | — | — | ffmpeg |
| IffDctv | `.dctv` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| IffDeep | `.deep`, `.iff`, `.blk` | ✅ | ✅ | — | — | — | recoil2png, ffmpeg |
| IffDpan | `.dpan` | ✅ | ✅ | — | — | — | ffmpeg |
| IffHame | `.hame` | ✅ | ✅ | — | — | — | none |
| IffMultiPalette | `.mpl`, `.mpal` | ✅ | ✅ | — | — | — | ImageMagick |
| IffPbm | `.lbm`, `.pbm`, `.blk` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView, ffmpeg |
| IffRgb8 | `.rgb8`, `.iff`, `.blk` | ✅ | ✅ | — | — | — | recoil2png, ffmpeg |
| IffRgbn | `.rgbn`, `.iff`, `.blk` | ✅ | ✅ | — | — | — | recoil2png, ffmpeg |
| IffSham | `.sham` | ✅ | ✅ | — | — | — | recoil2png, ImageMagick, IrfanView |
| Ilbm | `.lbm`, `.ilbm`, `.iff`, `.blk`, `.ham`, `.ham6`, `.ham8`, `.256`, `.ap2`, `.beam`, `.dct`, `.dr`, `.mp`, `.bl1`, `.bl2`, `.bl3` | ✅ | ✅ | — | — | — | recoil2png, ImageMagick, XnView, IrfanView, ffmpeg |
| Im5Visilog | `.im5` | ✅ | ✅ | — | — | — | none |
| ImageLabBw | `.b&w`, `.b_w`, `.dit` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| ImageSysC64 | `.isc` | ✅ | ✅ | — | — | — | none |
| ImageSystem | `.ish`, `.ism` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Imagic | `.ic1`, `.ic2`, `.ic3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ImagicPaint | `.imp`, `.igp` | ✅ | ✅ | — | — | — | none |
| ImagicStack | `.hed`, `.img` | ✅ | ✅ | ✅ | ✅ | — | none |
| ImagingFax | `.g3n` | ✅ | ✅ | — | — | — | none |
| ImnetImage | `.imt` | ✅ | ✅ | — | — | — | XnView |
| InbroInb | `.inb` | ✅ | — | — | — | — | — |
| IndyPaint | `.ipn`, `.idy`, `.tru` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Ingr | `.cit`, `.itg` | ✅ | ✅ | — | — | — | none |
| InShape | `.iim` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Int95a | `.int` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Interfile | `.hv` | ✅ | ✅ | — | — | — | none |
| Interlace8 | `.int8` | ✅ | ✅ | — | — | — | none |
| InterlacedLogoEditor | `.ile` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| InterlaceGraphicsEditor | `.ige` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| InterlaceHiresEditor | `.ihe` | ✅ | ✅ | — | — | — | none |
| InterlaceLogoDesigner | `.ild` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| InterlaceStudio | `.ist` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| InterleafImage | `.iimg` | ✅ | ✅ | — | — | — | XnView |
| InterPainter | `.inp`, `.ing`, `.ins` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| InterPaintHi | `.iph`, `.hre` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| InterPaintMc | `.ipt`, `.lre` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Ioca | `.ica`, `.ioca`, `.ioc`, `.mod` | ✅ | ✅ | — | — | — | XnView |
| IPaint | `.ip` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Ipg | `.ipg` | ✅ | — | — | ✅ | — | — |
| Ipl | `.ipl` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| Ipsm | `.pan` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| IsgGrid | `.isg` | ✅ | ✅ | ✅ | — | — | GDAL |
| Isis3 | `.cub`, `.lbl` | ✅ | ✅ | — | ✅ | — | GDAL |
| Iss | `.iss` | ✅ | ✅ | — | — | — | XnView |
| It01 | `.fit` | ✅ | ✅ | — | — | — | none |
| Iwc | `.iwc` | ✅ | ✅ | ✅ | — | — | none |
| JanomeJpx | `.jpx` | ✅ | — | — | — | — | — |
| Jbig | `.jbg`, `.bie`, `.jbig` | ✅ | ✅ | — | — | — | none |
| Jbig2 | `.jb2`, `.jbig2` | ✅ | ✅ | — | — | — | none |
| Jef | `.jef` | ✅ | ✅ | ✅ | — | — | pyembroidery |
| JetGraphicsPlanner | `.jgp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| JigsawPicture | `.jig` | ✅ | ✅ | — | — | — | none |
| JigsawPuzzle | `.jig` | ✅ | ✅ | — | — | — | none |
| Jng | `.jng` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| Jnx | `.jnx` | ✅ | ✅ | — | ✅ | — | ImageMagick |
| JovianVi | `.vi` | ✅ | ✅ | — | — | — | XnView |
| Jpeg | `.jpg`, `.jpeg`, `.jpe`, `.jfif`, `.jps`, `.thm`, `.j`, `.jif`, `.fsy`, `.mph`, `.ncy`, `.frm` | ✅ | ✅ | — | — | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| Jpeg2000 | `.jp2`, `.j2k`, `.j2c`, `.jpx`, `.jpc`, `.jpf`, `.jpt`, `.jpm`, `.jph`, `.jhc` | ✅ | ✅ | — | — | — | ImageMagick, XnView, opj_decompress, ffmpeg |
| JpegLs | `.jls` | ✅ | ✅ | — | — | — | ffmpeg |
| JpegXl | `.jxl` | ✅ | ✅ | — | ✅ | — | ImageMagick, XnView, IrfanView, djxl, ffmpeg |
| JpegXr | `.jxr`, `.wdp`, `.hdp` | ✅ | ✅ | — | — | — | XnView |
| JpegXs | `.jxs`, `.jxsc` | ✅ | — | ✅ | — | — | — |
| JpegXt | `.jxt` | ✅ | ✅ | ✅ | — | — | none |
| JupiterAce | `.jac`, `.ace` | ✅ | ✅ | — | — | — | none |
| Kitty | `.kty`, `.kt4` | ✅ | ✅ | — | — | — | recoil2png |
| Koala | `.koa`, `.koala`, `.kla` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| KoalaCompressed | `.gg` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| KodakDc25 | `.k25` | ✅ | ✅ | — | — | — | XnView |
| KofaxKfx | `.kfx` | ✅ | ✅ | — | — | — | none |
| Kontron | `.img` | ✅ | ✅ | ✅ | ✅ | — | none |
| Kqp | `.kqp` | ✅ | ✅ | — | — | — | XnView |
| Krita | `.kra` | ✅ | ✅ | — | — | — | none |
| Kro | `.kro` | ✅ | ✅ | ✅ | — | — | GDAL |
| Ksm | `.ksm` | ✅ | — | — | — | — | — |
| KssPaint | `.kss` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Ktx | `.ktx`, `.ktx2` | ✅ | ✅ | ✅ | ✅ | — | none |
| LabEyeIm | `.im` | ✅ | ✅ | ✅ | ✅ | — | none |
| LarkaObjectEditor | `.leo` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| LaserData | `.lda` | ✅ | ✅ | — | — | — | XnView |
| LastWordFont | `.f80` | ✅ | ✅ | — | — | — | recoil2png |
| LdPic | `.bbg` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| LeicaLif | `.lif`, `.lof`, `.xlef`, `.xlif`, `.xlcf` | ✅ | ✅ | ✅ | ✅ | — | liffile |
| Lepton | `.lep` | ✅ | ✅ | ✅ | — | — | none |
| Leveller | `.ter` | ✅ | ✅ | ✅ | — | — | GDAL |
| Liff | `.liff` | ✅ | ✅ | — | ✅ | — | none |
| LightWorkImage | `.lwi` | ✅ | ✅ | — | — | — | none |
| LispMachineBitmap | `.lispm` | ✅ | ✅ | ✅ | — | — | none |
| LithTechDtx | `.dtx` | ✅ | ✅ | ✅ | ✅ | — | none |
| LogoPainter | `.lp3` | ✅ | ✅ | — | — | — | recoil2png |
| LogoSys | `.sys`, `.logo` | ✅ | ✅ | — | — | — | none |
| Lottie | `.lottie`, `.json` | ✅ | ✅ | ✅ | ✅ | — | none |
| LotusManuscript | `.bit`, `.rle` | ✅ | ✅ | ✅ | — | — | none |
| Lss16 | `.lss`, `.16` | ✅ | ✅ | — | — | — | XnView |
| LucasFilm | `.lff` | ✅ | ✅ | — | — | — | none |
| LudekMaker | `.ldm` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| LuraDocument | `.ldf` | ✅ | ✅ | ✅ | ✅ | — | none |
| LuraWave | `.lwf` | ✅ | ✅ | ✅ | — | — | none |
| LViewPro | `.lvp` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| Lytro | `.lfp`, `.lfr` | ✅ | — | ✅ | ✅ | — | — |
| MacPaint | `.mac`, `.macp`, `.pntg`, `.pnt`, `.paint`, `.mpnt` | ✅ | ✅ | — | — | — | recoil2png, ImageMagick, IrfanView |
| MacResource | `.rsrc` | ✅ | ✅ | ✅ | ✅ | — | Deark |
| MadDesigner | `.mbg` | ✅ | ✅ | — | — | — | recoil2png |
| MadStudio | `.an4`, `.an2`, `.an5`, `.gr1`, `.gr2` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MadStudioMissile | `.msl` | ✅ | ✅ | — | — | — | none |
| MadStudioTile | `.tl4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Mag | `.mag`, `.mki` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MagicDraw | `.shr` | ✅ | ✅ | ✅ | — | — | recoil2png |
| MagickText | `.txt` | ✅ | ✅ | ✅ | ✅ | — | ImageMagick |
| MagicPainter | `.mgp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Mamut | `.rys` | ✅ | ✅ | — | — | — | recoil2png |
| MapletownMl1 | `.ml1` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MapletownMx1 | `.mx1` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MapletownNl3 | `.nl3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MasterSystemTile | `.sms`, `.gg` | ✅ | ✅ | — | — | — | none |
| MatLab | `.mat` | ✅ | ✅ | — | — | — | ImageMagick |
| MawWareTexture | `.mtx` | ✅ | ✅ | — | — | — | XnView |
| MayaIff | `.iff`, `.maya`, `.tdi` | ✅ | ✅ | — | — | — | XnView |
| MbTiles | `.mbtiles` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| McPainter | `.mcp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Mcs | `.mcs` | ✅ | ✅ | — | — | — | none |
| Mda | `.mda` | ✅ | ✅ | — | — | — | none |
| Mdp | `.mdp` | ✅ | ✅ | — | — | — | none |
| MegaluxFrame | `.frm` | ✅ | ✅ | — | — | — | XnView |
| MegaPaint | `.bld` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| MetaImage | `.mha`, `.mhd` | ✅ | ✅ | — | — | — | none |
| MetaMorphStk | `.stk` | ✅ | ✅ | — | ✅ | — | none |
| MetaRaster | `.mrf` | ✅ | ✅ | — | ✅ | — | GDAL |
| MgrBitmap | `.mgr` | ✅ | ✅ | — | — | — | XnView |
| MicroDesignCut | `.cut` | ✅ | ✅ | — | — | — | none |
| MicroDesignGrf | `.grf` | ✅ | ✅ | — | — | — | none |
| MicroDynamicsMars | `.pbt` | ✅ | ✅ | — | — | — | XnView |
| MicroIllustrator | `.mil` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| MicroIllustratorA8 | `.mia` | ✅ | ✅ | — | — | — | none |
| MicroPainter8 | `.mpt8`, `.mp8` | ✅ | ✅ | — | — | — | none |
| Miff | `.miff`, `.mif` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| Minc | `.mnc`, `.mnc2`, `.mnc.gz` | ✅ | ✅ | ✅ | ✅ | — | nibabel |
| MiniPaint | `.mg` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MinoltaRd175 | `.mdc` | ✅ | — | ✅ | — | — | — |
| MitsubishiMit | `.mit` | ✅ | — | — | — | — | — |
| Mlt | `.mlt` | ✅ | ✅ | — | — | — | none |
| Mng | `.mng` | ✅ | ✅ | — | ✅ | — | ImageMagick, XnView, ffmpeg |
| MobileFax | `.rfa` | ✅ | ✅ | — | — | — | none |
| MobyDick | `.mby`, `.mbd` | ✅ | ✅ | — | — | — | none |
| MonoMagic | `.mon` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| MonoStar | `.obj` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MovieMakerBackground | `.bkg` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Mpc | `.mpc` | ✅ | ✅ | — | ✅ | — | none |
| Mpo | `.mpo` | ✅ | ✅ | — | ✅ | — | ImageMagick, XnView, IrfanView, ffmpeg |
| Mrc | `.mrc`, `.map` | ✅ | ✅ | — | — | — | none |
| Mrf | `.mrf` | ✅ | ✅ | — | — | — | XnView |
| MrSid | `.sid` | ✅ | — | ✅ | — | — | — |
| MrTrix | `.mif`, `.mih`, `.mif.gz` | ✅ | ✅ | ✅ | ✅ | — | MRtrix3 |
| Mrw | `.mrw` | ✅ | ✅ | — | — | — | none |
| Msp | `.msp` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView, ffmpeg |
| Msx | `.sc2`, `.sc5`, `.sc7`, `.sc8`, `.ge7`, `.ge8` | ✅ | ✅ | — | — | — | none |
| MsxFont | `.fnt`, `.mft` | ✅ | ✅ | — | — | — | none |
| MsxGl16 | `.gl5`, `.sh5`, `.gl7`, `.sh7` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxGl6 | `.gl6`, `.sh6`, `.stp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxGl8 | `.gl8`, `.sh8` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxGlYjk | `.glc`, `.gls`, `.shc`, `.gla`, `.glb`, `.sha`, `.shb` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxMig | `.mig` | ✅ | ✅ | — | — | — | none |
| MsxScc | `.scc`, `.yjk` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxScreen10 | `.sca`, `.scb` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxScreen2 | `.sc2`, `.grp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxScreen3 | `.sc3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxScreen4 | `.sc4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxScreen5 | `.sc5`, `.ge5` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxScreen6 | `.sc6` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxScreen8 | `.sc8` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MsxSprite | `.spt` | ✅ | ✅ | — | — | — | none |
| MsxVideo | `.mvi` | ✅ | ✅ | — | — | — | none |
| MsxView | `.mvw`, `.msv` | ✅ | ✅ | — | — | — | none |
| Mtv | `.mtv`, `.pic` | ✅ | ✅ | — | — | — | ImageMagick |
| MuifliEditor | `.muf`, `.mui`, `.mup` | ✅ | ✅ | — | — | — | none |
| MultiLaceEditor | `.mle` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| MultiPainter | `.mpt`, `.mlt64` | ✅ | ✅ | — | — | — | none |
| MultiPalettePicture | `.mpp` | ✅ | ✅ | — | — | — | none |
| NadconGrid | `.los`, `.las`, `.geo`, `.94` | ✅ | ✅ | ✅ | — | — | GDAL |
| NasaRasterMetafile | `.rm` | ✅ | ✅ | — | ✅ | — | none |
| Ncer | `.ncer` | ✅ | ✅ | — | ✅ | — | none |
| Ncgr | `.ncgr` | ✅ | ✅ | — | — | — | none |
| Nclr | `.nclr` | ✅ | ✅ | — | — | — | none |
| NcrImage | `.ncr` | ✅ | ✅ | — | — | — | XnView |
| Nd2 | `.nd2` | ✅ | ✅ | ✅ | ✅ | — | none |
| NdsTexture | `.nbfs`, `.nds` | ✅ | ✅ | — | — | — | none |
| NeoBookCartoon | `.car` | ✅ | ✅ | — | — | — | XnView, IrfanView |
| Neochrome | `.neo` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| NeoGeoPocket | `.ngp`, `.ngpc` | ✅ | ✅ | — | — | — | none |
| NeoGeoSprite | `.spr` | ✅ | ✅ | — | — | — | none |
| NeroCoverDesigner | `.cde`, `.nct`, `.ncd` | ✅ | ✅ | — | — | — | XnView, IrfanView |
| NesChr | `.chr` | ✅ | ✅ | — | — | — | none |
| NetCdf | `.nc`, `.cdf` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| Netpbm | `.pbm`, `.pgm`, `.ppm`, `.pnm`, `.pam`, `.ppma`, `.rpbm`, `.rpgm`, `.rppm`, `.rpnm` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| NewsRoom | `.nsr`, `.ph`, `.bn` | ✅ | ✅ | — | — | — | XnView |
| Nfo | `.nfo`, `.diz` | ✅ | ✅ | — | — | — | Ansilove |
| Nhdr | `.nhdr` | ✅ | ✅ | — | — | — | none |
| Nia | `.nia` | ✅ | ✅ | ✅ | ✅ | — | none |
| Nie | `.nie` | ✅ | ✅ | — | — | — | none |
| Nifti | `.nii` | ✅ | ✅ | — | — | — | none |
| Nifti2 | `.nii` | ✅ | ✅ | — | — | — | none |
| Nifti2Gzip | `.nii.gz` | ✅ | ✅ | — | — | — | none |
| NiftiGzip | `.nii.gz` | ✅ | ✅ | — | — | — | none |
| NiftiPair | `.hdr`, `.img` | ✅ | ✅ | — | — | — | none |
| NistIHead | `.nst` | ✅ | ✅ | — | — | — | none |
| Nitf | `.ntf`, `.nitf`, `.nsf` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| NoaaBGrid | `.b` | ✅ | ✅ | ✅ | — | — | GDAL |
| NokiaGroupGraphics | `.ngg` | ✅ | ✅ | — | — | — | none |
| NokiaLogo | `.nol`, `.ngg` | ✅ | ✅ | — | — | — | XnView |
| NokiaNlm | `.nlm` | ✅ | ✅ | — | — | — | XnView |
| NokiaOperatorLogo | `.nol` | ✅ | ✅ | — | — | — | XnView |
| NokiaPictureMessage | `.npm` | ✅ | ✅ | — | — | — | none |
| NokiaStartupLogo | `.nsl` | ✅ | ✅ | ✅ | — | — | none |
| Nrrd | `.nrrd`, `.nhdr` | ✅ | ✅ | — | — | — | none |
| Nsbtx | `.nsbtx`, `.btx` | ✅ | ✅ | ✅ | ✅ | — | none |
| Nscr | `.nscr` | ✅ | ✅ | — | — | — | none |
| Ntv2Grid | `.gsb` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| NufliEditor | `.nuf`, `.nup` | ✅ | ✅ | — | — | — | none |
| OazFax | `.oaz`, `.xfx` | ✅ | ✅ | — | — | — | none |
| OcpArtStudioWindow | `.win` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| OcsPics | `.ocs` | ✅ | ✅ | — | — | — | none |
| OdFontEditor | `.odf` | ✅ | ✅ | — | — | — | recoil2png |
| Ofm | `.ofm` | ✅ | — | ✅ | — | — | — |
| Oil | `.oil` | ✅ | ✅ | — | — | — | none |
| OlicomFax | `.ofx` | ✅ | ✅ | — | — | — | none |
| Olpc565 | `.565` | ✅ | ✅ | — | — | — | none |
| OpenDocumentDrawing | `.odg`, `.otg`, `.fodg`, `.sxd`, `.std` | ✅ | ✅ | ✅ | ✅ | — | LibreOffice |
| OpenRaster | `.ora` | ✅ | ✅ | — | — | — | ImageMagick |
| OpenTypeCff | `.otf` | ✅ | ✅ | ✅ | — | — | fontTools |
| Optocat | `.abs` | ✅ | ✅ | — | — | — | XnView |
| Oric | `.oric`, `.tap` | ✅ | ✅ | — | — | — | none |
| Otb | `.otb` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| PabloPaint | `.pa3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Pagefox | `.pfx` | ✅ | ✅ | — | — | — | none |
| PaintMagic | `.pmg` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PaintPro | `.ppro` | ✅ | ✅ | — | — | — | none |
| PaintShop | `.da4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PaintShopBrowser | `.jbf` | ✅ | ✅ | — | ✅ | — | XnView |
| PaintShopCompressed | `.psc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Palm | `.palm`, `.pdb` | ✅ | ✅ | — | — | — | none |
| PalmImageViewer | `.pdb` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| PalmPdb | `.pdb` | ✅ | ✅ | — | — | — | none |
| Paradox | `.mcpp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ParRec | `.par` | ✅ | ✅ | ✅ | ✅ | — | nibabel |
| Pat | `.pat` | ✅ | ✅ | — | — | — | XnView |
| Pax | `.pax` | ✅ | ✅ | — | — | — | none |
| Pc88 | `.pc8` | ✅ | ✅ | — | — | — | none |
| Pc98Ebd | `.ebd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PcBoard | `.pcb` | ✅ | ✅ | ✅ | — | — | Ansilove |
| Pcd | `.pcd` | ✅ | ✅ | — | — | — | ffmpeg |
| Pcds | `.pcds` | ✅ | ✅ | — | — | — | none |
| PcEngineTile | `.pce` | ✅ | ✅ | — | — | — | none |
| PcfFont | `.pcf`, `.pcf.gz` | ✅ | ✅ | ✅ | — | — | none |
| Pcl | `.pcl`, `.prn` | ✅ | ✅ | — | — | — | none |
| Pco16Bit | `.b16` | ✅ | ✅ | — | — | — | none |
| PcPaint | `.pic`, `.clp`, `.sim` | ✅ | ✅ | — | — | — | XnView, ffmpeg |
| PcpBitmap | `.pcp` | ✅ | ✅ | — | — | — | none |
| PcScreenFont | `.psf`, `.psfu`, `.psf.gz`, `.psfu.gz` | ✅ | ✅ | ✅ | — | — | none |
| Pcx | `.pcx`, `.pcc`, `.fcx`, `.bmg`, `.ibg` | ✅ | ✅ | — | — | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| Pdf | `.pdf` | ✅ | ✅ | — | ✅ | — | ImageMagick, Ghostscript |
| Pdn | `.pdn` | ✅ | ✅ | — | — | — | none |
| Pds | `.pds`, `.lbl` | ✅ | ✅ | — | — | — | none |
| Pds4 | `.xml`, `.lblx` | ✅ | ✅ | ✅ | ✅ | — | GDAL |
| Pec | `.pec` | ✅ | ✅ | ✅ | ✅ | — | pyembroidery |
| PeResource | `.exe`, `.dll`, `.ocx`, `.scr`, `.cpl` | ✅ | ✅ | — | ✅ | — | none |
| PerfectPix | `.pph` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Pes | `.pes` | ✅ | ✅ | — | — | — | none |
| PetDraw | `.pdr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PetsciiBot | `.pbot` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PfaffMax | `.max` | ✅ | — | — | — | — | — |
| PfaffPcm | `.pcm` | ✅ | ✅ | — | — | — | none |
| PfaffPcs | `.pcs`, `.pcd`, `.pcq` | ✅ | ✅ | — | — | — | none |
| Pfm | `.pfm` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| Pfs | `.pfs` | ✅ | ✅ | — | ✅ | — | none |
| Pgf | `.pgf` | ✅ | ✅ | ✅ | — | — | none |
| PgmYuv | `.pgmyuv` | ✅ | ✅ | — | — | — | ffmpeg |
| Pgx | `.pgx` | ✅ | ✅ | — | — | — | ImageMagick, ffmpeg |
| PhaseOne | `.iiq`, `.cap`, `.eip` | ✅ | — | ✅ | — | — | — |
| Phb | `.phb` | ✅ | — | — | — | — | — |
| Phc | `.phc` | ✅ | — | — | — | — | — |
| Phm | `.phm` | ✅ | ✅ | — | — | — | ImageMagick, ffmpeg |
| PhotoChrome | `.pcf`, `.phc` | ✅ | ✅ | — | — | — | none |
| PhotoChromePcs | `.pcs` | ✅ | ✅ | — | — | — | recoil2png |
| PhotoLine | `.pld` | ✅ | ✅ | — | — | — | IrfanView |
| PhotoPaint | `.cpt` | ✅ | ✅ | — | — | — | none |
| PhotoParade | `.php` | ✅ | ✅ | — | ✅ | — | XnView, ffmpeg |
| PhotoshopBrush | `.abr` | ✅ | ✅ | ✅ | ✅ | — | GIMP |
| PhotoStudio | `.psf` | ✅ | ✅ | — | — | — | IrfanView |
| PhotoSuiteProject | `.pzp` | ✅ | ✅ | — | — | — | XnView |
| Pi | `.pi` | ✅ | ✅ | — | — | — | none |
| Pic2 | `.p2` | ✅ | ✅ | — | — | — | none |
| Picasso | `.pic0` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Picasso64 | `.p64`, `.fly` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Pict | `.pict`, `.pct`, `.pict2`, `.bum`, `.x` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| PictureEditor | `.ped` | ✅ | ✅ | — | — | — | none |
| PictureGearPocket | `.prc` | ✅ | ✅ | — | — | — | none |
| PicturePublisher | `.pp5` | ✅ | ✅ | — | — | — | none |
| PicturePublisher4 | `.pp4` | ✅ | ✅ | — | — | — | XnView |
| PicWorks | `.pwk`, `.pws` | ✅ | ✅ | — | — | — | none |
| PixarRib | `.pxr`, `.pixar`, `.picio` | ✅ | ✅ | — | — | — | none |
| PixArt | `.pix` | ✅ | ✅ | ✅ | — | — | recoil2png |
| Pixel64 | `.px64`, `.px` | ✅ | ✅ | — | — | — | none |
| PixelPerfect | `.pp`, `.ppp` | ✅ | ✅ | — | — | — | none |
| PixelPowerCollage | `.i17`, `.i18`, `.ib7`, `.if9` | ✅ | ✅ | — | — | — | none |
| Pixia | `.pxa`, `.pxs` | ✅ | ✅ | — | — | — | XnView |
| Pixibox | `.pxb` | ✅ | ✅ | — | — | — | XnView |
| Pkm | `.pkm` | ✅ | ✅ | — | — | — | none |
| Pl4Picture | `.pl4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PlaybackBitmapSequence | `.bms` | ✅ | ✅ | — | — | — | XnView |
| PlotMaker | `.plt`, `.plm2` | ✅ | ✅ | — | — | — | none |
| PmBitmap | `.pm1`, `.pm2`, `.pm3`, `.pm4` | ✅ | ✅ | — | — | — | none |
| PmgDesigner | `.pmd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PmView | `.pm` | ✅ | ✅ | — | — | — | XnView |
| Png | `.png`, `.frm` | ✅ | ✅ | — | — | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| PntrFalcon | `.pnf`, `.pfl` | ✅ | ✅ | — | — | — | none |
| PocketPc2bp | `.2bp` | ✅ | ✅ | — | — | — | none |
| PocketPcTheme | `.tsk` | ✅ | ✅ | — | — | — | XnView, IrfanView |
| PortfolioGraphics | `.pgf`, `.pgc` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Portrait | `.cvp` | ✅ | ✅ | — | — | — | XnView |
| PostScript | `.ps`, `.ps1`, `.ps2`, `.ps3`, `.eps`, `.epsf`, `.epsi`, `.epi`, `.prn`, `.pdx` | ✅ | ✅ | — | — | — | Ghostscript |
| PowerGraphics | `.pgr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| PowerPoint | `.ppt`, `.pps`, `.pot`, `.pptx`, `.ppsx`, `.potx`, `.pptm`, `.ppsm`, `.potm` | ✅ | ✅ | — | ✅ | — | XnView, IrfanView |
| PrincetonSpe | `.spe` | ✅ | ✅ | ✅ | ✅ | — | none |
| PrinterPageSegment | `.pse`, `.psg` | ✅ | ✅ | — | — | — | XnView |
| Printfox | `.gb` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| PrintfoxPagefox | `.bs`, `.pg` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| PrintMaster | `.pm` | ✅ | ✅ | — | — | — | none |
| PrintShop | `.psa`, `.psb` | ✅ | ✅ | — | — | — | none |
| PrintShopIcon | `.psf` | ✅ | ✅ | — | — | — | recoil2png |
| PrintTechnik | `.hir` | ✅ | ✅ | — | — | — | none |
| PrismPaint | `.pnt`, `.tpi` | ✅ | ✅ | — | — | — | none |
| Prisms | `.pri`, `.lff` | ✅ | ✅ | — | — | — | XnView |
| Procreate | `.procreate` | ✅ | ✅ | ✅ | — | — | none |
| ProfiGrf | `.grf` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Ps2Txc | `.txc` | ✅ | ✅ | — | — | — | none |
| Psb | `.psb` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView |
| Psd | `.psd`, `.pdd` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView, ffmpeg |
| PsionPic | `.pic`, `.icn`, `.ch3` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Psp | `.psp`, `.pspimage`, `.tub`, `.psptube`, `.pspbrush`, `.pspframe`, `.pfr`, `.pspmask`, `.msk`, `.pspt`, `.tex` | ✅ | ✅ | — | — | — | XnView |
| Ptif | `.ptif`, `.ptiff` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView, ffmpeg |
| PublicPainter | `.cmp` | ✅ | ✅ | — | — | — | recoil2png |
| Pvr | `.pvr` | ✅ | ✅ | — | — | — | none |
| PvrLegacy | `.pvr` | ✅ | ✅ | ✅ | ✅ | — | none |
| Pwc | `.pwc` | ✅ | ✅ | ✅ | — | — | none |
| PwgRaster | `.pwg` | ✅ | ✅ | ✅ | ✅ | — | libcups |
| Q0 | `.q0` | ✅ | ✅ | — | — | — | none |
| QdvImage | `.qdv` | ✅ | ✅ | ✅ | — | — | XnView |
| Qoi | `.qoi` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView, ffmpeg |
| Qoir | `.qoir` | ✅ | ✅ | ✅ | — | — | none |
| Qrt | `.qrt` | ✅ | ✅ | — | — | — | none |
| Qtif | `.qtif`, `.qti` | ✅ | ✅ | — | — | — | none |
| QuakeLmp | `.lmp` | ✅ | ✅ | — | — | — | none |
| QuakeMip | `.mip` | ✅ | ✅ | — | — | — | none |
| QuakeSpr | `.spr` | ✅ | ✅ | — | — | — | none |
| QuantelVpb | `.vpb` | ✅ | ✅ | — | — | — | none |
| QuantumPaint | `.pbx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| QuickTake | `.qtk` | ✅ | — | ✅ | — | — | — |
| RagD | `.rag`, `.ragc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| RagePaint | `.rge` | ✅ | ✅ | — | — | — | none |
| RainbowPainter | `.rp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| RamBrandt | `.rm0`, `.rm1`, `.rm2`, `.rm3`, `.rm4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| RawGreyscale | `.gry`, `.grey`, `.raw` | ✅ | ✅ | — | — | — | XnView |
| RawWorkshop | `.rwl`, `.rwh` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| RedStormRsb | `.rsb` | ✅ | ✅ | — | — | — | none |
| Rembrandt | `.tcp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Rgf | `.rgf` | ✅ | ✅ | — | — | — | none |
| RicohFax | `.ric`, `.001` | ✅ | ✅ | — | — | — | XnView |
| RicohIs30 | `.pig` | ✅ | ✅ | — | — | — | XnView |
| RicohJ6i | `.j6i` | ✅ | ✅ | — | — | — | ffmpeg, IrfanView |
| RiscOsSprite | `.spr`, `.ros` | ✅ | ✅ | — | — | — | none |
| Rla | `.rla`, `.rlb`, `.rpf` | ✅ | ✅ | — | — | — | none |
| Rlc2 | `.rlc` | ✅ | ✅ | — | — | — | none |
| RockyInterlace | `.rip` | ✅ | ✅ | — | — | — | none |
| RunPaint | `.rpm` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| Sai | `.sai` | ✅ | ✅ | ✅ | — | — | none |
| Sai2 | `.sai2` | ✅ | ✅ | ✅ | — | — | none |
| SamarHiresMap | `.shc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SamCoupe | `.sam` | ✅ | ✅ | — | — | — | none |
| SamCoupeLce | `.lce` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SamCoupeMode4 | `.ss4`, `.scs4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SamCoupeScreen | `.ss1`, `.ss2`, `.ss3` | ✅ | ✅ | — | — | — | recoil2png |
| SamCoupeSsx | `.ssx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SaracenPaint | `.sar` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SbigCcd | `.st4`, `.stx`, `.st5`, `.st6`, `.st7`, `.st8` | ✅ | ✅ | — | — | — | none |
| SciFax | `.scf` | ✅ | ✅ | — | — | — | none |
| ScitexCt | `.sct`, `.ct`, `.ch` | ✅ | ✅ | — | — | — | ImageMagick |
| ScreenBlaster | `.sbl` | ✅ | ✅ | — | — | — | none |
| ScreenMaker | `.smk` | ✅ | ✅ | — | — | — | XnView |
| Sdg | `.sdg` | ✅ | ✅ | — | ✅ | — | none |
| Sdt | `.sdt` | ✅ | ✅ | — | — | — | none |
| SeattleFilmWorks | `.sfw`, `.pwp` | ✅ | ✅ | — | — | — | none |
| SecondNatureSlideShow | `.cat` | ✅ | ✅ | — | ✅ | — | ffmpeg |
| SecretPhotos | `.xp0` | ✅ | ✅ | — | — | — | ffmpeg |
| SegaGenTile | `.gen`, `.sgd` | ✅ | ✅ | — | — | — | none |
| SegaSj1 | `.sj1` | ✅ | ✅ | — | — | — | none |
| SemiGraphicLogo | `.sge` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SeqImage | `.seq` | ✅ | ✅ | — | — | — | none |
| SeriousTexture | `.tex`, `.tbn` | ✅ | ✅ | — | ✅ | — | none |
| SeuckSprites | `.a` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SevenuP | `.sev` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Sew | `.sew` | ✅ | — | ✅ | — | — | — |
| Sf3 | `.sf3` | ✅ | ✅ | — | — | — | ImageMagick |
| Sff | `.sff` | ✅ | ✅ | — | — | — | none |
| Sgi | `.sgi`, `.rgb`, `.bw`, `.iris`, `.rgba`, `.inta` | ✅ | ✅ | — | — | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| ShapeTableFileType | `.shp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SharpX68k | `.x68`, `.x68k` | ✅ | ✅ | — | — | — | none |
| ShfXlEdit | `.shx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Shv | `.shv` | ✅ | — | — | — | — | — |
| SiemensBmx | `.bmx` | ✅ | ✅ | — | — | — | none |
| SifImage | `.sif` | ✅ | ✅ | — | — | — | none |
| Sigdem | `.sigdem` | ✅ | ✅ | ✅ | — | — | GDAL |
| SinarSti | `.sti` | ✅ | — | ✅ | ✅ | — | — |
| SinbadSlideshow | `.ssb` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SinclairBasic | `.p` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Sixel | `.six`, `.sixel` | ✅ | ✅ | — | — | — | none |
| Skantek | `.skn` | ✅ | ✅ | — | — | — | XnView |
| SketchPaddles | `.skp` | ✅ | ✅ | — | — | — | recoil2png |
| SmartFax | `.smf`, `.001` | ✅ | ✅ | — | — | — | none |
| SmartST | `.sst`, `.sst2` | ✅ | ✅ | — | — | — | none |
| SnesTile | `.sfc`, `.snes` | ✅ | ✅ | — | — | — | none |
| Sng | `.sng` | ✅ | ✅ | ✅ | — | — | none |
| SoftImage | `.pic`, `.si` | ✅ | ✅ | — | — | — | XnView |
| SoftwareAutomation | `.sag`, `.swa` | ✅ | ✅ | — | — | — | none |
| SonyArq | `.arq` | ✅ | — | ✅ | — | — | — |
| SonyMavica | `.411` | ✅ | ✅ | — | — | — | none |
| SonyPmp | `.pmp` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| Source2Texture | `.vtex_c` | ✅ | — | ✅ | ✅ | — | — |
| SpcPainter | `.spp`, `.spc2` | ✅ | ✅ | — | — | — | none |
| SpeccyExtended | `.sxg` | ✅ | ✅ | — | — | — | none |
| SpecScii | `.zxs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Spectrum512 | `.spu` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Spectrum512Comp | `.spc` | ✅ | ✅ | — | — | — | none |
| Spectrum512Ext | `.spx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Spectrum512Smoosh | `.sps` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SpeederFalcon | `.spf` | ✅ | ✅ | — | — | — | none |
| Spider | `.spi`, `.spider` | ✅ | ✅ | ✅ | ✅ | — | none |
| Spiff | `.spf`, `.spiff` | ✅ | ✅ | — | — | — | none |
| SpookySpritesFalcon | `.tre` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SpotImage | `.dat` | ✅ | ✅ | — | — | — | none |
| Sprite64 | `.s64`, `.spr64` | ✅ | ✅ | — | — | — | none |
| SpriteMaster | `.spr` | ✅ | ✅ | ✅ | — | — | none |
| SpritePad | `.spd` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SpxEmbroidery | `.spx` | ✅ | — | — | — | — | — |
| SriSun | `.ssi` | ✅ | ✅ | — | — | — | XnView |
| SrtmHgt | `.hgt`, `.hgts`, `.swb`, `.hgt.gz`, `.hgt.zip`, `.raw.zip` | ✅ | ✅ | ✅ | — | — | GDAL |
| Stad | `.pac` | ✅ | ✅ | — | — | — | recoil2png, XnView |
| StarCraftGrp | `.grp` | ✅ | ✅ | ✅ | ✅ | — | none |
| StarPainter | `.gr`, `.cs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| StarPainterFont | `.zs` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| StelaRaw | `.hsi` | ✅ | ✅ | — | — | — | none |
| Stellar | `.stl` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Stj | `.stj` | ✅ | ✅ | ✅ | ✅ | — | none |
| StosBank | `.mbk`, `.pac` | ✅ | ✅ | ✅ | ✅ | — | none |
| StosDaj | `.daj` | ✅ | ✅ | ✅ | — | — | none |
| StosPp1 | `.pp1` | ✅ | ✅ | ✅ | — | — | none |
| StosPp2 | `.pp2` | ✅ | ✅ | ✅ | — | — | none |
| StosPp3 | `.pp3` | ✅ | ✅ | ✅ | — | — | none |
| StTrueColor | `.stc` | ✅ | ✅ | — | — | — | none |
| SunIcon | `.icon`, `.pr` | ✅ | ✅ | — | — | — | XnView |
| SunRaster | `.ras`, `.sun`, `.rast`, `.rs`, `.sr` | ✅ | ✅ | — | — | — | ImageMagick, ffmpeg |
| SuperHires | `.shi` | ✅ | ✅ | — | — | — | none |
| SuperHiresEditor | `.she` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SuperHiresEditor1 | `.sh1` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SuperHiresEditor2 | `.sh2` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SuperHiresFli | `.shf` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SuperHiresStudio | `.shs` | ✅ | ✅ | — | — | — | recoil2png |
| Surfer6Grid | `.grd` | ✅ | ✅ | ✅ | — | — | GDAL |
| Surfer7Grid | `.grd` | ✅ | ✅ | ✅ | — | — | GDAL |
| SurferAsciiGrid | `.grd` | ✅ | ✅ | ✅ | — | — | GDAL |
| Svg | `.svg` | ✅ | ✅ | — | — | — | ImageMagick, ffmpeg, LibreOffice |
| Svgz | `.svgz` | ✅ | ✅ | — | — | — | ImageMagick, ffmpeg, LibreOffice |
| SyberiaTexture | `.syj` | ✅ | ✅ | — | — | — | XnView |
| SymbianMbm | `.mbm` | ✅ | ✅ | — | — | — | XnView |
| SymbOsGraphic | `.sgx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| SyntheticArts | `.srt` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Synu | `.synu`, `.syn` | ✅ | ✅ | — | — | — | XnView |
| Taac | `.vff`, `.taac`, `.suniff` | ✅ | ✅ | — | — | — | none |
| TajimaTbf | `.tbf` | ✅ | ✅ | — | — | — | pyembroidery |
| TaquartInterlace | `.tip` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| TealPaint | `.pdb` | ✅ | ✅ | ✅ | ✅ | — | none |
| TechnicolorDream | `.lum` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| TeliFax | `.mh` | ✅ | ✅ | — | — | — | none |
| Terragen | `.ter` | ✅ | ✅ | ✅ | — | — | GDAL |
| Tex0 | `.tex0`, `.brtex` | ✅ | ✅ | ✅ | — | — | none |
| TexGenericFont | `.gf` | ✅ | ✅ | ✅ | — | — | none |
| TexPackedFont | `.pk` | ✅ | ✅ | ✅ | — | — | none |
| TextureEditorMikey | `.txe` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| TextureMaker0 | `.tx0` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Tg4 | `.tg4` | ✅ | ✅ | — | — | — | none |
| Tga | `.tga`, `.vda`, `.icb`, `.vst`, `.bpx`, `.targa`, `.ivb` | ✅ | ✅ | — | — | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| TheDrawFont | `.tdf` | ✅ | ✅ | ✅ | ✅ | — | none |
| Thomson | `.map` | ✅ | ✅ | — | — | — | none |
| Ti92Picture | `.92i`, `.89i`, `.9xi`, `.v2i` | ✅ | ✅ | — | ✅ | — | none |
| TiaSeries | `.ser` | ✅ | — | ✅ | ✅ | — | — |
| TiBitmap | `.8xi` | ✅ | ✅ | — | — | — | none |
| Tiff | `.tif`, `.tiff`, `.ftf`, `.stw`, `.fx3`, `.xif`, `.ctf` | ✅ | ✅ | — | ✅ | ✅ | ImageMagick, XnView, IrfanView, ffmpeg |
| TilePic | `.tjp` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| TilezTexture | `.til` | ✅ | ✅ | — | — | — | XnView, IrfanView, ffmpeg |
| Tim | `.tim` | ✅ | ✅ | — | — | — | recoil2png, ImageMagick, XnView, IrfanView |
| Tim2 | `.tm2` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| TimexGigascreen | `.hrg`, `.scr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Tiny | `.tny`, `.tn1`, `.tn2`, `.tn3`, `.tn4`, `.tn5`, `.tn6` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| TiPicture | `.73i`, `.82i`, `.83i`, `.85i`, `.86i` | ✅ | ✅ | — | — | — | XnView |
| TitleMaker | `.exe` | ✅ | — | ✅ | ✅ | — | — |
| TkImgRaw | `.raw` | ✅ | ✅ | ✅ | — | — | none |
| TmSat | `.imi` | ✅ | ✅ | — | — | — | XnView |
| TobiasRichterSlideshow | `.pci` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Toyota100 | `.100`, `.101` | ✅ | — | — | — | — | — |
| Toyota10o | `.10o` | ✅ | — | — | — | — | — |
| Tpl | `.tpl` | ✅ | ✅ | ✅ | ✅ | — | none |
| TriPaint | `.tpf` | ✅ | ✅ | — | — | — | none |
| Trs80 | `.hr` | ✅ | ✅ | — | — | — | recoil2png |
| TrsPix | `.pix` | ✅ | ✅ | — | — | — | none |
| TrueColorImg | `.timg` | ✅ | ✅ | — | — | — | recoil2png, ffmpeg, IrfanView |
| TruePaint | `.mci` | ✅ | ✅ | — | — | — | recoil2png |
| TrueType | `.ttf` | ✅ | ✅ | — | — | — | none |
| TrzmielCompressed | `.cpr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Tundra | `.tnd` | ✅ | ✅ | ✅ | — | — | Ansilove |
| TurboRascal | `.flf` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| TurboView | `.tvw`, `.tbv` | ✅ | ✅ | — | — | — | none |
| Txd | `.txd` | ✅ | ✅ | ✅ | ✅ | — | none |
| Type1Font | `.pfb`, `.pfa` | ✅ | ✅ | ✅ | — | — | fontTools |
| U01 | `.u01`, `.u00`, `.u02` | ✅ | ✅ | ✅ | — | — | pyembroidery |
| UfliEditor | `.ufl` | ✅ | ✅ | — | — | — | none |
| Uhdr | `.uhdr` | ✅ | ✅ | — | — | — | none |
| UifliEditor | `.uif` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Uimg | `.bp1`, `.bp2`, `.bp4`, `.bp6`, `.bp8`, `.c01`, `.c02`, `.c04`, `.c06`, `.c08`, `.c16`, `.c24`, `.c32` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| UleadAlbumTemplate | `.pe4` | ✅ | ✅ | — | ✅ | — | XnView, ffmpeg |
| UleadImageLibrary | `.pst` | ✅ | ✅ | — | ✅ | — | XnView, ffmpeg |
| UnifontHex | `.hex` | ✅ | ✅ | ✅ | — | — | none |
| UtahRle | `.rle`, `.urt` | ✅ | ✅ | — | — | — | ImageMagick |
| Utx | `.utx` | ✅ | ✅ | ✅ | ✅ | — | none |
| UyvyRaw | `.uyvy`, `.qtl` | ✅ | ✅ | — | — | — | XnView |
| VbxeSlideShow | `.dap` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| VdatumGrid | `.gtx` | ✅ | ✅ | ✅ | — | — | GDAL |
| VdcBitmap | `.vbm`, `.bm` | ✅ | ✅ | — | — | — | recoil2png |
| Vector06c | `.v06`, `.scr` | ✅ | ✅ | — | — | — | none |
| VentaFax | `.vfx` | ✅ | ✅ | — | — | — | none |
| VerticalHiresInterlace | `.vhi` | ✅ | ✅ | — | — | — | recoil2png |
| VertiZontalInterlacing | `.vzi` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| VFlashPtx | `.ptx` | ✅ | ✅ | ✅ | — | — | none |
| Vic20 | `.vic20`, `.prg` | ✅ | ✅ | — | — | — | none |
| Vicar | `.vic`, `.vicar`, `.img` | ✅ | ✅ | — | — | — | none |
| Vidcom64 | `.vid` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |
| VidiChrome | `.vdc`, `.vdc2` | ✅ | ✅ | — | — | — | none |
| VidigPaint | `.rap` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Viff | `.viff`, `.xv`, `.vif` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| Vip | `.vip` | ✅ | ✅ | ✅ | — | — | none |
| Vips | `.v`, `.vips` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| VirtualBoyTile | `.vbt`, `.vb`, `.vboy` | ✅ | ✅ | — | — | — | none |
| Visio | `.vsdx`, `.vsdm`, `.vssx`, `.vssm`, `.vstx`, `.vstm`, `.vsd`, `.vss`, `.vst`, `.vdx`, `.vsx`, `.vtx` | ✅ | ✅ | ✅ | ✅ | — | LibreOffice |
| Vista | `.v`, `.vp` | ✅ | ✅ | ✅ | ✅ | — | none |
| Vitec | `.vit` | ✅ | ✅ | — | — | — | none |
| Vivid | `.vivid`, `.dis` | ✅ | ✅ | — | — | — | XnView |
| Vp3 | `.vp3` | ✅ | ✅ | ✅ | — | — | pyembroidery |
| Vp4 | `.vp4` | ✅ | — | ✅ | — | — | — |
| Vp8 | `.vp8` | ✅ | ✅ | — | — | — | none |
| Vp8L | `.vp8l` | ✅ | ✅ | — | — | — | none |
| Vrml | `.wrl`, `.vrml` | ✅ | ✅ | — | — | — | none |
| Vtf | `.vtf` | ✅ | ✅ | — | — | — | none |
| VtkImage | `.vti`, `.vtk` | ✅ | ✅ | ✅ | ✅ | — | VTK |
| Vue | `.vob` | ✅ | ✅ | — | — | — | XnView |
| Wad2 | `.wad` | ✅ | ✅ | — | — | — | none |
| Wad3 | `.wad` | ✅ | ✅ | — | — | — | XnView |
| Wal | `.wal` | ✅ | ✅ | — | — | — | XnView |
| Wbmp | `.wbmp`, `.wbm`, `.wap` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView, ffmpeg |
| WebP | `.webp`, `.wep` | ✅ | ✅ | — | ✅ | ✅ | ImageMagick, XnView, IrfanView, dwebp, ffmpeg |
| WebShots | `.wb1`, `.wbc`, `.wbp`, `.wbz` | ✅ | ✅ | — | — | — | none |
| WestwoodShp | `.shp` | ✅ | ✅ | ✅ | ✅ | — | none |
| WhyPic | `.ypc` | ✅ | ✅ | ✅ | — | — | none |
| Wic | `.wic` | ✅ | ✅ | ✅ | — | — | none |
| WigmoreArtist | `.wig` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| WilcomEmb | `.emb` | ✅ | — | — | — | — | — |
| WindowsFont | `.fnt`, `.fon` | ✅ | ✅ | ✅ | ✅ | — | none |
| WinFax | `.fxs`, `.fxo`, `.fxr`, `.fxd`, `.fxm` | ✅ | ✅ | — | — | — | none |
| WinMips | `.pic` | ✅ | ✅ | ✅ | — | — | none |
| WizSolitaireDeck | `.dec` | ✅ | ✅ | — | — | — | IrfanView |
| Wmf | `.wmf` | ✅ | ✅ | — | — | — | none |
| Woff | `.woff` | ✅ | ✅ | ✅ | — | — | fontTools |
| Woff2 | `.woff2` | ✅ | ✅ | ✅ | ✅ | — | fontTools |
| WonderSwanTile | `.wst`, `.ws` | ✅ | ✅ | — | — | — | none |
| Word | `.doc`, `.dot`, `.docx`, `.docm`, `.dotx`, `.dotm` | ✅ | ✅ | — | ✅ | — | none |
| WorldportFax | `.wpf`, `.wfx` | ✅ | ✅ | — | — | — | none |
| Wpg | `.wpg` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| Wsq | `.wsq` | ✅ | ✅ | — | — | — | none |
| Wzl | `.wzl` | ✅ | ✅ | — | — | — | XnView |
| X11Puzzle | `.pzl` | ✅ | ✅ | — | — | — | XnView |
| X3f | `.x3f` | ✅ | ✅ | — | — | — | none |
| Xar | `.xar` | ✅ | ✅ | — | — | — | IrfanView |
| XBin | `.xb`, `.xbin` | ✅ | ✅ | — | — | — | ffmpeg, Ansilove |
| Xbm | `.xbm`, `.icon`, `.ico`, `.cbm`, `.x` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView, ffmpeg |
| XbmColor | `.xbm` | ✅ | ✅ | — | — | — | none |
| XboxXpr | `.xpr` | ✅ | ✅ | ✅ | ✅ | — | none |
| Xcf | `.xcf` | ✅ | ✅ | — | — | — | ImageMagick, XnView |
| Xcursor | `.xcur`, `.cursor` | ✅ | ✅ | — | — | — | none |
| XeroxDoodleBrush | `.brush` | ✅ | ✅ | ✅ | — | — | none |
| XFace | `.xface` | ✅ | ✅ | ✅ | ✅ | — | ffmpeg |
| XFliEditor | `.xfl` | ✅ | ✅ | — | — | — | none |
| Ximage | `.xim` | ✅ | ✅ | — | — | — | XnView |
| XionicsSmp | `.smp` | ✅ | ✅ | — | — | — | XnView |
| Xisf | `.xisf` | ✅ | ✅ | ✅ | ✅ | — | none |
| Xld4 | `.q4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| XlPaint | `.xlp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Xnb | `.xnb` | ✅ | ✅ | ✅ | ✅ | — | none |
| Xpm | `.xpm`, `.picon` | ✅ | ✅ | — | — | — | ImageMagick, XnView, IrfanView, ffmpeg |
| XvThumbnail | `.xv`, `.p7` | ✅ | ✅ | — | — | — | XnView |
| Xwd | `.xwd`, `.x11` | ✅ | ✅ | — | — | — | ImageMagick, XnView, ffmpeg |
| Xxx | `.xxx` | ✅ | ✅ | ✅ | — | — | pyembroidery |
| Xyz | `.xyz` | ✅ | ✅ | — | — | — | XnView |
| YanagisawaPic | `.pic` | ✅ | ✅ | ✅ | — | — | recoil2png |
| Ybm | `.ybm` | ✅ | ✅ | — | — | — | none |
| YoungPicasso | `.yp` | ✅ | ✅ | ✅ | — | — | none |
| YuvRaw | `.yuv` | ✅ | ✅ | — | — | — | none |
| ZeissBivas | `.dta` | ✅ | ✅ | — | — | — | none |
| ZeissCzi | `.czi` | ✅ | ✅ | ✅ | ✅ | — | none |
| ZeissLsm | `.lsm` | ✅ | ✅ | — | — | — | none |
| ZengHsingZhs | `.zhs` | ✅ | — | — | — | — | — |
| Zinc | `.zinc` | ✅ | ✅ | — | — | — | none |
| ZMapGrid | `.zmap`, `.dat`, `.zyc`, `.zycor` | ✅ | ✅ | ✅ | — | — | GDAL |
| ZonerBrush | `.zbr` | ✅ | ✅ | — | — | — | XnView |
| Zoom4 | `.zm4` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| Zoomatic | `.zom` | ✅ | ✅ | — | — | — | recoil2png |
| Zpng | `.zpng` | ✅ | ✅ | ✅ | — | — | none |
| ZskDsb | `.dsb` | ✅ | — | — | — | — | — |
| ZskDsz | `.dsz`, `.gt` | ✅ | — | — | — | — | — |
| ZskZxy | `.zxy`, `.z00`, `.z01`, `.z02` | ✅ | — | — | — | — | — |
| ZsStaffKid98 | `.zim` | ✅ | ✅ | — | — | — | recoil2png |
| Zx81 | `.zx81`, `.p81` | ✅ | ✅ | — | — | — | none |
| ZxArtStudio | `.zas` | ✅ | ✅ | — | — | — | none |
| ZxAttributes | `.atr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxAttributesGigascreen | `.hlr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxBigFont | `.chx` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxBorderMulticolor | `.bmc4` | ✅ | ✅ | — | — | — | none |
| ZxBorderScreen | `.bsc` | ✅ | ✅ | — | — | — | none |
| ZxChrd | `.chr`, `.chrd` | ✅ | ✅ | — | — | — | none |
| ZxFlash | `.zfl` | ✅ | ✅ | — | — | — | none |
| ZxFont | `.ch8`, `.ch4`, `.ch6` | ✅ | ✅ | — | — | — | recoil2png |
| ZxGigascreen | `.gsc`, `.img` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxMlg | `.mlg` | ✅ | ✅ | — | — | — | none |
| ZxMultiArtist | `.mg1`, `.mg2`, `.mg4`, `.mg8` | ✅ | ✅ | — | — | — | none |
| ZxMulticolor | `.mlt`, `.mc` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxNext | `.nxt` | ✅ | ✅ | — | — | — | none |
| ZxNextImage | `.nxi` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxPaintbrush | `.zxp` | ✅ | ✅ | — | — | — | none |
| ZxPaintyOne | `.zp1` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxPaintyOneRaw | `.raw` | ✅ | ✅ | ✅ | — | — | recoil2png |
| ZxRgb3 | `.3` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxSnapshot | `.sna` | ✅ | ✅ | — | — | — | XnView |
| ZxSpectrum | `.scr`, `.$s`, `.$c`, `.!s` | ✅ | ✅ | — | — | — | recoil2png, ImageMagick, XnView, IrfanView |
| ZxTimex | `.tmx`, `.scr` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxTimexUlaPlus | `.tcu`, `.scr` | ✅ | ✅ | ✅ | — | — | recoil2png |
| ZxTrefiBorderScreen | `.bsp` | ✅ | ✅ | — | — | — | recoil2png, IrfanView |
| ZxTricolor | `.3cl` | ✅ | ✅ | — | — | — | none |
| ZxUlaPlus | `.ulp`, `.scr` | ✅ | ✅ | — | — | — | recoil2png |
| ZxUnoRadastan | `.rad` | ✅ | ✅ | ✅ | — | — | recoil2png |
| ZzRough | `.rgh` | ✅ | ✅ | — | — | — | recoil2png, XnView, IrfanView |

**Oracle** — the tools outside this repository that have read what the writer produces. `none` means nothing but this package's own reader ever has, and a reader agreeing with the writer beside it proves only that the two share one reading of the format; `—` means there is no writer, so there is nothing for anything to have read. What a name in this column states exactly: handed a file this writer produced, under one of the format's own extensions and at one of the sizes the format declares, that tool rebuilt the picture the file holds — at the geometry the file holds rather than the geometry it was offered, and agreeing pixel for pixel with every palette already resolved to colour. Which reference the pixels are held to is the format's own business. One that can carry the probe unchanged has to hand it back exactly. One that cannot — a gradient is not sixteen fixed hardware colours — is held instead to two things at once: the tool and this package have to agree about the picture, which is not circular because the tool is the independent party, and the file has to have kept what the writer was given, which is what stops two decoders agreeing that a file holds nothing. Geometry alone used to be the whole bar, and the Apple IIgs `$C1` writer is what that cost: every file it produced decoded as solid black at exactly the right size, and nothing noticed. A tool that has no reader for a format is recorded as having no opinion and never as agreeing. Agreement between tools is evidence about the part of the format each of them reads and about no more than that, so count it only once you know what each one parsed. Three readers of an ILBM carrying a PCHG chunk landed on the same picture and disagreed with this package, which read as three independent loaders reaching one answer; two of them returned that same picture with the chunk deleted from the file, so what they had agreed about was the plain ILBM underneath, which they share for free. The defect was real and the count was not. Deleting the feature in question and decoding again is the whole test: a tool whose answer does not move was never reading it. Two names are two opinions only where two engines are: ImageMagick reads the PostScript family through Ghostscript, the video containers through ffmpeg, and JPEG 2000, JPEG XL, WebP and the HEIF family through the same libraries `opj_decompress`, `djxl`, `dwebp` and `heif-dec` are, so on those formats a pair of names is one engine wearing two. The tools: [Ansilove](https://github.com/ansilove/ansilove) · [avifdec](https://github.com/AOMediaCodec/libavif) · [basisu](https://github.com/BinomialLLC/basis_universal) · [Deark](https://github.com/jsummers/deark) · [djxl](https://github.com/libjxl/libjxl) · [dwebp](https://developers.google.com/speed/webp/docs/dwebp) · [ffmpeg](https://ffmpeg.org/) · [fontTools](https://github.com/fonttools/fonttools) · [GDAL](https://gdal.org/) · [Ghostscript](https://www.ghostscript.com/) · [GIMP](https://www.gimp.org/) · [heif-dec](https://github.com/strukturag/libheif) · [ImageMagick](https://imagemagick.org/) · [IrfanView](https://www.irfanview.com/) · [libcups](https://openprinting.github.io/cups/) · [LibreOffice](https://www.libreoffice.org/) · [liffile](https://github.com/cgohlke/liffile) · [MRtrix3](https://www.mrtrix.org/) · [MuPDF](https://mupdf.com/) · [nibabel](https://nipy.org/nibabel/) · [opj_decompress](https://www.openjpeg.org/) · [pyembroidery](https://github.com/EmbroidePy/pyembroidery) · [recoil2png](https://recoil.sourceforge.net/) · [SimpleITK](https://simpleitk.org/) · [VTK](https://vtk.org/) · [XnView](https://www.xnview.com/en/nconvert/).
<!-- IMAGE-FORMATS:END -->

### Optimizers

The optimizers live beside the package in the same repository ([`Optimizers/`](https://github.com/Hawkynt/PNGCrushCS/tree/main/Optimizers)) and drive the [`Crush.Image`](https://github.com/Hawkynt/PNGCrushCS/tree/main/Crush.Image) CLI. Every one of them is lossless by contract: the pixels that come out are the pixels that went in, and only the representation — compression, filter, palette order, container layout, metadata — changes. The smallest candidate wins; a candidate that would change a pixel is not a candidate.

| Format | In place | What it searches | What it strips | Limits |
| --- | :---: | --- | --- | --- |
| PNG | pixels re-encoded, ancillary chunks carried over from the original bytes on request | colour type and bit depth valid for the picture, palette order, Adam7 against progressive, five row filters through single, scanline-adaptive, weighted-continuity and partition-aware strategies, DEFLATE at default, maximum and Zopfli-class Ultra/Hyper with two-phase screening | ancillary chunks unless `PreserveAncillaryChunks` | 8-bit pipeline: 16-bit sources are reduced only when every sample fits; palette *reduction* is an explicit lossy opt-in (`AllowLossyPalette`) and off by default |
| APNG | untouched | — | — | detected as its own format so the PNG optimizer never flattens an animation to its first frame; per-frame optimisation is not attempted |
| GIF | rewritten from the parsed `GifFile` | palette order (original, frequency, luminance, LZW-run aware), global against local colour tables, frame disposal, transparent-margin trimming, frame deduplication, frame differencing, standard against deferred-clear LZW | comment and application extensions except the Netscape loop | optimises the palette a file already has; never quantises |
| TIFF | rewritten from the decoded page | none, PackBits, LZW, DEFLATE and Zopfli-class DEFLATE, horizontal-differencing predictor, original/grey/palette colour mode, rows per strip, optional tiles | private tags not needed to decode | first page only; alpha is carried as an unassociated extra sample and 16-bit sources keep their depth |
| BMP | rewritten | 32/24/16/8/4/1-bit layouts the picture fits without loss, RLE8/RLE4 | gap and padding bytes | 16-bit 5/6/5 is tried only when every pixel survives it exactly |
| TGA | rewritten | 32/24/8-bit and palette layouts, RLE against raw | developer and extension areas | 3-byte candidates only when the alpha channel is fully opaque |
| PCX | rewritten | 8-bit palette, 24-bit planar, 1-bit; RLE | none | — |
| SGI | rewritten | RLE against verbatim rows, 8-bit against 16-bit only where the samples fit | none | image name is kept |
| JPEG | marker segments rewritten, entropy-coded data untouched | Huffman table optimisation, progressive against baseline scan scripts, restart-interval choice | APPn/COM metadata on request (`--strip`) | never re-quantises; arithmetic-coded input is re-coded with Huffman tables when that is smaller; lossless JPEG is passed through |
| WebP | chunks rewritten, VP8/VP8L payload untouched | RIFF layout with and without VP8X | EXIF/XMP/ICCP on request | alpha (`ALPH`) and animation (`ANIM`/`ANMF`) are carried through verbatim; the codec payload is never re-encoded |
| ICO / CUR | directory rewritten, entries re-encoded | BMP against PNG storage per entry, bit depth per entry | none | one directory; the hotspot of a cursor is kept |
| ANI | RIFF rewritten | per-frame cursor optimisation through the CUR optimizer | `INFO` list on request | frame timing and sequence chunks are kept |

Formats not in this table are optimised by conversion only: `Crush.Image auto` writes the picture through every format that can encode it and keeps the smallest, which is a change of format rather than an optimisation of one. Formats with nothing to optimise are left alone on purpose — QOI has one encoding and no metadata; Farbfeld and the Netpbm family are raw samples behind a header.

### Conformance evidence for the modern codecs

For these formats `✅` means more than "the project can read what it wrote". A capability is promoted only with evidence beyond a self-round-trip: normative bitstream assertions for deterministic syntax, decoding files an independent implementation produced, an independent decoder accepting our output, or a pixel comparison against an independent decoder (exact for lossless, a justified error bound for lossy). Native codec bindings are never used to manufacture a green cell; the package stays managed code.

| Format | Read | Write | Evidence and exact scope |
| --- | :---: | :---: | --- |
| WebP | ✅ | ✅ | VP8 lossy decode is bit-exact with `dwebp -nofancy` and, with the libwebp fancy chroma upsampler now the default, matches `dwebp` within ±1; VP8L lossless is exact. Animated read/write emits `VP8X`/`ANIM`/`ANMF` with offsets, durations, blend and disposal, verified frame by frame. Writer: keyframe-only VP8, no multi-pass rate control; alpha written as an uncompressed `ALPH`. |
| MNG | ✅ | ✅ | Writer is MNG-VLC: `MHDR`/`TERM` wire values, VLC layer/frame/play-time accounting and a truthful simplicity profile are asserted byte for byte. Full MNG-LC/MNG object buffers, loops, JNG and delta-PNG are not written and not claimed. |
| JPEG XR | ✅ | ✅ | Reading is a managed conversion of Microsoft's jxrlib decoder (`Formats/JpegXr/JxrLib`, BSD-2-Clause), byte for byte with jxrlib over 486 files its encoder wrote: every one of the 66 codec pixel formats — grey, bilevel, RGB/BGR at 8 and 16 bits, half, float and fixed point, 555/565/101010, RGBE, CMYK, CMYKA and three to eight channels with and without alpha — lossy and lossless, planar and interleaved alpha, 4:2:0, 4:2:2 and 4:4:4, every overlap, spatial and frequency order, soft and hard tiles, both codec sub-versions, per-tile and per-macroblock quantisers, flexbit trimming and dropped subbands. Integer formats keep their depth in the raster, the rest come back as float; CMYK is shown as the light its inks leave, the n-channel formats as their first three channels, and every sample as the file states it stays in `SourceSamples`. One combination is refused, as jxrlib refuses it: an n-channel picture with interleaved alpha, which jxrlib's own encoder does not write readably either. Writing emits real `WMPHOTO` codestreams with standard WIC pixel-format GUIDs through the SharpAstro T.832 core — Gray8, RGB24, and RGBA32 with a planar alpha plane. |
| JPEG (arithmetic and lossless) | ✅ | ✅ | Arithmetic-coded JPEG (SOF9 sequential, SOF10 progressive) is read and written: `JpegFile.Process` reports the coding process and the writer keeps it; libjpeg-turbo's `jpegtran -arithmetic` output is reproduced byte for byte for sequential files and every file decodes in `djpeg` identically. Refused by name: lossless arithmetic (SOF11) and hierarchical frames (SOF5–7, SOF13–15). Lossless JPEG (SOF3, process 14) is read and written for one (grey) and three (RGB) components at 2–16 bits, predictors 1–7, point transform and restart intervals; more than 8 bits come back as Gray16/Rgb48 and `JpegFile.FromRawImageLossless` writes them. Every file decodes sample for sample like libjpeg-turbo's `djpeg` (cjpeg -lossless, FFmpeg ljpeg, nine DICOM lossless codestreams). Refused by name: lossless YCbCr (libjpeg-turbo refuses the conversion too), two or four or more components, arithmetic lossless (SOF11), hierarchical (SOF7), and coefficient transcoding of a lossless file. |
| TIFF compressions | ✅ | ✅ | On top of none, PackBits, LZW and DEFLATE, TIFF reads and writes ZSTD, LZMA, JBIG, WebP (written lossless), JPEG XL (50002 and 52546 read, 50002 written), JPEG 2000 (34712, plus Aperio 33003/33005 read; 34712 written), LERC (raw, deflate and zstd read; written raw with `LercParameters`), SGILOG and PixarLog, checked with libtiff's `tiffcp` and tifffile/imagecodecs both ways. SGILOG decodes to linear float (LogL as GrayF32, LogLuv as RgbF32 through libtiff's CCIR-709 XYZ→RGB matrix); SGILOG24 (compression 34677) is read only, the writer emits SGILOG (34676). PixarLog 8-bit round-trips exactly; 16-bit and float are lossy by design (within the log step). The JBIG codec, also behind the standalone `.jbg` entry, now follows T.82 and interoperates with jbigkit's `pbmtojbg`/`jbgtopbm` both ways for a single plane at a single resolution; D>0 and multiple bit planes are refused. LERC v6 noData remapping is unverified (no producer). |
| JPEG 2000 | ✅ | ✅ | Both directions are settled against independent implementations. The reader decodes `opj_compress` codestreams sample for sample — measured over 90 lossless files covering 1–5 decomposition levels, 16/32/64 code-blocks, explicit precincts, tiles, all five progression orders, tile-part splitting, SOP/EPH, up to six quality layers, MCT on and off, vertically-causal contexts, segmentation symbols, a non-zero image origin, 8- and 16-bit samples. Irreversible 9/7 files cannot be bit-exact and land within 2 of 255 of OpenJPEG's own decode. The writer's output is accepted exactly by `opj_decompress`, ImageMagick and ffmpeg alike: 48 codestreams, 144 comparisons, zero differing samples. It writes one tile, one layer, reversible 5/3, LRCP; ROI, POC, packed packet headers and arithmetic bypass are refused rather than mis-decoded. HTJ2K (T.814) code-blocks decode — cleanup, significance propagation and magnitude refinement, converted from OpenJPH — checked against `ojph_expand` over OpenJPH's 70-file conformance set (reversible 8-bit exact, irreversible within 2, 16-bit within 1, one 129-level file refused by name); the writer can code every block with a single HT cleanup pass (`Jpeg2000File.HighThroughput`, CAP marker, `jph ` brand), read back exactly by `ojph_expand` and `opj_decompress`. HTMIXED and multi-layer HT code-blocks are refused by name. |
| HEIF / HEIC | ⚠️ | ✅ | Directly coded HEVC items decode through the shared managed H.265 decoder at 8, 10 and 12 bits and in every chroma format the standard defines — monochrome, 4:2:0, 4:2:2 and 4:4:4 — so what `libheif`/x265 and ImageMagick write now reads whatever they were asked for, `heif-enc -p chroma=444` and `heif-enc -L` included; the last of those is 4:4:4 whatever chroma was requested, because lossless coding cannot afford a colour transform. The three subsampled formats are three decoding processes rather than three plane sizes: 4:2:2 cuts each chrominance transform block into two stacked squares with a coded-block flag, a residual and an intra prediction each, the lower one predicting from the reconstructed upper one, and bends every intra direction through Table 8-4 because a half-width grid points an angle somewhere else; 4:4:4 gives chrominance the luminance block sizes, a prediction mode per prediction block rather than per coding unit, the mode-dependent coefficient scan at 8x8 and the reference smoothing that is otherwise luminance's alone; both take the quantiser bound of clause 8.6.1 in place of Table 8-10, and each has its own deblocking and sample-adaptive-offset grid and its own chrominance motion vectors. **Measured on the coded planes rather than on RGB**, because an RGB comparison compares two chroma upsamplers and two colour matrices as much as two decoders: 158 intra-coded streams — 137 written by x265 4.3 and 21 lifted out of libheif 1.23.3 HEICs — decoded sample for sample by ffmpeg 9.0.1 and by `dec265` from libde265 1.1.2, spanning every chroma format at 8, 10 and 12 bits, coding tree blocks of 16, 32 and 64, transform hierarchies four deep, transform skip, sign-data hiding off, default and custom scaling lists, wavefront entropy coding on and off, per-block quantiser deltas, cropped extents, both in-loop filters on and off, and lossless. **156 of the 158 agree with both oracles on every sample of every plane.** The two that do not are the two oracles disagreeing with each other rather than with this decoder: on one 4:2:2 file five chrominance samples out of 153,600 differ from ffmpeg, where libde265 and x265's own reconstruction of that same stream both agree with this decode byte for byte; on one 4:4:4 file with custom scaling lists libde265 differs where ffmpeg agrees, and clause 7.4.5 settles it — a 32x32 chrominance matrix is derived from the 16x16 matrix of the same component, not from the luminance matrix beside it. Inter prediction is exercised in the same way but belongs to the video package rather than to a still: nine predicted-frame streams, three per chroma format, agree with both oracles exactly. The writer builds the picture out of intra PCM coding units and is verified by decoders other than our own: `dec265` returns all 15 test pictures byte-identical, `heif-dec` and ImageMagick decode all 15 at the right size. The colour description is read rather than assumed: the item's `colr` nclx property states the range and the matrix, the sequence's video usability information states them where the item carries no such property, and the container wins where the two disagree. Over 15 libheif- and ImageMagick-written files spanning quality, depth, matrix and range that took the mean error against libheif's own decode from 2.6–3.4% down to 0.3–1.7%, and flat colour comes back exact or within one level on every matrix and range; what is left is libheif replicating the half-size chroma samples where this reader interpolates them onto the siting H.265 states — replicate them here too and the same 15 files land within one level everywhere. That gap is a property of the upsampler and not of the decode, and the chroma format says so: over 21 further libheif files read end to end and compared with libheif's own decode of them, the seven 4:4:4 ones agree to within a single level everywhere — neither side has anything to upsample — the seven 4:2:2 ones to within one level on smooth colour and 30 on a fractal, where only the horizontal axis is interpolated, and the seven 4:2:0 ones to within one level on smooth colour and 92 on the same fractal, where both axes are. Monochrome items decode too — libheif picks `chroma_format_idc` of zero for a greyscale or all-black picture, so it is not an exotic case — and land within one level of libheif over six greyscale files at 10 and 12 bits, lossy and lossless. The one disagreement there is libheif's: it writes monochrome luminance full-range whatever `--full_range_flag` said, so a file it tags studio swing is read here as it is tagged and comes out with more contrast than libheif gives it. It stays amber for one refusal, and it is a refusal for want of an oracle rather than of syntax: **samples deeper than twelve bits**. Those belong to the range-extension profiles — Main 4:4:4 16 Intra and its high-throughput sibling — and nothing to hand will write one: x265 builds eight, ten and twelve bits and nothing beyond, and libheif encodes HEVC through x265. Writing a decoding process with nothing to check it against is the one thing this table does not accept as evidence, so the depth is refused by name instead. Everything else the range and screen-content extensions add — the nine coding-tool flags, cross-component prediction, per-unit chroma quantiser offset lists, scaled sample-adaptive offsets, palette mode, intra block copy — and separately coded colour planes stay refused by name as well; no encoder that writes HEIF emits any of them. Uncompressed items (ISO/IEC 23001-17 `unci`) decode in every interleave libheif writes — component, pixel, mixed, row, tile-component — tiled, aligned, 1–16-bit, 4:4:4/4:2:2/4:2:0, with cmpC/icef generic compression (deflate, zlib, Brotli): 77 of libheif's 85 test files byte-exact against `heif-dec`, the other 8 within 1–2 levels (ImageMagick's depth rounding of the reference). Blocks, multi-Y, signed/float/complex components are refused by name. The writer emits 8-bit RGB component-interleaved `unci`, read back by `heif-dec`. JPEG 2000 items (`j2k1`, brand `j2ki`, `j2kH`) decode through the package's JPEG 2000 decoder, HTJ2K code-blocks included: libheif/OpenJPEG lossless and libheif/OpenJPH HTJ2K lossless files return the source exactly, lossy ones within 2 levels of libheif. `pclr` palettes are refused by name. Components follow libheif's convention (Y/Cb/Cr through the item's nclx; G/B/R under the identity matrix of lossless files). The writer emits a lossless 5/3 G/B/R codestream item with `colr` nclx identity, as `heif-enc --jpeg2000 -L` does, which `heif-dec` reads back exactly. H.266 items (`vvc1`, brand `vvic`) decode through the package's H.266 decoder at 8 and 10 bits, monochrome, 4:2:0, 4:4:4 and lossless RGB, grids included, as libheif with VVdeC shows them; they are read only, because a licensing pool claims patents on the coding, and an H.266 file is saved as H.265. Image sequences (ISO/IEC 23008-12 clause 7, `msf1`) decode their first `pict` track — HEVC through the shared H.265 stream decoder with inter prediction, AVC through the H.264 stream decoder now shared with the video package, VVC through the H.266 one — into `HeifFile.Frames` with durations; those frames are the file's pages. libheif/x265 and x264 sequences land within 3 levels of ffmpeg's decode, the lossless one exactly; colour comes from the sample entry `colr`, else the stream's VUI. Alpha tracks are not applied. The writer emits an `hvc1` track of PCM IDR pictures (no inter coding: this package has no HEVC motion encoder), which ffmpeg and `heif-dec -S` read (both agree within 4 levels; neither applies the sample-entry `clap`, so odd sizes show padded to even). |
| AVIF | ✅ | ✅ | The reader is a managed AV1 decoder, the one `Hawkynt.FileFormats.Video` plays films with, whose default CDF, scan, quantiser, quantiser-matrix and context tables are transcribed value for value from libaom `v3.15.0`, named file by file in [`THIRD_PARTY_NOTICES.md`](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/THIRD_PARTY_NOTICES.md) — a re-derived probability table is simply a wrong one. Scope: 8, 10 and 12 bits, monochrome and 4:2:0, 4:2:2 and 4:4:4, every in-loop filter (deblocking, CDEF, Wiener and self-guided restoration), per-superblock delta-Q and multiple tiles. Measured against dav1d 1.5.4 sample for sample over 95 files written by `avifenc`/libaom 3.15.0, ImageMagick/libheif, ffmpeg/libaom and SVT-AV1: **zero differing samples on every plane of every file**, nothing excluded. All 2763 [Argon](https://www.argondesign.com/products/argon-av1/) conformance streams of the core, special and non Annex B sets and all 242 AOM test vectors, 8 to 12 bits, decode exactly as well; alpha equals `avifdec`'s. Note the decoder works at the file's own depth but hands out 8-bit RGB, so a 10- or 12-bit file is narrowed on the way out. The writer emits a lossless 4:4:4 key frame with the identity matrix, and `avifdec`, ffmpeg and ImageMagick each decode it byte-identically to the input across 20 pictures from 1x1 to 4200x200, the last of which is wide enough to force two tiles. Every coding tool is read, palettes, intra block copy, segmentation, super-resolution, film grain and inter prediction included; the scope and the streams it was compared with are in [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Avif/SPEC.md). The writer makes no rate decisions — it is lossless or nothing, alpha included. Image sequences (`avis`) are read with inter-predicted frames, alpha tracks, timing and play count, and written as lossless key frames with all of these. Cropping, rotation, mirroring and premultiplied alpha are undone on reading; Exif, XMP and ICC profiles are read and written. Grids are not read. |
| BPG | ✅ | ✅ | A BPG picture is an HEVC intra frame in a small wrapper, and the wrapper is the easy half: the file carries no video or sequence parameter set at all, so a decoder rebuilds those from four bytes of BPG's own header plus the fixed choices the specification makes for it. The writer therefore had to code the picture to those choices rather than to any it would otherwise prefer — minimum coding block the same 32 by 32 as the tree block, because a decoder derives the coded picture size from the minimum and nothing else, which also swaps the `split_cu_flag` in front of `pcm_flag` for a `part_mode`. What it writes is 8-bit 4:4:4 in BPG's RGB colour space, which is the absence of a colour matrix: G, B and R in the three planes, coded entirely from intra PCM coding units and so lossless. The check is Fabrice Bellard's own `bpgdec` 0.9.8, reading a file nothing of ours touched afterwards: **39 pictures, zero differing samples on all 39** — 1x1 to 320x240, on and off the tree-block grid (1x64, 64x1, 31x31, 33x17, 129x3, 200x137), plasma and pure noise, all-black and all-white, from Rgb24, Rgba32, Bgra32 and Gray8 sources. Reading goes through the package's full H.265 decoder: the sequence parameter set a BPG file omits is rebuilt from its header and the specification's fixed choices, the alpha stream (layer one) is split out and decoded beside the colour, animations decode frame by frame with their P pictures and per-frame durations, and the colour is converted with libbpg's own chroma filters and integer matrices. Against libbpg 0.9.8's decode of every frame, all 80 files of a `bpgenc` corpus match byte for byte — 4:2:0, 4:2:2, 4:4:4 and grey, BT.601, BT.709, BT.2020, YCgCo and RGB, limited range, 8, 10 and 12 bits, alpha straight and premultiplied, lossless and lossy, still and animated. The 4:4:4 and lossless ones are coded with the H.265 range extension tools `bpgenc` turns on for them, cross-component prediction and implicit RDPCM, which the shared decoder implements. The writer authors one profile and refuses the rest by name: deeper bit depths, 4:2:0 and 4:2:2, the YCbCr and YCgCo colour spaces, limited range, alpha, CMYK, animation, and the Exif/ICC/XMP/thumbnail extension tags. A single grey plane is refused for a reason that is not ours — `libbpg`'s own `hls_pcm_sample` writes a coding unit's chroma blocks unconditionally and faults on a frame that has none, so a monochrome PCM picture is one the reference decoder cannot read, and a picture with no colour in it is written as three equal planes instead. |

| JPEG XL | ✅ | ✅ | The reader covers still pictures and animations alike: modular and VarDCT, splines, patches, noise, multi-frame composition, 16-bit samples and embedded ICC profiles, all measured against libjxl — 104 corpus files and 31 fixtures, the 8-bit ones within one level of `djxl`'s dithered output and the 16-bit ones byte-identical. An animation comes back as every moment it is shown at rather than only the first, and a lossy animation now among them: composing VarDCT frames does not happen in XYB, as this project long assumed, but after the colour transform — libjxl's own blending stage refuses a background still in XYB by name — so a lossy frame is carried to the colour the picture is stated in and composed there, where a modular frame's samples already are. Measured over 194 animations `cjxl` 0.12.0 wrote at its own defaults, colour and grey, with and without alpha, one group and several, frames covering the whole picture and frames covering only what moved: 168 read whole, and every one of their 612 moments is within 0.06 of an eight-bit level of libjxl's own float decode. The writer emits a real ISO/IEC 18181-1 codestream: modular, lossless, 8- and 16-bit, grey/grey+alpha/RGB/RGBA, in one group where the picture fits one and in as many as it takes otherwise, so there is no size it refuses. `djxl` decodes it sample for sample — 22 curated files and 500 randomised ones, plus 41 sizes from 1x1 to 8192x8192 chosen to straddle group boundaries in both directions at every channel count and depth, zero differing samples. The 26 that did not read were one thing — a lossy frame larger than a group carrying an alpha plane, whose pieces of that plane are coded group by group — and they read now, the plane sample for sample what `djxl` decodes; the edge-preserving filter runs as libjxl runs it. |
| [JPEG XS](https://en.wikipedia.org/wiki/JPEG_XS) | ✅ | — | Every plane of the 85 conformance streams (ISO/IEC 21122-4), of the sample FFmpeg tests with, and of streams the encoders of ISO and SVT-JPEG-XS write, equals what the reference decoder makes of them. Grey, RGB, YCbCr 4:4:4, 4:2:2 and 4:2:0, alpha and Bayer sensors in 8 to 16 bits; bare codestreams and files with boxes. No writer: patents of a licensing pool. |
| Basis Universal / KTX2 supercompression | ✅ | ✅ | `.basis` (version 0x13) is read whole: header and data CRC-16s are checked, every slice of every image and mip level of the 2D, 2D-array, cubemap and video texture types is decoded — ETC1S with its codebooks, Huffman tables, alpha slices and video P-frames (conditional replenishment), UASTC LDR 4x4, UASTC HDR 4x4 and ASTC HDR 6x6 to half floats, and plain ASTC LDR 4x4–12x12. Every decode is byte-identical to `basisu -unpack` (basis_universal v2.50.0) over 12 basisu-written fixtures, RGBA32 for LDR and RGBA half for HDR. KTX2 adds BasisLZ (ETC1S with its supercompression global data), Zstandard and zlib supercompression, UASTC through the data format descriptor's colour model, ASTC SFLOAT (basisu's UASTC HDR 4x4), KTXswizzle and bottom-up KTXorientation; eleven basisu- and `ktx deflate`-written files decode identically to basisu or to the source texels, every layer, face and level reachable as its own image. Writing: `.basis` as UASTC LDR 4x4 (no RDO) or ETC1S, any number of images, levels and texture types; KTX2 as UASTC (plain, Zstandard or zlib) or BasisLZ ETC1S, and any KTX2 can be re-supercompressed with Zstandard or zlib. `basisu -validate` accepts the output, `ktx validate` accepts the KTX2 output, and `basisu -unpack` decodes both to exactly what this package reads back. Refused by name: basisu 2.x's entropy-coded streams — UASTC HDR 6x6 intermediate, XUASTC LDR and XUBC7 — because they are not block data and no decoder for them is implemented here; `.basis` files from before version 0x13 and ETC1S files whose codebooks live in another file (the global-codebook flag); writing HDR, because the HDR encoders are not ported. |

### Measured against other decoders

The claims above are checked, not asserted, by the parity tooling under [`Tools/parity/`](https://github.com/Hawkynt/PNGCrushCS/tree/main/Tools/parity): every format a third-party tool can write is written by that tool, kept only if the tool reads its own file back, and then decoded here and compared pixel for pixel against the tool's decode. As of this audit, against ImageMagick 7.1.2 (135 formats it writes and reads back) and ffmpeg (27): we open 116 and 26 of them. Of what opens, every sample decodes to the reference picture except the JPEG 2000 family (flat grey, see above), CALS Type I, JBIG1 and Palm pixmaps (wrong pixels — under repair), and one 16-bit RLE SGI variant. The refusals are the codec gaps tabled above (HEIC at 12 bits, JPEG XL) plus AVIF, which that audit predates and which now decodes, ImageMagick's own scratch formats and video containers. Lossy WebP from either tool is bit-exact with `dwebp -nofancy`; the difference to the default `dwebp` output is libwebp's fancy chroma upsampler alone.

One gap that audit surfaces is worth naming, because it was closed by reading the tool's own file rather than by reasoning about the specification. ImageMagick writes PCL as a colour job: `ESC*v#W` configures the image data — indexed palette, eight bits an index — then forty-eight `ESC*v#a#b#c#I` commands build the palette a primary at a time, then delta-row rows follow. This reader refused the very first of those commands by name, so no PCL ImageMagick produced could be opened at all. It now reads the configure-image-data block, assembles the palette from the per-primary commands, and unpacks indices two, four or eight bits wide instead of assuming the one-bit-per-plane layout a simple job uses. Decoding ImageMagick's own 64x48 file reproduces the picture ImageMagick was given: all 9,216 samples identical, maximum difference zero.

The same audit found the opposite failure in JPEG XL, and it is the worse of the two. Nine files were encoded from one picture with `cjxl` across its effort range and handed to the reader. Two decoded sample for sample against `djxl`. Five were refused. The other two — a lossless effort-9 file and a grayscale one — came back as pictures that differed from libjxl's decode in 1,383 of 3,072 and 237 of 3,072 samples, with nothing to tell a caller that anything had gone wrong. The modular decoder was catching a failed entropy setup, a failed channel, and the arithmetic decoder's end-of-frame state, and filling whatever it could not read with the zeros the buffers already held. The end-of-frame state is now enforced rather than discarded, which is what moved those files from wrong to refused.

That check earns its place, but an earlier draft of this section overstated it, and a wider corpus settled the question: it catches a reader that has lost the bitstream, not a reader that has followed it and then rebuilt the picture wrongly. A flat 64x64 file decoded past it with one channel two levels low. Three defects were behind the refusals and that survivor, and all three were the decoder disagreeing with the format rather than declining to implement it. The property vector an MA tree splits on was in the wrong order from its fifth entry onward — right values, wrong slots — so any tree that split on a neighbour rather than on x or y sent its pixels down the wrong branch and read them from the wrong context; that alone accounts for the higher efforts. Two of the fourteen predictors were wrong, one averaging four neighbours where the format averages two and one standing in a half-sum for a six-term weighted average that reaches a pixel the decoder never even read. And the weighted predictor's parameters were read out of each group header and thrown away, so a group that tuned them was decoded with the defaults — near enough to look right, which is exactly the failure this package refuses, and the cause of that flat file's missing two levels.

Two more followed, both about a frame coded in more than one group — which is every image wider or taller than a group, so every photograph. The picture is split: a global stream carries whatever channel fits inside a group and stops at the first that does not, and the channels it stopped at are carried a group at a time by streams at their own offsets in the file. Reaching those offsets was the smaller half. The larger half was that the arithmetic decoder had been bound to the bit reader it was built with, so a group asked it for tokens and it answered from wherever the global stream had left off; every group came back empty and the picture came out black. libjxl builds a fresh arithmetic reader for every stream, sharing only the histograms, and the state word each stream begins with has to be read again at that stream's own position.

With all of that corrected, 36 files written by `cjxl` from six pictures across its effort range decode to **30 identical to `djxl`, none wrong**, and 6 refused — and the 6 were exactly the lossy ones, which decode too now. Before any of this the same corpus gave 10 identical, one wrong and 25 refused. Five are kept as fixtures with `djxl`'s own decode beside each, chosen for what they exercise rather than for passing: a tuned weighted-predictor header, a palette transform and a two-group frame among them, so the guarantee under test is the one that matters — a file decodes to what libjxl decodes it to, or it is refused.

Writing a frame in more than one group was the last thing the writer could not do, and the arrangement itself is short. A picture past one group takes the largest group the format has; the global stream then carries no samples at all, because every channel is bigger than a group and the decoder stops at the first that is; and each group states a group header of its own and its own run of residuals at its own offset, with one code for all of them stated once in the global section. Prediction starts afresh inside each group, because a group is decodable on its own — the row above its first row is not the picture's, it is absent. The table of contents states a section per group plus the two the format asks for whether or not a modular frame has anything to put in them, since the offset of a group is the sum of the sections before it.

What the arrangement turned up were two defects that had nothing to do with groups. The first was in the table of contents, in both directions at once. Its four section-size ranges abut, each starting where the one before it ends, and the fourth was being read and written as though it started at nothing — which is invisible under four megabytes and puts every section after a four-megabyte one four megabytes early above it. No picture small enough for a single group had ever reached it; a 1,024x1,024 sixteen-bit one is the first that does, and `djxl` refused it as truncated. The second was the alpha plane's depth. An extra channel states its own, and the default is eight bits whatever the colour channels are, so a sixteen-bit picture with alpha wrote a sixteen-bit alpha plane and said it was eight: half of a grey-and-alpha picture decoded wrongly while the grey half was exact, which is the shape of a defect that passes every check made against the bitstream rather than against the samples.

With both corrected, 41 sizes from 1x1 to 8,192x8,192 — one pixel either side of a group boundary in each direction, many groups one way and part of a group the other, at one, two, three and four channels and at eight and sixteen bits — decode through `djxl` with **zero differing samples**, and every one of them reads back through this package's own reader as well.

On the read side, a file may state several frames and mean two different things by them: in a still picture they are layers, and only their composition is a picture; in an animation they are moments, and each frame with a duration is the whole picture as it stands then. The reader knew the difference well enough to stop at the first moment, which is the right still picture and was also the only thing a caller could reach. It now reads an animation to its end and hands back every moment beside the still picture, which is unchanged — measured against libjxl over five animations and twenty moments, colour and grey, with and without alpha. An animation whose later frames cannot be read comes back as its still picture with no moments at all rather than with a count that is short, because a caller stepping through a truncated animation has no way to tell that is what it is.

What stayed refused after that was an animation whose frames are lossy, which is what `cjxl` writes unless it is asked for lossless — refused on the stated grounds that such frames are composed in XYB, before the colour transform, and that nothing here had been measured against libjxl doing it. That premise was wrong, and libjxl says so twice. Its pipeline is built as the XYB transform, then the step out of linear, then blending, in that order (`lib/jxl/dec_cache.cc`); and its blending stage refuses outright to take a kept-aside frame that is still in XYB as a background, in as many words (`lib/jxl/render_pipeline/stage_blending.cc`). Composition happens in the colour the picture is stated in — which is exactly the space a modular frame's samples were already being composed in. So a lossy frame is taken the whole way, through the inverse opsin transform and the transfer curve, and handed to the same compositor. The transfer curve is applied without clamping there, which makes no difference to a frame that is rounded straight afterwards and all the difference to one that is blended first: libjxl keeps the sign and carries values outside the representable range, and a value clamped before a blend is a value the blend cannot get back.

That alone was not enough, and what stood in the way was one number in a table. The map from a block's shape to its entropy context runs through libjxl's `kStrategyOrder`, and this project had transcribed it twice — correctly where a shape's scan order is chosen, and with its second entry a zero instead of a one where a block's context is chosen. That entry is the shape libjxl calls `IDENTITY`. A block of it took the histogram of a plain 8x8, and from there the arithmetic decoder and the encoder disagreed to the end of the group: most such files were refused as the count of non-zero coefficients failed to come out even, and the ones where it happened to come out even anyway were returned as pictures that were simply wrong — one of them 8.9 levels out on average across four fifths of its samples, with nothing to say so. Neither shows in a file that has no block of that shape, which is why a corpus of gradients and plasmas never caught it. The two copies are now one, taken from `lib/jxl/coeff_order.h`, and a test pins the table against the value libjxl states rather than against the other copy.

Together those move both halves. On the still side, 80 single-frame lossy pictures `cjxl` wrote from photographs, plasmas and gradients went from 61 refused and one silently wrong to none refused and every one within a hundredth of an eight-bit level of `djxl`'s float decode. On the animation side, 194 files, 612 moments: 168 read whole, none wrong, the worst sample anywhere 0.055 of a level, and 26 refused — all 26 the same thing, a lossy frame carrying an alpha plane on a picture larger than one group, whose extra channels are carried group by group rather than in the frame's global stream and are not followed there. Refusing is the honest answer to that one rather than composing without the alpha, because a frame blended by a plane of zeros is a frame that vanishes. Those are read now. A lossy frame whose alpha plane is larger than a group states no channel at all in its global modular stream, and libjxl ends such a stream at its header — no tree, no histograms and no arithmetic decoder to check the final state of; reading on into a tree that was never written is what took the groups' tokens. With that, each group's piece of the plane is read after its coefficients, and the plane comes back sample for sample what `djxl` decodes, in single frames of one group and of several and in lossy animations wider than a group. A single lossy frame used to hand back its colour without the alpha plane it had decoded; it now returns both. Four of the animations are kept as fixtures with `djxl`'s decode of every moment beside them — one grey with frames that cover only what moved, one carrying an alpha plane, one wider than a group, and one in colour — chosen so that the colour transform, the crop, the seam and the extra channel are each somebody's business rather than nobody's.

Asking the wider question the audit was for — whether any format is missing outright — comes down to comparing every extension ImageMagick can read against every extension this registry claims. Eighty names are on ImageMagick's side and not on this one, and the great majority are not formats: ImageMagick's own generated pictures (`gradient`, `label`, `plasma`, `xc`), names for formats already read here under another one (`.png24`, `.png32`, `.bmp2`, `.bmp3`, `.gif87`, `.pjpeg`, and `.dxt1`/`.dxt5`, which are DDS files and decode as such to within a pixel of ImageMagick), headerless dumps of raw samples, and documents and fonts. What is left after those are set aside is a short list, and it is now empty: Aseprite, which the next paragraph is about, Garmin's JNX, Brother's PES, AVCI and Canon's CR3. That count set documents and fonts aside, and the registry no longer does — it reads TrueType, OpenType/CFF, Type 1, PDF and Word — so by its own standard ImageMagick still reads five names this package does not: Mac `.dfont`, XPS, ImageMagick's own MPC cache and MVG drawing language, and Motif UIL. Each is an open issue in [`docs/MISSING-FORMATS.md`](https://github.com/Hawkynt/PNGCrushCS/blob/main/docs/MISSING-FORMATS.md).

JNX is a map rather than a picture — one file is many JPEG tiles, each covering a patch of ground, in one or more levels of detail — so it is registered as a multi-image format beside MPO and hands its tiles over as they are rather than pasting them into one raster the file says nothing about. No real JNX was to hand, so the layout was taken from ImageMagick's own coder and what this writes is given back to ImageMagick to judge, which is the direction that can be checked: ImageMagick opens a four-tile map written here, counts its four tiles and reports each one's size correctly, and its decode of the map is identical to its decode of the JPEG the map carries. The one detail worth naming is that a tile is stored without the two-byte start-of-image marker every tile would otherwise repeat, and the length beside it counts the bytes that are actually there.

PES came the same way and used to reach a different answer: a Brother embroidery file holds a needle path — a run of moves, each a delta on the last, split into blocks that each name a thread from a chart the file does not carry — so writing one from a picture was declined on the ground that deciding where every stitch goes is needlework rather than serialisation. The first half of that is still true and the second turned out to be a claim about ambition. Writing one does need a digitizing rule, and the rule here is the plainest that is honest: each same-colour horizontal run of pixels becomes one sewing stitch between its ends, the needle is repositioned between runs by a jump so no thread is drawn across a gap, a fully transparent pixel is skipped, a partly transparent one is composited onto the white cloth the renderer assumes, and the colour that survives is the nearest of the sixty-five named threads in the Brother chart. Runs sharing a thread are collected into one colour block, so a picture costs one block a thread rather than one a run. It is a fill and not a design — no underlay, no satin, no stitch-length limit below the format's own, no following of a shape's outline — and the Write tick means that and not a digitizer.

The judge is pyembroidery 1.5.1, someone else's implementation of PES and PEC, and the comparison is made on the stitches rather than on a rasterisation of them, because the picture a PES makes is the reader's choice where its stitches are not. A 64x48 picture built from eight chart colours is read back by pyembroidery as eight threads in those eight colours over an extent of 0–63 by 0–47; walking its 384 sewing stitches covers every one of the 3,072 source pixels, and the thread over each is the colour that pixel had — **nothing uncovered and nothing wrong**. A truecolour gradient over the same canvas comes back with the same coverage and 32 threads and every pixel differing, which is the chart rather than the writer: the mean distance from a source colour to the thread standing for it is 63 of the 442 the RGB cube is long, and the worst is 141. ImageMagick reads the same files and agrees about the extent, counting it as the distance between the outermost stitches where this counts the pixels needed to draw them, which is one more in each axis — the same measurement, counted differently. The one place the two readers disagree is a picture whose outermost rows are transparent, whose canvas survives only as a pair of jumps to the corners: pyembroidery counts those in its extent and ImageMagick does not, because ImageMagick measures only stitches that sew. A PES has no canvas field, so the format does not settle which of them is right.

Tajima's DST is the other embroidery format here and the one every commercial machine reads: a 512-byte text header (`LA:` label, `ST:` record count, `CO:` colour changes, the `+X`/`-X`/`+Y`/`-Y` reach from the start point, `AX`/`AY` end point, `MX`/`MY`/`PD` multi-volume fields) followed by three-byte records, each a balanced-ternary move of at most 121 tenths of a millimetre per axis with flags for jump, colour change (a stop is the same record), sequin mode and end. Reader and writer are converted from pyembroidery's MIT-licensed `DstReader`/`DstWriter`, including the step that reads three jumps after sewing as a trim, so the stitch list read here is pyembroidery's list for the same bytes entry for entry — checked against pyembroidery live, against its captured reads of committed fixtures on machines without it, and against all thirteen files of the dexvert Tajima corpus, whose header extents, record counts and colour-change counts also match what the stitches reach. The reader refuses what pyembroidery would draw wrongly instead of failing: no `LA:`/`ST:` header, a record without the two bits every record sets, stitch data that ends without an end record, and a design whose frame would exceed 2²⁸ pixels. Writing digitizes exactly as PES does — same-colour runs, jumps between them, one colour block per thread. Since a DST carries no colours, the writer names its threads in the extended header's `TC:` lines, which pyembroidery also reads: the header has room for 29, so a picture with no more than 29 opaque colours keeps them exactly and round-trips losslessly, and one with more is mapped to the Brother chart and the least-used threads folded together until 29 remain. A plain DST read without `TC:` lines is drawn in a fixed palette; colours from a companion `.inf`/`.edr` file are not read, because the registry hands a reader one file's bytes. `+Y` is written as the reach upward, as every corpus file has it; pyembroidery's writer swaps `+Y` and `-Y`.

AVCI turned out not to be a format at all. An `.avci` is a HEIF: the same boxes, the same item structure, the same `iloc` and `ipco`, with an H.264 access unit where an HEVC one would be and an `avcC` property where an `hvcC` would be. So it is read by the container code that was already here, with the H.264 decoder from the video package linked in beside the H.265 one that HEIF already borrowed, and `.avci` and `.avcs` join `.heic` and `.heif` as names of that one format rather than becoming a format of their own. ImageMagick is no help here — asked for AVCI it writes HEVC and calls it that — so the reference is libheif, which reads AVCI properly: a file built from an x264 intra frame is one libheif reports the brand, item and size of and decodes, and its decode is what this is measured against. The two agree to within two levels a sample, which is the rounding of the conversion out of YCbCr and the same allowance every other lossy comparison here makes.

CR3 was the last of them and the one that looked closed. It is an ISO base media file — the same boxes again — with Canon's own boxes inside two `uuid`s, and its sensor data coded with CRX, Canon's codec in the manner of JPEG-LS, lossless or over three levels of a reversible 5/3 wavelet (C-RAW). Both are decoded now — LibRaw's and DNGLab's CRX decoders are LGPL-2.1-only, so they were read for a description and the decoder written from that and Laurent Clévy's `canon_cr3` notes — and the Bayer mosaic is exposed as `Cr3File.Sensor`, with a dual-pixel raw's second track as `DualPixelSensor`; on six `raw.pixls.us` files (lossless from the M50 and RP, C-RAW from the RP, the two-tile dual-pixel EOS R, the R6 and the R50, CRX versions 1.0 and 2.0) every sample equals LibRaw's. The picture handed out is still the full-size preview the camera stored, or its thumbnail — a mosaic is not yet a picture — and the mosaic itself only where neither is there. The registry writer deliberately stops at that same boundary: an arbitrary `RawImage` is JPEG-encoded as the CR3 preview and wrapped in the same `ftyp`/Canon-`uuid`/`PRVW` structure; no CRX track, camera model, lens or exposure is fabricated. The Write tick therefore means a CR3 container carrying the requested picture, not a camera-authored raw capture. No CR3 was to hand and none could be produced, so the file the reader is measured on was built to the layout ExifTool reads, and ExifTool is what judges it: handed a file written here it reports the type as CR3, states the codec version out of the Canon box, and extracts the preview and the thumbnail byte for byte as they went in. The one detail that had to be taken from ExifTool's own tables rather than reasoned about is that the preview's JPEG begins at a fixed offset of forty-eight bytes into its `uuid` box, behind a header whose earlier fields disagree with the comments describing them.

The audit's third finding was a format that was simply absent. Aseprite is what ImageMagick writes for `.ase` and `.aseprite`, and nothing here read it — the entry above used to say the format was "not yet registered", which read as a decision and was not one; no reader existed. There is one now, and a writer with it. A sprite is a stack of layers rather than a raster, so the reader composes the first frame's visible cels in layer order, each at the offset its own chunk states, and refuses a blend mode other than normal rather than approximating one. Reading ImageMagick's own 64x48 sprite gives back the picture ImageMagick was given to make it, every pixel identical.

The judge for that one had to be chosen with care, because the obvious judge does not work: ImageMagick cannot read an Aseprite sprite at all. Handed the file it wrote itself, it returns a canvas of zeroes at zero alpha, and it returns exactly the same thing for the file written here — the two decodes are identical and both are empty. So the comparison is against the picture the sprite was made from rather than against ImageMagick's reading of the sprite, and `.ase` and `.aseprite` are named in the corpus test's exclusions and the writer's, in both cases saying that the tool's verdict would be about its own reader. That leaves the writer without an independent judge, which is recorded as unverifiable rather than counted as a pass, in the same way as every other format nothing else here can read.

Mapletown ML1 is the entry that changed its answer, and the reason is worth keeping. It was listed below as unwritable because the format is a drawing rather than a raster: horizontal runs of colour, with a chain stroke that walks down the picture ahead of the scan to lay an outline the runs then stop at. That bears on how good a file is, not on whether it is one — runs alone tile a picture exactly, the chain bit is simply zero, and what comes out is longer than the drawing program would have made of the same picture and is the same picture. RECOIL 6.4.5 owns the only other ML1 decoder and it agrees: eighteen files written here — 1x1 up to 640x400, flat, checkerboard, nine grey levels, a full 128-colour palette, runs wrapping past the end of a row — decode identically on both sides across all 1,020,117 channel values, and the acceptance and round-trip pairings carry a 320x200 one so a regression shows up without the sweep. A picture the stream itself cannot state is refused by name rather than truncated: a corner is sixteen bits, and the marker that ends an image is a length, which stops at twenty-one. Colour is the one thing that does not survive untouched, and it cannot — a Mapletown colour is a number in base nine with a digit per channel, 128 of them to a picture — so `FromRawImage` reduces to that palette and hands back exactly what the file will hold, and a picture already inside it round-trips byte for byte.

DCTV is the one entry here whose writer is honestly lossy, and saying so is the point of this paragraph. A DCTV file is an ordinary ILBM whose pixel values are not colours: two adjacent 4-bit pixels form one 8-bit sample of a composite television waveform, the decoder recovers luminance as the mean of two neighbouring samples and chrominance as their second difference, and chrominance is carried at half the horizontal and half the vertical rate. A picture therefore cannot survive the round trip exactly, and no encoder can make it — that is the encoding, not a shortcut. What is refused instead is what the format cannot carry at all: a screen under 264 pixels wide, which cannot hold the synchronisation sequence the decoder looks for; one over 2,048; and an odd width, which would strand a sample with no partner at the right edge. Digital Creations never published any of this, so nothing here was reasoned out: the colour map and the signature line are copied byte for byte out of genuine DCTV files, where all four agree exactly, and the reconstruction follows RECOIL. Reading those four files — both the interlaced and the non-interlaced screen — this decoder and `recoil2png` produce identical pictures, 0 differing bytes of 1,059,840, 1,245,312 and 2,181,120. Encoding each of those pictures back and handing the result to `recoil2png` returns them at 30.0 to 36.6 dB PSNR, mean absolute error 2.1 to 4.0 a sample, in files within a few per cent of the size the DCTV software itself produced; the error that remains is the two-sample average and the halved chrominance rate, and it concentrates at the first and last few columns of each line, where the reconstruction has no earlier sample to average against and no partner to pair with — visible in genuine DCTV files as the dark border down their left edge.

ECI Graphic Editor is the case for reading the Read column as what it is — a note that a reader is registered, not that it works. This one decoded 160 by 200 as a multicolour screen and its own remarks admitted the reference decoder disagreed on nearly every pixel; four earlier attempts had gone looking for the colour rule behind multicolour's pattern 11, which does not exist, because the format is not multicolour. ECI is Extended Colour Interlace: two high-resolution FLI frames, one bit a pixel, averaged on alternate fields, in two sixteen-kilobyte banks that each carry a bitmap and eight video matrices. The `.ecp` form is the same payload behind a run-length coder, which is now unpacked rather than read as though it were raw. Both forms decode identically to RECOIL 6.4.5 on noise probes that exercise every bit pattern and every matrix nibble of both frames. The writer follows from that layout: eight pixels of one raster line are described by two matrix bytes naming two colours each, so a group can show the four blends of a two-by-two grid and no more — `FromRawImageExact` fits that grid or refuses by name, while the registry's path optimises the two frames in turn and approximates, which beats a single FLI frame by a sixth of the squared error on a full-colour gradient. RECOIL reads what is written back to the picture that went in, and the comparison bites: packing the matrices at 1000 bytes rather than a page apiece, the plausible wrong guess, drops that agreement to 15 per cent.

Fun Painter II is the case that shows why a tick in the Read column is worth less than it looks. A reader was registered, so the column said yes; what it decoded was not the picture. The format stores two interlaced FLI screens and the reader drew one of them, over a payload it had never unpacked, at the 160 by 200 a single multicolour screen stores rather than the 296 by 200 the two fields are shown at — and its own remarks said as much, having measured a tenth of the sampled pixels against RECOIL, which is what chance gives. Both halves are settled now against RECOIL 6.4.5, which has `RECOIL_DecodeFunUnpacked`: thirty-six probes — packed and unpacked, black, striped, and byte-for-byte random so every colour source and every bit pattern is exercised — decode identically on both sides, 59,200 pixels each with nothing differing. The interlace then makes writing exact rather than approximate, which is unusual for this family. Averaging two of the machine's sixteen colours gives 135 distinct results from 136 pairs, so a blended pixel names the pair behind it; the fields line up on odd columns and straddle each other on even ones, so a scanline is a chain, and one sweep along it settles which field owns which pixel. A picture the two fields can hold therefore comes back exactly — read a file, write it again, and RECOIL decodes both to the same 59,200 pixels — and one they cannot is refused by name rather than quietly approximated, which is what `FunPainterFile.FromRawImageExact` is for. Corrupting one byte of either bitmap, either set of video matrices or the colour memory the two share moves RECOIL's decode, so the comparison is known to bite rather than merely to pass.

PowerPoint left the read-only list too, and its two halves left for different reasons. The modern half is an Open XML package — a ZIP of parts with a content-type map and a graph of relationships over them — and building one is serialisation rather than authoring. A `.pptx` written here carries a presentation, a slide master, a slide layout, a theme and one slide holding the picture; a `.docx` carries it as an inline drawing in the document body; an `.xlsx` carries it in a worksheet drawing anchored at A1. The macro-capable names take their own main-part content types and deliberately carry no VBA project, because a picture is not one. Word and Excel are registered beside PowerPoint rather than hidden inside it, since one package builder answers all three and a document that carries pictures is the same kind of entry whichever application wrote it.

LibreOffice 26.8 is the judge and it is a real one: each of the ten packages — `.pptx`, `.ppsx`, `.potx`, `.pptm`, `.docx`, `.dotx`, `.docm`, `.xlsx`, `.xltx`, `.xlsm` — opens under the application its content type claims, Impress, Writer or Calc, and exports to PDF with the picture on the page at the 64x48 it went in at, to within the JPEG re-encoding PDF export performs. Beside that the archives are audited against what ECMA-376 asks of an OPC container rather than against our own reader: every part is well-formed XML, every part is covered by a Default or an Override in `[Content_Types].xml`, every Override names a part that is present, every relationship resolves to a part in the archive, and the package relationship part exists. `file(1)` names the `.pptx` a PowerPoint 2007+ document from the archive alone.

The legacy half claims far less, and the tick has to be read narrowly. A `.ppt` written here is a compound file whose only stream is `Pictures`, holding one OfficeArt PNG BLIP — the image carrier the reader walks, allocated out of the regular FAT so its first sector is also the offset the compatibility walk starts at. `olefile` 0.47, an independent implementation of the compound file format, opens it, finds that stream, parses the record, and the PNG inside is byte for byte the picture that went in. What it is not is a presentation: there is no `PowerPoint Document` stream, no slide, no persist directory, and LibreOffice accordingly declines to open it as one — it falls back to importing the file as text and draws nothing. So the legacy tick means a compound document carrying the requested picture where the legacy reader looks for it, and the OOXML names are the ones that make a document another program will show. The reader gained the rest of MS-ODRAW along the way — a real compound-file walk instead of a raw scan from offset 512, every BLIP in the `Pictures` stream rather than the first, JPEG, DIB, TIFF, EMF, WMF and PICT records, both the one-UID and the two-UID instance of each, every page of a multi-page TIFF, and a BLIP inlined in an FBSE — and that is a statement about what the code accepts, not a measured one. What the tests cover is PNG and JPEG in a `Pictures` stream; no genuine presentation carrying a metafile BLIP was to hand to judge the rest against, so those paths are recorded as unverified in the same way as every other format nothing here can check.

Formats no installed tool writes are judged the other way round — what we write is handed to RECOIL, ImageMagick, XnView and IrfanView (whichever are present) and must be accepted; `WriterAcceptanceTests` walks the whole registry so a new writer is covered the day it appears. A format nothing else knows is recorded as unverifiable rather than counted as a pass.

Spectrum 512 Smooshed is the newest entry judged that way, and acceptance was not the bar it was held to. It used to be read-only on the ground that the packing was unspecified, which was wrong twice over: the packing is documented, and what stood in for a decoder returned nothing at all — `ToRawImage` refused every file. Both directions exist now. The bitmap goes out in byte-wide vertical strips under a run-length coder whose runs are three to 130 bytes and whose literals are one to 128; the palette goes out as a bitstream, a fourteen-bit map naming which of a scanline's entries follow and nine bits for each named colour. Which of the two bitmap layouts a file uses is stated by nothing in it — the reference decoder reads that from the parity of the very last byte, so ours ends on an even one, and the plane-by-plane layout is exercised by a file built for it.

Eight probes chosen for what they put through those two coders — all black, one flat colour, the full fourteen-colour budget in bars, the same with black beside it, one-pixel vertical stripes so the run coder can shorten nothing, a different palette on each of the 199 scanlines, colour changes sitting on the palette-reload boundaries, and 63,680 random pixels from 199 random palettes — are written, decoded by `recoil2png` from RECOIL 6.4.5, and compared to the picture that went in: **zero differing samples on all eight**, 191,040 samples apiece, and our own reader gives the same eight back exactly. Putting one bit of the palette map out of order costs four of the eight, so it is the comparison that proves this rather than the file merely opening.

The colour budget is where the format's limit bites, and it is smaller than the sixteen pens suggest. A scanline's packed palette states fourteen entries; entries 0 and 15 have no bit and are black by definition in each of the three zones a line carries, so pen 0 and pen 15 draw black wherever they appear. A picture inside that — 320x199, at most fourteen colours beside black on every scanline — round-trips exactly. `FromExactRawImage` refuses anything else by name, naming the scanline and the count, rather than quantising it down to fit: a sixth of a picture's colours replaced by the nearest survivor is not the picture that went in, and nothing in the file would have said so. The registry's writer contract asks for a file out of an arbitrary picture, so `FromRawImage` samples to size and reduces the scanlines that overflow — it leaves the ones that do not alone, so a picture the format can hold comes back unchanged through that path as well. Colours are snapped to the ST's three-bits-a-primary palette either way, which is every colour the machine has.

Graph2FontScroll needs that judgement more than most, because nearly everything it writes goes into files it only names. A .vsc is a list; the picture is in the Graph2Font projects the list points at, so a tool accepting the .vsc alone would say nothing about them. RECOIL resolves the names itself, from the path, which is what makes it able to tell. Scrolls of one, two and four screens written here decode through `recoil2png` to the same pixels this package reads back from the same files. The comparison is controlled by spoiling a project two ways: one flipped colour byte, which RECOIL accepts and draws differently, and an impossible column count, which it refuses outright.

A caution about the Read column: it is `SupportsRead` from the registry, which says a reader is registered for the format, not that the reader returns a picture. Two entries currently take the tick without earning it. `IconLibrary` refuses in `ToRawImage` for every file, honestly and by name, because the icons inside a library are not pulled out here. `Bpg` is the subtler case and the more instructive one: it reads, but only what this package itself writes — both of Fabrice Bellard's own sample files are refused, `lena512color.bpg` for carrying no sequence parameter set and `clock.bpg` for being animated — because the transform-coded path still expects parameter sets a real BPG file does not carry. A format can hold a Read tick and a Write tick and still round-trip only with itself. `IffSham` was the other until its sliced-HAM decoder went in, and it now reads and writes for real. Two more did until recently: `Spectrum512Smoosh` threw on every file and `IffDctv` rendered its compressed body as grey noise, both while showing a tick, and both were found only because someone came to write them. Treat a tick here as "the format is recognised"; the paragraphs above say which readers have been measured against another implementation, and that is the claim worth trusting.

The PE resource path is the case for measuring rather than reasoning, and it stayed broken for exactly as long as nobody did. A cursor image is one DIB with the XOR bitmap stacked on the AND mask, so `BITMAPINFOHEADER.biHeight` is twice what is displayed — documented, that part, in as many words. What is not documented is that `RT_GROUP_CURSOR`'s `CURSORDIR` repeats that doubled value while a standalone `.cur` file's directory carries the plain display height. Microsoft's `CURSORDIR` reference calls the field "the height of the cursor, in pixels" and stops there; read literally it denies the doubling, and reading it literally is how the halving came to be deleted from this reader on the grounds that the field "is already the display height". Every producer says otherwise: rc.exe 10.0.26100 with link.exe 14.51 turns a `.cur` stating 128, 96, 64, 48 and 32 into a group stating 256, 192, 128, 96 and 64, and the cursor groups shipped in `user32.dll` and `comctl32.dll` — built by nothing of ours, years apart — state `dirH == biHeight` throughout. `RT_GROUP_ICON` genuinely does not double, which the same rc.exe run over the same two geometries shows side by side.

The writer and the reader had that backwards in both directions at once, and the two mistakes were exact inverses, so a PE written here and read back here returned the original number and every round trip passed while the files agreed with nothing Windows produces. In the other direction a genuine link.exe DLL came out as a `.cur` whose 128-pixel entry read 0 — the doubled 256 truncated into a byte — and 0 in that field means 256, so the corruption changed the entry's meaning rather than only its value. That is the whole argument against self-verification in one number. What holds it now is external in both directions: a DLL the Microsoft toolchain produced is committed beside the `.cur` and `.ico` it was produced from, the reader has to rebuild those directories from it, the writer's group directory has to match field for field the one link.exe wrote for the same input, and on Windows the loader is asked directly what it finds in a PE this writer produced. The Oracle column still reads `none`, because none of that is a tool rebuilding the picture, which is what that column claims.

### HP-GL authoring

`Hpgl` writes arbitrary raster input as standard HP-GL pen geometry: alpha is composited onto white, colours are reduced to the modelled eight-pen carousel, adjacent pixels using the same pen are joined into filled rectangles, and sources above 512 pixels on either side are sampled down with their aspect ratio intact to keep plot size bounded. The output deliberately uses ordinary `IN`/`SP`/`PU`/`RA` commands rather than a private raster payload.

This list used to be far longer, and the entries that left it did so by argument rather than by anyone's afternoon. It once declined the camera-raw formats on the ground that a CR3 built from arbitrary pixels would state a sensor, a lens and an exposure that never happened; it declined TrueType because a font is not a picture, ElectricImage because this package cannot produce a true example of one, a Half-Life model because it carries skins rather than an image, PES because putting every stitch somewhere is needlework, and PowerPoint because a slide deck is a document model this package does not have. Those writers now exist and are registered, and each states in its own row and remarks what it does and does not claim to be — a CR3 whose metadata describes the preview it wraps rather than a capture that never happened, a font whose glyphs are the traced runs of the raster it was given. The objection they answer was never that the bytes could not be produced; it was that producing them would assert something untrue. Where a row cannot make that claim honestly it says so.

### Casio BAY sensor writing

The Casio BAY writer packs the complete Bayer mosaic in all 21 layouts, including the masked margins and reserved bits from a decoded capture. RGB export uses the active size and CFA of one of those layouts. [Casio BAY specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/CasioBay/SPEC.md).

### Registered but read-only

These 46 entries read but have no writer. **Coding under a patent pool**: JpegXs — bare codestreams and files with boxes are read; there is no writer, because coding JPEG XS is covered by patents of a licensing pool. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/JpegXs/SPEC.md). **Camera capture data**: HasselbladFff — read-only by design (#599). Reads 16-bit CFA strips, the pair-packed Hasselblad lossless JPEG derivative, independent raw directories and stored shots, and Ixpress CFA/RGB payloads. Refused by name: unsupported compression, planar samples, non-Bayer CFA and unsupported JPEG point transforms or restarts; maximum 120 million stored samples per capture. Verified sample-exact on 22 real FFF/3FR files; proprietary maker-note calibration, Hasselblad full-resolution composite layout and physical 4/16-shot captures remain unverified. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/HasselbladFff/SPEC.md). PhaseOne — reads the Phase One IIQ private directory with its uncompressed, RAW 1 and 2, IIQ L, S, Sv2 and L16 sensor codecs, and ZIP-based EIP packages, keeping the stored CFA samples and applying the calibration only when a picture is developed; writing is outside the format scope (#602). Verified sample-exact against LibRaw on 35 real captures (IIQ L, S, Sv2 and L16, from the P 20+ to the IQ4 150MP and Leaf Credo); RAW 1 and 2, CAP and EIP are verified on constructed files only. [Format notes and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/docs/PHASE-ONE-IIQ.md). QuickTake — reads the 100 predictive and 150 Kodak RADC sensor mosaics at 320×240 and 640×480. QTK authoring is out of scope; the separately transferred camera thumbnail has no established embedded-file layout. See the [reader contract](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/QuickTake/SPEC.md) for provenance and oracle setup. Lytro — reads F01 and Illum light-field packages: the raw 12-bit/10-bit sensor frame, embedded JPEG/PNG previews, Desktop depth and confidence tables and Desktop H.264 focal/parallax stacks, with the JSON metadata kept verbatim; writing is out of the issue's scope, and an arbitrary picture cannot be turned into an authentic light-field capture. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Lytro/SPEC.md). MinoltaRd175 — the RD-175's three-CCD capture is reassembled into its 1534x986 GRBG mosaic exactly as LibRaw does, recognised by its fixed file length; writing is out of the issue's scope and would mean inventing the interpolated red/blue columns. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/MinoltaRd175/SPEC.md). SonyArq — Sony's pixel-shift composites are read with their four samples per pixel (R, G, G, B), black levels, white balance and crop, and developed without demosaicing; the issue puts the writer out of scope. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/SonyArq/SPEC.md). FotomanPixtura — the Logitech Fotoman Pixtura's `.pxn` capture (signature `PXN`, a 768x512 Kodak RADC mosaic) is decoded with the shared RADC decoder; RADC is lossy and has no encoder to hold a writer to. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/FotomanPixtura/SPEC.md). SinarSti — CaptureShop's one-shot and four-shot `.sti` captures are read (each exposure's 16-bit mosaic and the four-shot composite merged as LibRaw does, white balance from the Neutral setting); the issue puts the writer out of scope. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/SinarSti/SPEC.md). **Thermal camera data**: Flir and FlirFpf — read-only by design (#609). Flir reads FFF frames in either byte order from `.fff`, `.seq` and `.csq` files and, through `FlirReader`, from radiometric JPEGs (APP1 `FLIR` parts joined in part order; the registry keeps these as JPEG photos), with uncompressed, PNG (byte-swapped counts) and JPEG-LS sensor counts as unscaled 16-bit grey, CameraInfo calibration and Planck temperatures, and keeps unknown records; FlirFpf reads FPF Public Image Format exports in its four pixel formats. Refused by name: broken directories, records past the data, missing or duplicated JPEG parts. FPF rests on header tables and synthetic files; no FPF sample was available. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md). **Console textures held in GPU memory layout**: Source2Texture — Valve's compiled `.vtex_c` resources are read (every VTEX format ValveResourceFormat decodes except A8, including LZ4- or Zstandard-compressed levels and embedded PNG, JPEG and WEBP levels); they come out of Valve's resource compiler with engine metadata a plain picture does not carry, so nothing would consume a hand-written one. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Source2Texture/SPEC.md). **Holders of other files rather than pictures of their own**: Ipg — a tileset carries whole files of other formats, so writing one means deciding what belongs in a collection rather than serialising a picture. TitleMaker — a DOS executable showing one of four GIF displays (VGA, EGA, CGA, monochrome EGA); its stub is shareware code this repository cannot ship, so new files come only from the typed `TitleMakerWriter` with a TITLEMAK.BIN the caller supplies. Reads and writes back the original stub and GIF bytes exactly; DEMO.EXE from the 1991 archive decodes as Pillow decodes it. [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/TitleMaker/SPEC.md). **Microscope acquisition series**: TiaSeries — FEI/Thermo TIA `.ser` series, versions 0x0210 and 0x0220, with their spectra, images, calibrations and tags, and the `ObjectInfo` XML of the `.emi` beside them kept as text; every element equals what ncempy and RosettaSciIO read. Writing is out of the issue's scope (#719). [Format specification and sources](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/TiaSeries/SPEC.md). **Embroidery stitch files nobody writes, or whose layout could not be checked**: Toyota10o, Toyota100, BitsVoltsBro, ElnaEmd, EltacExy, FortronFxy, InbroInb, MitsubishiMit, AmecoNew, GunoldStc, DataStitchStx, ZengHsingZhs, JanomeJpx and SpxEmbroidery are each read as pyembroidery's reader of the same name reads them, stitch for stitch on public samples; no open writer exists for any of them, and several headers hold fields nobody has documented. ZskDsz (also Gold Thread GT), ZskDsb and ZskZxy are read as pyembroidery reads them; no open writer exists, and which header fields ZSK machines require is unverified. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md). Shv — neither pyembroidery nor libembroidery writes Husqvarna Viking SHV. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Shv/SPEC.md). Csd — read as libembroidery reads it; nothing writes CSD to check a writer against. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Csd/SPEC.md). Ksm and PfaffMax — libembroidery's writers disagree with its own and pyembroidery's readers, so no layout is checked. Phb and Phc — read on the PEC code the PES reader uses; no writer anywhere to check against. BrotherPmv — a sewing-machine utility stitch of at most 100 points in one thread: patterns are written at stitch level by BrotherPmvWriter, but no picture fits the format. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/BrotherPmv/SPEC.md). Sew — the header between the colour table and the stitches (0x1D78) is undocumented and differs per producer. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Sew/SPEC.md). EmbroideryDat — nothing writes Barudan or Sunstar DAT and the Sunstar header is undocumented. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/EmbroideryDat/SPEC.md). Vp4 — Premier+ 2 designs are read (colour blocks, threads, stops with their messages, hoop, the artwork PNG); no writer because parts of the header and the artwork record are not understood and nothing but Premier+ could check a written file. Verified against the VP3 published beside each of 9 real files. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Vp4/SPEC.md). Ofm — only the embedded preview is read; the design is stored as undocumented digitizing objects. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Ofm/SPEC.md). WilcomEmb — only the TrueView and design-icon previews are read; the stitch data is encrypted and no open description exists. [Format notes](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#wilcom-emb-wilcomemb). **Deliberately not written** because there is no structure to write one back into: EmbeddedDibPreview, a heuristic search for a DIB preview inside drawing and project containers whose layout is not documented here. **Not written** because the codestream had to be recovered from files alone: MrSid — its row reads the header, the metadata database and the georeferencing for every generation, and decodes the pixels of 8-bit MG2 files of one or three bands (MG2 decodes exact except for ±1 at rounding ties on ≤0.0095% of samples) and of four (CMYK, converted to RGB), of 8-bit MG3 files of one or three bands and of 8-bit MG4 files in their two known band layouts (R, G, B, near infrared and alpha; colour and alpha), as RGBA with the near-infrared band dropped, the first layout at 16 bits too; other band layouts are refused by name. The wavelet codestream is unpublished, the only decoder is licensed on terms that forbid recovering it, and the only encoder is Extensis' commercial GeoExpress.

## 🚀 Quick start

```csharp
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

var input = new FileInfo("mystery.bin");
var format = FormatRegistry.DetectFromFile(input);
var raw = FormatRegistry.Read(input);
var png = FormatRegistry.Write(raw!, ImageFormat.Png);
File.WriteAllBytes("out.png", png!);
```

### Detect from different inputs

```csharp
ImageFormat fromExtension = FormatRegistry.DetectFromExtension(".webp");
ImageFormat fromMime = FormatRegistry.DetectFromMimeType("image/png");
ImageFormat fromBytes = FormatRegistry.DetectFromBytes(headerBuffer);

using var stream = File.OpenRead("photo.bin");
ImageFormat fromStream = FormatRegistry.DetectFromStream(stream);

var (detected, replay) = FormatRegistry.DetectFromStreamRewound(networkStream);
RawImage? image = FormatRegistry.Read(replay);
```

### Read and normalize any image

```csharp
RawImage? image = FormatRegistry.Read(new FileInfo("anything.tga"));
if (image != null) {
  Console.WriteLine($"{image.Width}x{image.Height} {image.Format} HasAlpha={image.HasAlpha}");
  byte[] rgba = image.ToRgba32();
}
```

### Encode a `RawImage`

```csharp
var raw = new RawImage {
  Width = 256,
  Height = 256,
  Format = PixelFormat.Rgba32,
  PixelData = pixelBytes,
};

byte[]? png = FormatRegistry.Write(raw, ImageFormat.Png);
byte[]? webp = FormatRegistry.Write(raw, ImageFormat.WebP);
byte[]? qoi = FormatRegistry.Write(raw, ImageFormat.Qoi);

using var output = File.Create("out.bmp");
bool ok = FormatRegistry.Write(raw, ImageFormat.Bmp, output);
```

### Look up extensions and MIME types

```csharp
string ext = FormatRegistry.PrimaryExtension(ImageFormat.Jpeg);
var aliases = FormatRegistry.AllExtensions(ImageFormat.Jpeg);
string mime = FormatRegistry.PrimaryMimeType(ImageFormat.WebP);
var mimes = FormatRegistry.AllMimeTypes(ImageFormat.Png);
```

### Inspect and filter capabilities

```csharp
var roundTrippable = FormatRegistry.AllFormats
  .Where(e => e.SupportsRead && e.SupportsWrite)
  .OrderBy(e => e.Name);

var multiImage = FormatRegistry.AllFormats.Where(e => e.SupportsMultiImage);
var mimed = FormatRegistry.AllFormats.Where(e => e.MimeTypes.Length > 0);
```

### Cross-format conversion

```csharp
File.WriteAllBytes(
  "out.png",
  FormatRegistry.Write(FormatRegistry.Read(new FileInfo("in.tga"))!, ImageFormat.Png)!);
```

### Metadata without decoding pixels

```csharp
var entry = FormatRegistry.GetEntry(ImageFormat.Jpeg);
ImageInfo? info = entry?.ReadImageInfo?.Invoke(File.ReadAllBytes("photo.jpg"));
if (info is { } meta)
  Console.WriteLine($"{meta.Width}x{meta.Height} @ {meta.BitsPerPixel}bpp ({meta.ColorMode})");
```

`ReadImageInfo` is `null` when a format has no fast metadata-only path; callers can fall back to `Read`.

### Multi-image formats

```csharp
var entry = FormatRegistry.GetEntry(ImageFormat.Tiff);
if (entry?.SupportsMultiImage == true) {
  int pages = entry.GetImageCount!(new FileInfo("multi.tif"));
  for (var i = 0; i < pages; ++i) {
    RawImage? page = entry.LoadRawImageAtIndex!(new FileInfo("multi.tif"), i);
    // ...
  }

  var allPages = entry.LoadAllRawImages!(new FileInfo("multi.tif"));
}
```

## 🧭 Key types at a glance

### `FormatRegistry`

| Member | Purpose |
| --- | --- |
| `DetectFromExtension(string)` | Map an extension to `ImageFormat`. |
| `DetectFromMimeType(string)` | Map MIME type or alias to `ImageFormat`. |
| `DetectFromBytes(ReadOnlySpan<byte>)` | Detect from magic bytes/custom signature logic. |
| `DetectFromStream(Stream, int)` | Detect while restoring seekable-stream position. |
| `DetectFromStreamRewound(Stream, int)` | Detect and return a replayable stream for non-seekable inputs. |
| `DetectFromFile(FileInfo)` | Magic detection with extension fallback. |
| `Read(FileInfo / byte[] / Stream)` | Detect and decode to `RawImage`. |
| `Write(RawImage, ImageFormat)` | Encode to bytes when a writer exists. |
| `Write(RawImage, ImageFormat, Stream)` | Encode directly to a stream. |
| `GetEntry(ImageFormat)` | Get extensions, MIME types, signatures and capabilities. |
| `PrimaryExtension` / `AllExtensions` | Canonical extension and aliases. |
| `PrimaryMimeType` / `AllMimeTypes` | Preferred MIME type and aliases. |
| `AllFormats` | Enumerate every registered format. |
| `SupportedReadFormats` / `SupportedWriteFormats` | Enumerate by capability. |

### `FormatEntry`

The source generator produces typed registry entries rather than using runtime reflection. The public record carries the format identity, names/extensions/MIME types, capabilities/signatures/detection priority, read/write delegates, optional metadata reader, and optional multi-image delegates.

Key computed properties are:

| Property | Meaning |
| --- | --- |
| `PrimaryMimeType` | First registered MIME type, otherwise `application/octet-stream`. |
| `SupportsRead` | A reader is registered. |
| `SupportsWrite` | A conversion from arbitrary `RawImage` is registered. |
| `SupportsMultiImage` | Image count/index/all-image delegates are registered. |

### `MagicSignature`

```csharp
public readonly record struct MagicSignature(
  byte[] Signature,
  int Offset,
  int MinHeaderLength);
```

Signatures are emitted from `[FormatMagicBytes(...)]`; `MinHeaderLength` prevents matchers from reading beyond the supplied header.

### `ImageFormat`

`ImageFormat` is generated at compile time. `Unknown = 0`; every discovered image format contributes another member. Consumers should not copy a hand-maintained enum list into application code—use the package's generated enum/registry.

### `RawImage`

```csharp
public sealed class RawImage {
  public required int Width { get; init; }
  public required int Height { get; init; }
  public required PixelFormat Format { get; init; }
  public required byte[] PixelData { get; init; }

  public byte[]? Palette { get; init; }
  public int PaletteCount { get; init; }
  public byte[]? AlphaTable { get; init; }

  public bool IsIndexed { get; }
  public bool HasAlpha { get; }

  public byte[] ToBgra32();
  public byte[] ToRgba32();
  public byte[] ToRgb24();

  public static int BytesPerPixel(PixelFormat format);
  public static int BitsPerPixel(PixelFormat format);
}
```

### `PixelFormat`

| Value | Layout | Bits |
| --- | --- | ---: |
| `Bgra32` | B, G, R, A | 32 |
| `Rgba32` | R, G, B, A | 32 |
| `Argb32` | A, R, G, B | 32 |
| `Rgb24` | R, G, B | 24 |
| `Bgr24` | B, G, R | 24 |
| `Gray8` | grayscale | 8 |
| `Gray16` | 16-bit grayscale | 16 |
| `GrayAlpha16` | grayscale + alpha | 16 |
| `Indexed8` | palette index | 8 |
| `Indexed4` | packed palette index | 4 |
| `Indexed1` | packed palette index | 1 |
| `Rgba64` | 16-bit R/G/B/A | 64 |
| `Rgb48` | 16-bit R/G/B | 48 |
| `Rgb565` | 5/6/5 RGB | 16 |

### `FormatCapability`

`FormatCapability` contains format-level flags such as `HasDedicatedOptimizer` and `MultiImage`. Per-format geometry/palette/display restrictions are modeled separately through `VideoMode` rather than being flattened into capability bits.

### `VideoMode`

```csharp
public sealed record VideoMode(
  string Name,
  (IntegerRange Width, IntegerRange Height)[] Dimensions,
  IntegerRange[]? AllowedPaletteRanges = null,
  FixedPalette[]? AvailablePalettes = null,
  PixelAspectRatio? PixelAspectRatio = null,
  DisplayFilter DisplayFilter = DisplayFilter.None,
  string? Description = null);
```

A format declares its selectable modes through `IImageFormatMetadata<TSelf>.VideoModes`. Multiple resolutions sharing one palette profile stay in one mode; palette variants for the same dimensions belong in `AvailablePalettes`.

Representative declarations include:

```csharp
// Arbitrary-resolution full colour.
static VideoMode[] VideoModes => [
  new("Default", [(IntegerRange.Any, IntegerRange.Any)])
];

// Atari ST NeoChrome.
static VideoMode[] VideoModes => [
  new("Low resolution", [(320, 200)], [16]),
  new("Medium resolution", [(640, 200)], [4]),
  new("High resolution", [(640, 400)], [2]),
];

// CGA palette variants stay attached to the same geometry/profile.
static VideoMode[] VideoModes => [
  new("4-colour", [(320, 200)], [4],
      [_LowIntensity0, _HighIntensity0, _LowIntensity1, _HighIntensity1]),
  new("Monochrome", [(640, 200)], [2], [_MonochromePalette]),
];

// NES CHR can additionally describe pixel aspect and display filtering.
static VideoMode[] VideoModes => [
  new("Tilesheet (2bpp)",
      [(128, new IntegerRange(8, 8192, step: 8))],
      [new IntegerRange(2, 4)],
      [_NesMaster64],
      (8, 7),
      DisplayFilter.NtscComposite),
];
```

### `ImageInfo`

```csharp
public readonly record struct ImageInfo(
  int Width,
  int Height,
  int BitsPerPixel,
  string? ColorMode = null,
  string? Compression = null,
  int FrameCount = 1);
```

It is the lightweight metadata result for formats that can inspect dimensions/properties without a full pixel decode.

## 🏗️ Registry and detection architecture

`FileFormat.Registry.Generator` scans the compilation and referenced format assemblies at build time for the static image contracts and emits the `ImageFormat` enum plus registration code wired directly to the concrete static methods. There is no runtime reflection step.

Detection runs priority-ordered custom `MatchesSignature(ReadOnlySpan<byte>)` logic for formats that need more than fixed magic bytes, then the generated magic-signature table. `DetectFromFile` falls back to extension only after byte-level detection fails.

MIME types come from `[FormatMimeType(...)]`. The first annotation is the primary MIME type and later values are aliases; formats without a MIME annotation simply expose no registered MIME values rather than receiving guessed ones.

## 📚 Extended format-family reference

The exact current Read/Write/Multi-image state for every individual entry remains `FormatRegistry.AllFormats`. The tables here preserve the package's long-form inventory without freezing old capability counts or resurrecting obsolete states.

### Lossless / scientific / HDR long tail

| Family / format | Coverage note | Reference |
| --- | --- | --- |
| Farbfeld | simple 16-bit-per-channel lossless raster | [farbfeld](https://tools.suckless.org/farbfeld/) |
| [KOLOR Raw (KRO)](https://paulbourke.net/dataformats/kro/) | version 1: 8/16-bit unsigned and 32-bit float samples, any band count kept bit-exact on the file model; 1–4 bands map to grey, grey-alpha, RGB and RGBA; GDAL agrees with reader and writer | [GDAL KRO driver](https://gdal.org/en/stable/drivers/raster/kro.html) / [specification and tests](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Kro/SPEC.md) |
| Netpbm PBM/PGM/PPM/PAM/P7 | portable bitmap/graymap/pixmap/anymap family | [Netpbm](http://netpbm.sourceforge.net/doc/) |
| Analyze 7.5 | medical/scientific volume imagery | [Analyze 7.5](https://eeg.sourceforge.net/ANALYZE75.pdf) |
| MetaImage `.mhd` / `.mha` | ITK MetaIO image data | [MetaImage](https://itk.org/Wiki/ITK/MetaIO) |
| MRC2014 | electron microscopy/volume data | [CCP-EM MRC](https://www.ccpem.ac.uk/mrc_format/mrc2014.php) |
| [FreeSurfer MGH / MGZ](https://en.wikipedia.org/wiki/FreeSurfer) | volumes of the head, labels and surface values (`.mgh`, under gzip `.mgz`), every voxel type and frame, with geometry, scan parameters, commands and colour table | [MghFormat](https://surfer.nmr.mgh.harvard.edu/fswiki/FsTutorial/MghFormat), [nibabel](https://nipy.org/nibabel/reference/nibabel.freesurfer.html) |
| DICOM | medical image/container paths | [DICOM](https://www.dicomstandard.org/) |
| [Arc/Info ASCII Grid](https://en.wikipedia.org/wiki/Esri_grid) | heights and other measurements as text (`.asc`, `.grd`), whole numbers or fractions, with no-data, georeferencing and a `.prj` beside it | [Esri ASCII raster format](https://desktop.arcgis.com/en/arcmap/latest/manage-data/raster-and-images/esri-ascii-raster-format.htm) |
| [Datum shift grids](https://en.wikipedia.org/wiki/Geographic_coordinate_conversion#Grid-based_method) | what to add to a position or height to change the geodetic datum: NTv2 (`.gsb`, either byte order, grids within grids, shift and accuracy of latitude and longitude), NOAA VDatum (`.gtx`, single and double precision, nodes without data), NADCON, GEOID90 to 96 and VERTCON 2 (`.los`, `.las`, `.geo`, `.94`), and NADCON 5, VERTCON 3 and GEOCON (`.b`, all four kinds of values, either byte order), and geoid heights of NRCan (`.byn`, `.err`, two and four bytes, either byte order) and of the International Service for the Geoid (`.isg`, versions 1.0, 1.01 and 2.0), with georeferencing | [NTv2, by Esri](https://github.com/Esri/ntv2-file-routines), [VDatum](https://vdatum.noaa.gov/docs/gtx_info.html), [NADCON](https://geodesy.noaa.gov/PC_PROD/NADCON/), [`.b`, NGS 63](https://geodesy.noaa.gov/library/pdfs/NOAA_TR_NOS_NGS_0063.pdf), [BYN](https://webapp.csrs-scrs.nrcan-rncan.gc.ca/geod/tools-outils/sample_doc_files/NRCan_Geoid_GridFormat_EN_2023.pdf), [ISG 2.0](https://www.isgeoid.polimi.it/Geoid/ISG_format_v20_20200625.pdf) |
| [Meta Raster Format](https://gdal.org/en/stable/drivers/raster/marfa.html) | tiled rasters of NASA and Esri (`.mrf`): an XML header, an index and tiles packed as PNG, JPEG with a list of its empty pixels, JPEG and PNG side by side, TIFF, LERC 1 and 2, DEFLATE, Zstandard or not at all, and read only QB3; any number of bands and slices, whole numbers of 8 to 64 bits and floating-point, palettes, pixels without data, overviews and georeferencing; also all files in one ustar archive | [MRF user guide](https://github.com/nasa-gibs/mrf/blob/master/doc/MUG.md) |
| [Terrain grids](https://en.wikipedia.org/wiki/Digital_elevation_model) | heights on a regular net: Binary Terrain of the Virtual Terrain Project (`.bt`, versions 1.0 to 1.3, whole numbers of 16 and 32 bits and single precision, with a `.prj` beside it) and Landmark ZMap Plus (`.zmap`, `.dat`, `.zyc`, `.zycor`, text in fixed fields, also without decimal points), nodes without data and georeferencing | [Binary Terrain](http://vterrain.org/Implementation/Formats/BT.html), [ZMap Plus, by David M. Baker](https://lists.osgeo.org/pipermail/gdal-dev/2011-June/029173.html) |
| [Exchange grids](https://en.wikipedia.org/wiki/Grid_(spatial_index)) | measurements on a regular net: Geosoft GXF (`.gxf`, revisions 1 to 3, plain and base-90 numbers, all eight orders of the points, map projection and other objects kept), GRASS ASCII (`.asc`, `.txt`, with null, type, multiplier and edges in degrees) and SIGDEM (`.sigdem`, versions 1 and 2, with EPSG code or a `.prj` beside it) | [GXF 3.0](https://pubs.usgs.gov/of/1999/of99-514/grids/gxf.pdf), [r.in.ascii](https://grass.osgeo.org/grass-stable/manuals/r.in.ascii.html), [GDAL SIGDEM](https://gdal.org/en/stable/drivers/raster/sigdem.html) |
| [Heightfields](https://en.wikipedia.org/wiki/Heightmap) | terrain of landscape programs: Planetside Terragen (`.ter`, with scale, planet radius and curvature), Daylon Leveller (`.ter`, versions 4 to 12, every tag kept, with units and georeferencing) and Bundysoft HF2 (`.hf2`, under gzip `.hfz` and `.hf2.gz`, tiles of differences with a scale of their own, georeferencing and other blocks) | [Terragen](https://docs.planetside.co.uk/wiki/Terragen_.TER_Format), [HF2](http://www.bundysoft.com/docs/doku.php?id=l3dt:formats:specs:hf2), [GDAL Leveller](https://gdal.org/en/stable/drivers/raster/leveller.html) |
| [Golden Software Surfer](https://en.wikipedia.org/wiki/Golden_Software) grids | heights and other measurements on a regular net (`.grd`), told apart by their first bytes: text (`DSAA`), Surfer 6 (`DSBB`, single precision) and Surfer 7 (`DSRB`, double precision in tagged sections, with fault lines), nodes without data and georeferencing | [Surfer 6 text](https://surferhelp.goldensoftware.com/topics/ascii_grid_file_format.htm), [Surfer 6](https://grapherhelp.goldensoftware.com/subsys/surfer_6_grid_file_format.htm), [Surfer 7](https://surferhelp.goldensoftware.com/topics/surfer_7_grid_file_format.htm) |
| [Esri BIL / BIP / BSQ](https://en.wikipedia.org/wiki/Esri_grid) | bare samples (`.bil`, `.bip`, `.bsq`, float grids `.flt`) with a `.hdr` beside them: 1 to 8, 16 and 32 bits, whole or floating-point, any number of bands, with no-data, georeferencing, `.prj`, `.clr`, `.stx` and world files | [Extendable Image Formats for ArcView GIS](http://downloads.esri.com/support/whitepapers/other_/eximgav.pdf), [GDAL EHdr](https://gdal.org/en/stable/drivers/raster/ehdr.html) |
| [NITF](https://en.wikipedia.org/wiki/National_Imagery_Transmission_Format) | images from satellites and aircraft and digital maps (`.ntf`, `.nitf`, `.nsf`): NITF 1.1, 2.0, 2.1 and NSIF 1.0 with any number of images; samples of 1 to 64 bits, whole, floating-point and complex, in blocks and in all four orders of bands; bi-level (C1), ARIDPCM at 0.75 bits (C2), JPEG (C3), vector quantization of CADRG and CIB maps (C4), lossless JPEG (C5) and JPEG 2000 (C8), each also with a mask table; colour tables, georeferencing in degrees, UTM and MGRS and by `BLOCKA`, `GEOLOB` and the tables of maps, extensions kept. Written: everything but NITF 1.1, C2 and C4 | [MIL-STD-2500C](https://everyspec.com/MIL-STD/MIL-STD-2000-2999/MIL-STD-2500C_2997/), [GDAL](https://github.com/OSGeo/gdal/tree/master/frmts/nitf) |
| [ECW](https://en.wikipedia.org/wiki/ECW_(file_format)) | aerial and satellite pictures packed with wavelets (`.ecw`), versions 1, 2 and 3: grey, colours, further bands, opacity, every packing of coefficients, place on the map, and the description and origin of version 3 | [SPEC.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Ecw/SPEC.md), [ecw2tiff](https://github.com/itamarwe/ecw2tiff/blob/main/docs/SPEC.md), [GDAL](https://gdal.org/en/stable/drivers/raster/ecw.html) |
| [DTED](https://en.wikipedia.org/wiki/DTED) | heights in metres over a degree by a degree (`.dt0`, `.dt1`, `.dt2`), with no-data, georeferencing, datums and accuracies | [MIL-PRF-89020B](https://everyspec.com/MIL-PRF/MIL-PRF-080000-99999/MIL-PRF-89020B_25316/) |
| [netCDF classic](https://en.wikipedia.org/wiki/NetCDF) | arrays with names, dimensions and attributes (`.nc`, `.cdf`): CDF-1, CDF-2 and CDF-5 with every type and records; each band of each variable of two or more dimensions is a picture, with no-data, valid range, scale, offset, geotransform and coordinate system by the CF conventions | [NetCDF file format specifications](https://docs.unidata.ucar.edu/netcdf-c/current/file_format_specifications.html), [CF conventions](https://cfconventions.org/) |
| [HDF5](https://en.wikipedia.org/wiki/Hierarchical_Data_Format) | groups and arrays with attributes (`.h5`, `.hdf5`), netCDF-4 (`.nc`) and HDF-EOS5 (`.he5`): every version of the format, every kind of chunk index, Deflate, Shuffle, Fletcher32, Szip, N-Bit, Scale-Offset and LZF; images of the HDF5 Image and Palette Specification with palette, arrangement and origin, and each band of any other dataset of two or more dimensions as a picture, with no-data, geotransform and projection | [HDF5 File Format Specification](https://support.hdfgroup.org/documentation/hdf5/latest/_f_m_t3.html), [HDF5 Image and Palette Specification](https://support.hdfgroup.org/documentation/hdf5/latest/_i_m_g.html) |
| [GRIB](https://en.wikipedia.org/wiki/GRIB) | fields of weather, ocean and climate models and of radars and satellites (`.grib`, `.grb`, `.grib1`, `.grb1`, `.gb`, `.grib2`, `.grb2`, `.gb2`): editions 1 and 2, bulletins, simple, complex, second-order, IEEE, JPEG 2000, PNG, CCSDS, run-length and logarithmic packing, bitmaps, every order of points, reduced and rotated grids, map projections, and the names of parameters | [WMO Manual on Codes, FM 92](https://codes.wmo.int/), [ecCodes](https://confluence.ecmwf.int/display/ECC), [GDAL GRIB](https://gdal.org/en/stable/drivers/raster/grib.html) |
| [MINC](https://en.wikipedia.org/wiki/MINC) | volumes of the head and what was calculated from them (`.mnc`, `.mnc2`, `.mnc.gz`): MINC 1 in classic netCDF and MINC 2 in HDF5, every voxel type, a scale for each slice, any order of dimensions, time, vectors, records, labels, complex numbers and the smaller images for quick looks | [MINC wiki](https://en.wikibooks.org/wiki/MINC), [libminc](https://github.com/BIC-MNI/libminc), [nibabel](https://nipy.org/nibabel/reference/nibabel.minc2.html) |
| [NASA PDS4](https://en.wikipedia.org/wiki/Planetary_Data_System) | products of planetary missions: an XML label (`.xml`, `.lblx`) with its arrays in files beside it, of whole, floating-point and complex numbers of 8 to 64 bits in either byte order, any number of axes, bands and arrays, with scaling, special constants, bit masks, display directions, colour bands and georeferencing; browse products with GIF, JPEG, JPEG 2000, PNG and TIFF pictures | [PDS4 Standards Reference](https://pds.nasa.gov/datastandards/documents/sr/), [GDAL PDS4](https://gdal.org/en/stable/drivers/raster/pds4.html) |
| [USGS ISIS3 cube](https://en.wikipedia.org/wiki/Integrated_Software_for_Imagers_and_Spectrometers) | images and maps of planets and moons (`.cub`, `.lbl` with the samples in a file beside it): bytes, words, 32-bit whole numbers and fractions, in rows or tiles, any number of bands, with base and multiplier, special pixels, label and georeferencing | [ISIS](https://github.com/DOI-USGS/ISIS3), [GDAL ISIS3](https://gdal.org/en/stable/drivers/raster/isis3.html) |
| [SRTM HGT](https://en.wikipedia.org/wiki/Shuttle_Radar_Topography_Mission) | heights in metres over a degree by a degree (`.hgt`), with fractions (`.hgts`), water masks (`.swb`, `.raw.zip`), under gzip and in zip archives, georeferenced by file name | [SRTM topography](https://dds.cr.usgs.gov/srtm/version2_1/Documentation/SRTM_Topo.pdf), [GDAL SRTMHGT](https://gdal.org/en/stable/drivers/raster/srtmhgt.html) |
| ENVI | remote-sensing raster/header format | [ENVI header files](https://www.l3harrisgeospatial.com/docs/enviheaderfiles.html) |
| VICAR | NASA/JPL image format | [VICAR](https://www-mipl.jpl.nasa.gov/external/VICAR_file_fmt.pdf) |
| PDS | NASA Planetary Data System imagery | [PDS](https://pds.nasa.gov/) |
| [MrSID](https://en.wikipedia.org/wiki/MrSID) MG2 / MG3 / MG4 | geospatial wavelet raster: header, metadata records, GeoTIFF keys, WKT and georeferencing are read; single-band and three-band 8-bit MG2 pixels are decoded (MG2 decodes exact except for ±1 at rounding ties on ≤0.0095% of samples, on all 82 files with a published decode), four-band (CMYK) MG2 too, as RGB through `(255 − ink)·(255 − K)/255` (99.989% of samples exact on the one file seen, the rest ±1 at ties), single-band and three-band 8-bit MG3 pixels too (lossless files exactly, lossy ones exactly as the vendor's decoder fills their cut bit-planes), and 8-bit MG4 pixels (lossy ones exactly as the vendor decodes them) in the three band layouts seen (R, G, B, NIR, alpha; colour + alpha; colour, NIR, alpha) as RGBA, 16-bit R, G, B, NIR, alpha files as RGBA64; other band layouts are refused by name, and MG4 LiDAR point clouds are refused | [LoC FDD MrSID MG2](https://www.loc.gov/preservation/digital/formats/fdd/fdd000031.shtml), [LoC FDD MrSID MG3](https://www.loc.gov/preservation/digital/formats/fdd/fdd000184.shtml), [US 5,710,835](https://patents.google.com/patent/US5710835A/en), [US 7,454,084](https://patents.google.com/patent/US7454084B2/en) |

### Professional / authoring

| Family / format | Coverage note | Reference |
| --- | --- | --- |
| Photoshop PSD / PSB | Adobe Photoshop documents; exact writer state is registry-defined | [Adobe PSD/PSB](https://www.adobe.com/devnet-apps/photoshop/fileformatashtml/) |
| Krita KRA | Krita document container/image data | [Krita](https://docs.krita.org/) |
| OpenRaster ORA | layered raster interchange | [OpenRaster](https://www.openraster.org/) |
| GIMP XCF | GIMP native image document | [XCF specification](https://developer.gimp.org/core/standards/xcf/) |
| [GIMP brush pipe](http://fileformats.archiveteam.org/wiki/GIMP_Animated_Brush) | brushes that take turns while painting (`.gih`), also called image hose or animated brush: masks, colours with a mask, masks with a pattern, version 1 and CinePaint's 16-bit masks, each brush an image | [GIH](https://developer.gimp.org/core/standards/gih/), [GBR](https://developer.gimp.org/core/standards/gbr/) |
| [Adobe Photoshop brush](http://fileformats.archiveteam.org/wiki/Photoshop_brush) | sets of brushes (`.abr`), versions 1, 2, 6, 7, 9 and 10: every sampled tip of 1, 8 or 16 bits an image, computed brushes, settings, textures and folders kept | [ag-psd](https://github.com/Agamnentzar/ag-psd/blob/master/src/abr.ts), [abrkit notes](https://github.com/focale-editor/abrkit/blob/main/docs/ABR.md); Adobe has published none |
| [CLIP STUDIO PAINT](https://en.wikipedia.org/wiki/Clip_Studio_Paint) | documents (`.clip`, `.lip`): the picture the application keeps, every layer alone, or all layers with their folders, masks, clipping, 28 blend modes, corrections, gradients, borders and texts laid over each other. Vector lines, 3D, comic frames and animations are not drawn; `UndrawnLayers` names them. Written with one layer | [csp-format](https://github.com/nanikasheila/CLIP_STUDIO_PAINT_Format); its maker has published none |
| [Procreate](https://en.wikipedia.org/wiki/Procreate_(software)) | documents of the iPad app (`.procreate`): the picture Procreate flattened itself, every layer alone, or all layers with their groups, masks, clipping and 26 blend modes laid over each other; LZO and LZ4 tiles, turned and mirrored canvases, colour profile, name and author. Written with one layer | [Silicate](https://github.com/Avarel/silicate); its maker has published none |
| [PaintTool SAI](https://en.wikipedia.org/wiki/Paint_Tool_SAI) | documents of version 1 (`.sai`): enciphered file system, layers and sets with clipping and the blend modes Normal, Multiply, Screen, Overlay, Luminosity, Shade and Lumi & Shade laid over each other, every layer alone, small picture; of version 2 (`.sai2`): the finished picture the application saved, every raster layer alone, the tree of layers, small picture. Both written with one layer | [libsai](https://github.com/lemonator32/libsai), [Wunkolo's libsai](https://github.com/Wunkolo/libsai), [sai2-parser](https://github.com/mishiki/sai2-parser), [SAI2 specification of Photopea](https://github.com/photopea/SAI2-specification); its maker has published none |
| [Comic book archives](https://en.wikipedia.org/wiki/Comic_book_archive) | archives of pictures (`.cbz`, `.cbr`, `.cb7`, `.cbt`, `.cba`) in ZIP, RAR 1.5 to 5, 7z, TAR and ACE, solid ones too, each page an image in the natural order of the names, with the fields of `ComicInfo.xml`. Refused by name: encryption, volumes, PPMd in ZIP, program filters and Deflate64 in 7z, the dictionary sizes only RAR 7 knows. Written as `.cbz` and `.cbt` | [ComicInfo](https://github.com/anansi-project/comicinfo), [ZIP](https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT), [RAR 5](https://www.rarlab.com/technote.htm), [7z](https://github.com/ip7z/7zip/blob/main/DOC/7zFormat.txt) |
| [Classic Mac OS resources](http://fileformats.archiveteam.org/wiki/Macintosh_resource_file) | resource forks (`.rsrc`), bare or in AppleSingle, AppleDouble or MacBinary: icons (`ICON`, `ICN#`, `icl4`, `icl8`, `ics#`, `ics4`, `ics8`, `icm#`, `icm4`, `icm8`, `SICN`, `cicn`, `icns`), cursors (`CURS`, `crsr`), patterns (`PAT `, `PAT#`, `ppat`, `ppt#`) and `PICT`s made of rasters, each an image with its number, name and hotspot; every other resource is kept | [Inside Macintosh: More Macintosh Toolbox](https://developer.apple.com/library/archive/documentation/mac/pdf/MoreMacintoshToolbox.pdf), [deark](https://github.com/jsummers/deark), [resource_dasm](https://github.com/fuzziqersoftware/resource_dasm) |
| [Yanagisawa PIC](http://fileformats.archiveteam.org/wiki/PIC_(Yanagisawa)) | pictures of Japanese home computers (`.pic`): X68000, PC-88VA with its paired pixels, FM Towns, Macintosh, MSX and generic ones; 4, 8, 12, 15, 16 and 24 bits, comment and position kept | [The author's description of 1993](https://mooncore.eu/bunny/txt/picfmt_e.txt) (translated) |
| MagicaVoxel VOX | voxel scene/image data | [VOX format](https://github.com/ephtracy/voxel-model/blob/master/MagicaVoxel-file-format-vox.txt) |
| [WMF](https://en.wikipedia.org/wiki/Windows_Metafile) | the raster inside a placeable or plain metafile (`.wmf`) | [MS-WMF](https://learn.microsoft.com/openspecs/windows_protocols/ms-wmf/) |
| [EMF and EMF+](https://en.wikipedia.org/wiki/Windows_Metafile) | enhanced metafiles (`.emf`), played at the size they state: shapes, paths, text, pictures, gradients, hatches, clip areas and raster operations of the plain records; EMF+ alone or beside them, with its objects, brushes, pens, regions, containers, embedded pictures and metafiles. Written as one picture, transparent ones by EMF+ with a flat copy beside it | [MS-EMF](https://learn.microsoft.com/openspecs/windows_protocols/ms-emf/), [MS-EMFPLUS](https://learn.microsoft.com/openspecs/windows_protocols/ms-emfplus/) |
| [OpenDocument Drawing](https://en.wikipedia.org/wiki/OpenDocument) and StarOffice Draw | drawings (`.odg`, `.otg`, `.fodg`, `.sxd`, `.std`), a frame for every page: shapes, custom shapes with their formulas, paths, connectors, dimension lines, captions, tables, text with lists and columns, pictures; gradients, hatches, picture tiles, dashes, arrowheads, shadows, glow and opacity; styles, master pages and layers. Written with a page for every picture | [OpenDocument 1.3](https://docs.oasis-open.org/office/OpenDocument/v1.3/OpenDocument-v1.3-part3-schema.html) |
| [Lottie](https://en.wikipedia.org/wiki/Lottie_(file_format)) | vector animations as Bodymovin exports them from After Effects (`.json`) and dotLottie packages (`.lottie`), every frame of every animation an image: shapes with their modifiers and repeaters, gradients, dashes, texts, pictures, compositions, masks, mattes, 17 blend modes and seven effects. Written with one picture for a frame | [Lottie specification](https://lottie.github.io/lottie-spec/), [dotLottie 2.0](https://dotlottie.io/spec/2.0/) |
| [X-Face](https://en.wikipedia.org/wiki/X-Face) | `.xface` files with the black and white portraits of 48x48 pixels from the header of a mail: the digits alone or behind `X-Face:`, folded or not, a frame for every field. Written in the lines of `compface` | [compface](http://kinzler.com/ftp/faces/index.html) |
| [Microsoft Visio](https://en.wikipedia.org/wiki/Microsoft_Visio) | drawings, stencils and templates: packages (`.vsdx`, `.vsdm`, `.vssx`, `.vssm`, `.vstx`, `.vstm`), XML files (`.vdx`, `.vsx`, `.vtx`) and the binary files of Visio 5 to 2010 (`.vsd`, `.vss`, `.vst`), a frame for every page: shapes with what they inherit from masters, style sheets and themes, arcs, splines, groups, backgrounds, layers, line ends, dashes, patterns, gradients, shadows, pictures, text with its fields. Written as `.vsdx` or `.vdx` with a page for every picture | [MS-VSDX](https://learn.microsoft.com/en-us/openspecs/sharepoint_protocols/ms-vsdx/) |
| [ANSI art](https://en.wikipedia.org/wiki/ANSI_art) screens: ANSI, NFO, Artworx, iCE Draw, Binary Text, PCBoard, TUNDRA Draw | the memory of a VGA text screen, drawn as the card showed it: Artworx (`.adf`) and iCE Draw (`.idf`) with the font and colours they bring, Binary Text (`.bin`) with those of the VGA, the width, font, cells of 8 or 9 dots and bright grounds its SAUCE record states. ANSI (`.ans`) is text with escape codes for 16 colours or 24 bits and the cursor; what moves is drawn as it ends. NFO (`.nfo`, `.diz`) is lines of text, or the same codes; pictures are written as text in one colour. PCBoard (`.pcb`) is text with @-codes for colours and the cursor; codes for the name of the caller and the like are drawn as they stand. TUNDRA Draw (`.tnd`) has two colours of 24 bits a cell. Title, author, group, date and comments of SAUCE are read and written. Written `.adf` and `.idf` files get a font and 16 colours made for the picture | [SAUCE](https://www.acid.org/info/sauce/sauce.htm) |
| [TheDraw](https://en.wikipedia.org/wiki/TheDraw) fonts | `.tdf` files with up to 34 fonts, a frame for every font: a sheet of its letters, 16 to a row from `!` on, made of characters of the VGA. Outline, block and colour fonts are read, rows below the base line included. A picture of such a sheet is written as a block or colour font | [Roy/SAC](http://www.roysac.com/blog/2014/04/thedraw-fonts-file-tdf-specifications/) |
| [FIGlet](https://en.wikipedia.org/wiki/FIGlet) and TOIlet fonts | `.flf` and `.tlf` files, also packed: a sheet of the letters for ASCII and German, 16 to a row, and further frames of up to 256 of the others, in the characters of [unscii-16](http://viznut.fi/unscii/) and the 16 colours TOIlet knows. A picture of such a sheet is written as a font | [FIGfont 2 standard](http://www.jave.de/figlet/figfont.html) |
| [ImageMagick](https://en.wikipedia.org/wiki/ImageMagick) pixel enumeration | `.txt` files with a line for every pixel, found by their first line; any other text is left alone. Several pictures, missing pixels and pixels in any order, samples up to 32 bits, alpha, meta channels, and all colour spaces of ImageMagick, drawn in sRGB. Pictures are written as grey or sRGB with 8 or 16 bits | [coders/txt.c](https://github.com/ImageMagick/ImageMagick/blob/main/coders/txt.c) |
| [TeX](https://en.wikipedia.org/wiki/TeX) bitmap fonts: [PK](http://fileformats.archiveteam.org/wiki/PK_font) and [GF](https://en.wikipedia.org/wiki/METAFONT) | `.pk` and `.gf` files, also named after their resolution (`.600pk`): a sheet of the glyphs, 16 to a row in stored order, white on black. Every packing, form of the fields and command; texts for other programs and all measures are kept. A picture of a sheet is written as a font | [pktype](https://ctan.org/tex-archive/systems/knuth/dist/mfware), [gftype](https://ctan.org/tex-archive/systems/knuth/dist/mfware) |
| [GNU Unifont](https://en.wikipedia.org/wiki/GNU_Unifont) HEX | `.hex` files, a line of text for each glyph: 8, 16, 24 or 32 pixels wide and 16 high, also the extended form with 8 to 31 rows. A sheet of the glyphs in the order of the file, 16 to a row, white on black. A picture of a sheet is written as a font | [Unifont](https://unifoundry.com/unifont/) |
| [GRUB 2](https://en.wikipedia.org/wiki/GNU_GRUB) fonts, [PFF2](http://fileformats.archiveteam.org/wiki/PFF2) | `.pf2` files of `grub-mkfont`: a sheet of the glyphs in the order of their characters, 16 to a row, white on black. Names, measures, joined forms of letters and unknown sections are kept. A picture of a sheet is written as a font | [GRUB developer manual](https://www.gnu.org/software/grub/manual/grub-dev/html_node/PFF2-Font-File-Format.html) |
| DOS [code page](https://en.wikipedia.org/wiki/Code_page) fonts, [CPI](http://fileformats.archiveteam.org/wiki/CPI) | `.cpi` files of MS-DOS, PC DOS, Windows NT and DR DOS, `.cpx` files of FreeDOS, `.cp` files of the Linux console, also with gzip: each font of each code page is a picture of its 256 characters, 16 to a row, white on black. Entries for printers and copyright texts are kept. A picture of a sheet is written as a font | [CPI file format](https://www.seasip.info/DOS/CPI/cpi.html) |
| [Amiga bitmap font](http://fileformats.archiveteam.org/wiki/Amiga_bitmap_font) | `.font` files with a folder of size files, or a size file alone: each size is a picture of its characters, 16 to a row, white on black; colour fonts of up to 256 colours have their own. Spacing, kerning, styles and tags are kept. A picture of a sheet is written as a font with its folder | [AmigaOS: Graphics Library and Text](https://wiki.amigaos.net/wiki/Graphics_Library_and_Text) |
| EPS / PostScript | raster-preview/extraction paths | [PostScript reference](https://www.adobe.com/jp/print/postscript/pdfs/PLRM.pdf) |
| PDF | page renderer (content streams, fonts, shadings, transparency) plus embedded-image extraction; not an editor | [ISO 32000 background](https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/) |
| PE EXE/DLL | image/resource extraction, not executable editing | [PE/COFF](https://learn.microsoft.com/windows/win32/debug/pe-format) |
| VIPS | libvips native image format | [libvips](https://www.libvips.org/) |
| SoftImage / Maya IFF | authoring/renderer image outputs | [IFF](https://en.wikipedia.org/wiki/Interchange_File_Format) |

### GPU textures / 3D

| Format | Coverage note | Reference |
| --- | --- | --- |
| DDS | DirectDraw/DirectX textures | [DDS](https://learn.microsoft.com/windows/win32/direct3ddds/dx-graphics-dds) |
| KTX / KTX2 | Khronos texture containers | [KTX](https://registry.khronos.org/KTX/specs/) |
| PVR | PowerVR texture container | [PVR format](https://docs.imgtec.com/PVR-File-Format-Specification/) |
| ASTC | Adaptive Scalable Texture Compression | [ASTC encoder/spec resources](https://github.com/ARM-software/astc-encoder) |
| PKM / ETC1 / ETC2 | Ericsson texture compression container/data | [Khronos ETC](https://registry.khronos.org/OpenGL/extensions/OES/OES_compressed_ETC1_RGB8_texture.txt) |
| VTF | Valve Texture Format | [Valve VTF](https://developer.valvesoftware.com/wiki/Valve_Texture_Format) |
| BLP | Blizzard texture family | [BLP](https://wowdev.wiki/BLP) |
| FSH | EA Sports texture container | [FSH](https://wiki.simtropolis.com/wiki/FSH) |
| WAD/WAD2/WAD3, MipTex | Quake/Half-Life texture archives and embedded texture data | [Quake file formats](https://quakewiki.org/wiki/Quake_file_formats) |
| Block codecs | BC1–BC7, ETC1/ETC2, ASTC LDR, PVRTC helpers used by texture formats | [DirectX BC formats](https://learn.microsoft.com/windows/win32/direct3d11/texture-block-compression-in-direct3d-11) |

### Animation / multi-image

| Format | Coverage note | Reference |
| --- | --- | --- |
| GIF | animated frame/page access through the multi-image contract | [GIF89a](https://www.w3.org/Graphics/GIF/spec-gif89a.txt) |
| APNG | animated PNG | [APNG spec](https://wiki.mozilla.org/APNG_Specification) |
| MNG | Multiple-image Network Graphics; writer is a documented subset | [MNG](http://www.libpng.org/pub/mng/spec/) |
| FLI/FLC | Autodesk Animator family | [FLIC](https://www.compuphase.com/flic.htm) |
| TIFF / BigTIFF | multi-page image families | [TIFF](https://www.adobe.io/open/standards/TIFF.html), [BigTIFF](https://www.awaresystems.be/imaging/tiff/bigtiff.html) |
| DCX | multi-page PCX/WinFax family | [DCX](https://fileformats.archiveteam.org/wiki/DCX) |
| MPO | multi-picture JPEG | [CIPA DC-007](https://www.cipa.jp/std/documents/e/DC-007_E.pdf) |
| ICNS | Apple icon resources with multiple representations | [ICNS](https://en.wikipedia.org/wiki/Apple_Icon_Image_format) |

### Icons / cursors / fonts

| Format | Coverage note | Reference |
| --- | --- | --- |
| ICO / CUR | Windows icons/cursors | [ICO/CUR](https://en.wikipedia.org/wiki/ICO_(file_format)) |
| ANI | animated Windows cursors | [ANI](https://en.wikipedia.org/wiki/ANI_(file_format)) |
| ICNS | Apple icon images | [ICNS](https://en.wikipedia.org/wiki/Apple_Icon_Image_format) |
| Xcursor | X11 cursor images | [Xcursor](https://www.x.org/releases/X11R7.7/doc/man/man3/Xcursor.3.xhtml) |
| SunIcon | Sun/X bitmap-family icon data | [XBM background](https://en.wikipedia.org/wiki/X_BitMap) |
| BDF font | X11 and other bitmap fonts in Adobe's Glyph Bitmap Distribution Format 2.1 and 2.2, grey glyphs included | [BDF specification 2.2](https://adobe-type-tools.github.io/font-tech-notes/pdfs/5005.BDF_Spec.pdf) |
| PCF font | X11 bitmap fonts as `bdftopcf` compiles them, in every byte and bit order and row alignment, and under gzip | [The X11 PCF bitmap font file format](https://fontforge.org/docs/techref/pcf-format.html) |
| PC Screen Font | Linux console fonts, PSF1 and PSF2, with Unicode tables and under gzip | [The PSF font file formats](https://www.win.tue.nl/~aeb/linux/kbd/font-formats-1.html) |
| Windows font | Windows bitmap and stroke fonts, FNT versions 1, 2 and 3, alone (`.fnt`) or in 16-bit and 32-bit libraries (`.fon`) | [Font-file format, Q65123](https://techshelps.github.io/MSDN/KB/Source/win16sdk/q65123.htm), [Windows 3.1 DDK](https://fragglet.github.io/dos-help-files/ddag31qh.hlp/Font_File_Format.html) |
| OpenType/CFF | `OTTO` fonts with CFF (name-keyed and CID-keyed) or CFF2 outlines, drawn as the TrueType glyph sheet; written as unhinted CFF | [OpenType CFF](https://learn.microsoft.com/typography/opentype/spec/cff), [CFF2](https://learn.microsoft.com/typography/opentype/spec/cff2), [Adobe TN #5176](https://adobe-type-tools.github.io/font-tech-notes/pdfs/5176.CFF.pdf) |
| [TrueType / OpenType Collection](https://en.wikipedia.org/wiki/TrueType#TrueType_Collection) | several fonts that share tables (`.ttc`, `.otc`), headers of version 1 and 2, `glyf`, CFF and CFF2 outlines side by side; one glyph sheet for each font | [Font Collections](https://learn.microsoft.com/typography/opentype/spec/otff#font-collections) |
| [WOFF](https://en.wikipedia.org/wiki/Web_Open_Font_Format) | web fonts (`.woff`) with zlib-compressed or stored tables, metadata and private data; drawn as the glyph sheet of the font inside | [WOFF 1.0](https://www.w3.org/TR/WOFF/) |
| [WOFF2](https://en.wikipedia.org/wiki/Web_Open_Font_Format) | web fonts and collections of them (`.woff2`): one Brotli stream, transformed `glyf`, `loca` and `hmtx`, metadata and private data; one glyph sheet for each font | [WOFF 2.0](https://www.w3.org/TR/WOFF2/), [google/woff2](https://github.com/google/woff2) |
| [Adobe Type 1](https://en.wikipedia.org/wiki/PostScript_fonts#Type_1) | PostScript outline fonts in segments (`.pfb`), in hexadecimal digits (`.pfa`) and bare (`.t1`), multiple master fonts included; drawn as the TrueType glyph sheet | [Adobe Type 1 Font Format](https://adobe-type-tools.github.io/font-tech-notes/pdfs/T1_SPEC.pdf), [Technical Note #5015](https://adobe-type-tools.github.io/font-tech-notes/pdfs/5015.Type1_Supp.pdf) |

### Document / fax

The package includes CCITT Group 3/4 primitives plus numerous fax-container variants including AccessFax, AdTechFax, BfxBitware, BrotherFax, CanonNavFax, EverexFax, FaxMan, FremontFax, GammaFax, HayesJtfax, ImagingFax, KofaxKfx, MobileFax, OazFax, OlicomFax, RicohFax, SciFax, SmartFax, TeliFax, Tg4, VentaFax, WinFax, WorldportFax, BrooktroutFax, EdmicsC4 and AttGroup4. Exact writer state is per registry entry.

| Format/family | Reference |
| --- | --- |
| CCITT Fax Group 3 / Group 4 | [ITU-T T.4](https://www.itu.int/rec/T-REC-T.4) / [T.6](https://www.itu.int/rec/T-REC-T.6) |
| WSQ fingerprint imagery | [FBI WSQ specification](https://www.fbibiospecs.cjis.gov/Document/Get?fileName=WSQ_Gray-scale_Specification_Version_3_1_Final.pdf) |
| Symbian MBM | [Symbian bitmap background](https://en.wikipedia.org/wiki/Symbian) |
| [CUPS raster](https://en.wikipedia.org/wiki/CUPS) | the pages CUPS hands to a printer driver (`.ras`, `.cups`): versions 1 to 3 in either byte order, every colour space of 1 to 16 bits, chunked, banded and planar, each page an image | [CUPS Raster Format](https://openprinting.github.io/cups/doc/spec-raster.html), [libcups](https://github.com/OpenPrinting/libcups) |
| [PWG raster](https://www.pwg.org/ipp/everywhere.html) | the pages IPP Everywhere sends to a printer (`.pwg`), also under gzip, each page an image | [PWG 5102.4](https://ftp.pwg.org/pub/pwg/candidates/cs-ippraster10-20120420-5102.4.pdf) |

### RAW camera

| Format | Coverage note | Reference |
| --- | --- | --- |
| Adobe DNG | strips/tiles, uncompressed, lossless and lossy JPEG, Deflate (integer and float predictors), JPEG XL; CFA and LinearRaw; OpcodeList1-3; raw writer | [DNG specification](https://helpx.adobe.com/camera-raw/digital-negative.html) |
| [ARRIRAW](https://www.arri.com/en/learn/camera-systems/pre-postproduction/file-formats-data-handling/arriraw) | legacy version-3 `.ari`, exact 12-bit GRBG CFA codes; header, white balance, EI, matrix and optional LUT preserved on file-model copies; writer accepts native CFA or creates a lossy synthetic mosaic from RGB. Viewer uses neutral CFA development; not calibrated ARRI rendering. HDE/ARX and MXF remain in the video package. Non-word-aligned rasters and other legacy data spaces/versions are refused. No independent writer oracle has yet been run. | [SMPTE RDD 30:2014](https://pub.smpte.org/pub/rdd30/rdd30-2014.pdf), [specification and tests](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Arriraw/SPEC.md) |
| Casio BAY | 21 LibRaw headerless size-table layouts; byte, packed 10/12-bit and shifted 16-bit words; full mosaic and active RGB development; no writer; synthetic vectors, real captures unverified | [Casio raw format notes](https://www.inweb.ch/foto/rawformat.html) / [LibRaw size table](https://github.com/LibRaw/LibRaw/blob/master/src/metadata/identify.cpp) / [layout specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/CasioBay/SPEC.md) |
| Canon CR2 | lossless-JPEG/slice-oriented paths | [CR2 background](https://en.wikipedia.org/wiki/Raw_image_format#Canon) |
| Canon CR3 | HEIF/ISOBMFF-derived subset | [CR3 background](https://en.wikipedia.org/wiki/Raw_image_format#Canon) |
| Nikon NEF | manufacturer RAW paths including compressed variants | [NEF background](https://en.wikipedia.org/wiki/Raw_image_format#Nikon) |
| Sony ARW2 | Sony RAW path including delta coding | [ARW background](https://en.wikipedia.org/wiki/Raw_image_format#Sony) |
| Fujifilm RAF | compressed lossless/lossy X-Trans and Bayer, packed, unpacked, SuperCCD | [RAF background](https://en.wikipedia.org/wiki/Raw_image_format#Fujifilm) |
| Olympus ORF/ORI | compressed 12/14-bit, packed and unpacked sensor data | [ORF background](https://en.wikipedia.org/wiki/Raw_image_format#Olympus) |
| Panasonic RW2 / Leica RWL | RawFormat 1-8 and older packed/unpacked .RAW | [RW2 background](https://en.wikipedia.org/wiki/Raw_image_format#Panasonic) |
| Pentax PEF / PTX | compression 65535, legacy and MakerNote Huffman tables, 12/14-bit CFA, four pixel-shift exposures; sensor read only | [RawSpeed PEF decoder](https://github.com/darktable-org/rawspeed/blob/develop/src/librawspeed/decoders/PefDecoder.cpp) |

### Other notable formats

The long tail also includes TGA/Targa, PCX, SGI/Iris, Sun Raster, X PixMap (XPM), X BitMap (XBM), Wireless Bitmap (WBMP), AAI/DuneHD, HRZ slow-scan TV, CMU bitmap, GEM/GTM, PageMaker-related formats, Macromedia FreeHand, Pixar PXR, GD2/libgd, MIFF/ImageMagick, JNG, VIFF/Khoros, RLA/RPF/Wavefront, ART/PFS and AliasPix. `FormatRegistry.AllFormats` is the definitive individual list.

## 🧪 Detection, registration, and verification notes

- Registry generation is compile-time and typed; adding a format that implements the static contracts extends the generated enum/registration without runtime reflection.
- Custom signature matchers may return `true`, `false`, or `null` when a header is insufficient; fixed magic signatures run through the generated priority table.
- A format's MIME aliases are explicit metadata, not guesses derived from extensions.
- Some entries cannot be told apart by content and open by extension only: PGMYUV is a binary PGM whose height is one and a half times the picture's, so Netpbm owns every `P5` header and a `.pgmyuv` file is read as PGMYUV by its name. MPC keeps its pixels in a `.cache` companion next to the `.mpc` header, so a header read from a span alone is refused. CgBI is the opposite case: it is detected by content (the `CgBI` chunk at offset 12) whatever the file is called, and `.png` stays PNG's.
- A registered reader is not evidence for a writer; `SupportsWrite` is derived from the actual conversion delegate.
- Writers should be validated against a specification, external implementation, or other independent evidence. Two project methods agreeing only with each other is not treated as sufficient conformance evidence.
- Exact fast-moving counts belong to the generated registry/build rather than repeated prose.

## 📚 API reference

<!-- API:BEGIN generated by Hawkynt/RepositoryTemplate/package-readme — edit the XML docs in source, not here -->

Every public and protected member of all 4432 types, generated from the built assembly and its XML documentation, is in [REFERENCE.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/REFERENCE.md).

<!-- API:END -->

## 🔌 Dependencies

| Dependency | Role |
| --- | --- |
| `FileFormat.Core` | `RawImage`, pixel formats, metadata and format contracts; bundled from this repository. |
| `Compression.Core` | Shared compression primitives used by several formats; bundled. |
| `FileFormat.TextMode` | Text-mode image infrastructure; bundled. |
| `FrameworkExtensions.Backports` | Backported framework primitives. |
| `System.IO.Hashing` | Managed hashing primitives. |

## ⚠️ Limitations

- **OpenType/CFF** — `OTTO` fonts are read from their `CFF ` table (name-keyed or CID-keyed, FDSelect formats 0 and 3, local and global subroutines, Type 2 and Type 1 charstrings, hint and counter masks, all four flex operators, `seac`-style accented glyphs) or their `CFF2` table (FDSelect format 4, the item variation store, `vsindex` and `blend` in charstrings and Private DICTs), and drawn as the sheet the TrueType reader draws: the first 256 glyphs sixteen to a row in glyph order. Every glyph matches fontTools point for point on the fixtures and on the four sembiance samples fontTools can read; the fifth, whose `hhea` declares no horizontal metrics, is refused, as fontTools refuses it. Refused by name rather than half-drawn: an INDEX cut off or running backwards, a Private DICT, FDSelect or variation store outside the table, a call to a subroutine that is not there, and a `maxp` glyph count the CharStrings INDEX does not hold. A CFF2 font is drawn at its default instance; other instances are not drawn, because the sheet is one picture of the font as it is stored. Colour tables (`COLR`/`CPAL`, `CBDT`/`CBLC`, `sbix`, `SVG `) are not drawn: they are layers a text renderer puts over or in place of a glyph for a chosen palette and size, and every colour font also carries the outlines the sheet shows. Writing produces a name-keyed CFF font without hints or subroutines; a CID-keyed or CFF2 font read in is written name-keyed at the instance it was read at, the variations not being kept.
- **Font collections, WOFF and WOFF2** — a font is taken out of its container table by table and drawn as the sheet a `.ttf` or `.otf` file of it is; the fonts of a collection are an image each. Every table of the files of the sembiance and fontTools samples, of 63 fonts packed by fontTools and of a Noto CJK collection of 18 MB is the one fontTools 4.69.1 reads, and of 89 WOFF2 files, 23 of them the fonts Blender comes with, the one Google's `woff2` unpacks; that tool also unpacks what is written here to the same font as its own files. All tables survive reading and writing, those about names, characters, hints and layout included, and so do WOFF metadata and private data. WOFF2 stores outlines without the bytes that can be worked out again, so a font that has been through it draws the same and is not the same file; outlines that break the rules are stored as they are. Not written: the signature of a collection, and `DSIG` in WOFF2, because neither would be valid any longer. A wrong checksum in a WOFF file is let through, and damaged metadata is taken for none. A variable font is drawn at its default instance. Refused by name: fonts without outlines, such as those of bitmaps alone. A picture becomes a font whose one glyph is the picture in black and white, as the TrueType writer traces it.
- **Adobe Type 1** — a font is taken apart into its clear text, its encrypted part and what follows, and drawn as the sheet the TrueType reader draws: the first 256 glyphs, sixteen to a row, `.notdef` first and then in stored order. Flex is drawn as its two curves, hint replacement and hints do nothing to the outline, accented characters (`seac`) are put together, unencrypted charstrings (`lenIV` -1) are read, and a multiple master font is drawn as the instance its `WeightVector` states. The outlines of 27 fonts from sembiance, 35 of URW, four of fontTools and one of groff are the ones FreeType 2.13.2 reads. All parts are kept, so a font that is written again still has its hints, subroutines, comments and private entries, and a `.pfb` or `.t1` file comes back byte for byte; `ToBytes` writes any of the three forms, whichever `Container` says. A picture is traced into the one glyph of a new font, black and white and without hints. Refused by name: a file cut off or without an encrypted part, a charstring that cannot be run, an accented character whose parts are missing. Not read: Macintosh `LWFN` files, which keep the font in resources, and the metrics files `.afm` and `.pfm`, which hold no glyphs. `PaintType` and `StrokeWidth` are kept and not drawn; every outline is filled. A `.t1` file is known by its content, since GE Genesis scans use the same extension.
- **BDF font** — Bitmap fonts in Adobe's Glyph Bitmap Distribution Format, versions 2.1 and 2.2, are drawn as the sheet the TrueType reader draws: sixteen glyphs to a row in stored order, white on black. A cell is the font's bounding box, enlarged where a glyph reaches out of it, and every glyph lies where its offsets put it. Comments, properties, encodings and the measures for horizontal and vertical text are read and written back but do not change the sheet; comments are gathered at the start of the file. Grey glyphs of 2, 4 or 8 bits, an extension of FreeType and xmbdfed, are drawn in grey. A font whose number of glyphs or rows is not the stated one is refused, as the X server does. A picture is written as a 2.1 font with numbered glyphs in a font-specific encoding, black and white only, which draws the same sheet; a picture whose width does not divide by sixteen becomes a single glyph, and readers limit how large one may be (FreeType to 64 KiB of bitmap).
- **PCF font** — X11's compiled bitmap fonts, plain or under gzip, are drawn as the sheet the BDF reader draws: sixteen glyphs to a row in stored order, white on black, each where its measures put it. The format does not keep the font box of a BDF font, so a cell is the smallest box all glyphs fit in. Properties, characters, names, widths, attributes and the byte layout are read and written back; the bounds and flags kept for the X server are worked out anew, and tables of unknown types are dropped. A picture is written as `bdftopcf` compiles the BDF font of the same picture: numbered glyphs in a font-specific encoding, most significant byte and bit first, rows filled up to four bytes. A glyph is at most 32767 pixels wide or high, so a larger picture whose width does not divide by sixteen is refused; glyphs past the 65535th stand for no character. Fonts under Unix `compress` (`.pcf.Z`) are not read.
- **Windows font** — FNT versions 1, 2 and 3, raster and vector, alone or as resources of a 16-bit (NE) or 32/64-bit (PE) library, are drawn as the sheet the other bitmap fonts draw: sixteen characters to a row in stored order, white on black. Every font of a `.fon` file is an image of its own. A cell is as wide as the widest character, and narrower ones stand at its left. Vector fonts are drawn one pixel wide on the grid they were digitized on, with the cells enlarged where strokes reach out of a character. The header, the names and the widths are read and written back. A picture is written as a version 2 `.fnt` of at most 256 numbered characters, or as version 3 where version 2 cannot reach the glyphs; a picture whose width does not divide by sixteen becomes a single character. A file read from a library is written as a 16-bit library of its fonts only. Refused by name: glyphs with spacing of their own or with colours, which Windows never supported; fonts whose glyphs are at an address in memory; and vector fonts on grids above 128, whose offsets Microsoft's documents describe in two ways.
- **PC Screen Font** — PSF1 and PSF2 console fonts, plain or under gzip, are drawn as the sheet the TrueType reader draws: sixteen glyphs to a row in stored order, white on black. Unicode tables are read, checked and written back but do not change the sheet. A picture is written as PSF2 without a Unicode table: a sixteenth of its width makes the cell, or the whole picture is one glyph where the width does not divide by sixteen. The headerless `.08`/`.14`/`.16` fonts and `.cp` files kept beside them are not PSF and are refused.
- **MrSID** — the container is read for MG2, MG3 and MG4 rasters: size, bands, sample depth, wavelet levels, the metadata database and the georeferencing. Pixels are decoded for 8-bit MG2 and MG3 files of one or three bands and for 8-bit MG4 files in the three band layouts seen, and for 16-bit MG4 files in the layout without colour transform. The codestream has never been published, and Extensis' Decode SDK, the only decoder, licenses its use only for building products that view MrSID files through it, so it can serve neither as a source nor as an oracle. The MG3 coding was recovered from 24 lossless files against the rasters they were encoded from, and every one of them decodes to its source exactly; lossy MG3 files decode as the vendor's decoder decodes them: a coefficient whose lowest p bit-planes were cut gets (2^p − 1)/2 added to its kept magnitude, rounded down at even and up at odd positions of the block's raster order. That rule was recovered from North Carolina's 1995–2009 orthophoto COGs, which GDAL made from their MG3 tiles: re-encoded with the COGs' own JPEG tables, the decodes of three tiles reproduce all 193,069,056 quantised coefficients of the 491 JPEG tiles compared, where the midpoint fill used before matched 92–96% of them. It also gives GDAL's 2005–2007 checksum of `mercator_new.sid` (26456) and its statistics, full size and overview, to the last digit. Three-band files interleave the bands block by block and add a reversible colour transform on the wavelet coefficients: the integer lifting factorisation of LizardTech's patent US 7,454,084 applied to the YIQ matrix, with its factors in 14-bit fixed point. It reproduces every kept bit of a three-band CT ECO orthophoto tile whose source is exact; no lossless three-band file was available, and the rounding at exact ties is not settled by the data. MG4 uses the same codestream: a five-band CT ECO tile (R, G, B, near infrared, alpha, no colour transform) matches its source in every kept bit, and LizardTech's four-band UAE samples (colour transform, alpha) decode with that transform to within rms 1.0–1.1 levels of their source at 10:1, rms 0.02–0.07 at the 1/8 scale. Indiana's 2021-and-later orthophoto tiles have five bands, the colour transform on R, G, B, then near infrared and alpha, and match the uncompressed GeoTIFFs published beside them in every kept bit of all 13,687 coded blocks of two tiles (2021 and 2026): the colour transform recovered on MG3 holds for MG4 unchanged. GDAL's statistics of one tile's 79×79 overview, made with the vendor's SDK, are reproduced to the last digit, but those levels are lossless. New Jersey's 16-bit orthophoto tiles (2015 and 2020) use the same five-band layout on the unshifted 16-bit samples and match the 16-bit GeoTIFFs published beside them in every kept bit; they decode to RGBA64. Every MG4 file available is lossy and decodes with the same rule, and for MG4 it is confirmed too: the City of Brampton's ArcGIS image server renders its orthophoto mosaics straight from `.sid` tiles that it also hands out, and two of its lossy four-band MG4 tiles (colour transform and alpha, about 27:1) and one MG3 tile decode to exactly the server's renderings, all 75,135,060 samples of each, where the midpoint fill matches 44–46% of them. All three layouts decode to RGBA; a `RawImage` has no place for the near-infrared band, which is dropped, as the other multi-band readers here keep only the visible bands. MG2 coding is recovered too, against GDAL's test statistics, which it reproduces exactly, GDAL's old checksum of the `mercator.sid` overview, which it matches, and the PNGs discmaster publishes beside each file, decoded with the vendor's tool: MG2 decodes exact except for ±1 at rounding ties on ≤0.0095% of samples (82 files). The SDK's synthesis taps turned out to be the 9/7 taps rounded to seven significant digits and held as float32: against exact taps its output carries a bias that depends on the parity of row and column, these taps remove it, and every file loses between 3% and 67% of its mismatches (627,771 → 402,476 over all 82). Every differing sample that remains lies near a rounding tie, where the SDK's floating-point evaluation, which is not known, rounds the other way; this decoder computes in double precision, and over 3,600 float32, x87, FMA, directed-rounding and convolution orders tried against the PNGs and GDAL's old checksum of `mercator.sid` (54132; this decoder 54174) none is it. Grey, YIQ colour and four-band CMYK MG2 are decoded. In the one CMYK file seen, bands 0–2 hold the YIQ transform of `255 − (ink + K)/2` per colour and band 3 holds the least of the three inks; together they give back K and the inks, which are converted to RGB as `(255 − ink)·(255 − K)/255`, the conversion ImageMagick applied to make that file's published decode. It matches that decode on 99.989% of samples, the rest ±1 at rounding ties. [`Formats/MrSid/SPEC.md`](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/MrSid/SPEC.md) records the container and both codings, how they were verified and what is still open.
- **Lossy advanced features** — VP8 lossy is keyframe-only; multi-pass rate control and token-partition threading are not implemented yet. Alpha IS preserved (the encoder writes an ALPH chunk on RGBA input; uncompressed method 0 — VP8L-encoded alpha is a future optimization).
- **Codec subsets** — HEIF/HEIC resolves and decodes directly coded HEVC image items through the shared managed H.265 decoder, and H.266 items (`.vvic`) through the H.266 one without writing them; that path covers intra pictures from 8 to 16 bits in monochrome, 4:2:0, 4:2:2 and 4:4:4 with every range-extension and screen-content coding tool (intra block copy, palette mode, the adaptive colour transform) — the shared decoder matches all 49 streams of the JCT-VC range extension conformance suite and all 15 of its screen content suite; of a picture with several layers the base layer is shown; separate colour planes and 3D-HEVC are refused by name instead of fabricating pixels. AVIF decodes every AV1 tool, inter prediction included; its writer is lossless 4:4:4 only, with alpha. BPG writes 8-bit 4:4:4 intra PCM pictures in its RGB colour space and refuses every other combination by name; reading goes through the full H.265 decoder, animations, alpha and the range-extension tools included. **JPEG 2000** writing uses a deliberately narrow 8-bit Gray/RGB conforming baseline profile; unsupported optional coding modes are outside that authoring profile rather than encoded with private syntax. **JPEG XL**: container + SizeHeader + ImageMetadata + FrameHeader (ISO/IEC 18181-1 §3.6.2 / §3.6.3 / §3.6.5) are spec-conformant — the all_default fast path that most libjxl-encoded files use is fully supported, and the non-default conditional plumbing (orientation, bit_depth, num_extra_channels, extra_channel_info, color_encoding, tone_mapping, frame_type, encoding flag) is in place. The modular sub-codec decodes 8-bit `cjxl` output exactly, at every effort setting, in colour and grayscale, in one group or several; VarDCT decodes to within a hundredth of an eight-bit level of libjxl and is returned to callers. Three of the four things that stood in its way are done. The block strategies are read from the metadata the file states rather than assumed to be 8x8 everywhere, with the scan that steps over the blocks a large transform covers; the quantisation field is carried into the entropy context; and each of a VarDCT frame's sub-images is read under its own stream number, which is property one and which every one of them was reading as zero, so a tree that told the DC apart from the metadata sent both down the same branch and got neither. A single-group VarDCT frame now follows its bitstream from end to end instead of parting company at the first non-zero coefficient.

Following it is not decoding it. What comes out is close — a few parts in a thousand on small pictures, a few percent on a gradient — and close is not what this package hands back, so a VarDCT frame is still refused. What remains is the arrangement rather than the reading of the coefficients, and it is now a short list. The two scan conventions are settled: the order is computed from the transform's shape and stored transposed, which reproduces the table this decoder has always used for a plain 8x8 entry for entry — sixty-four of sixty-four — so one rule now covers every shape. The next pair went in together, because neither works alone: a transform drawn once from the block it starts at has to take the lowest of its coefficients from the DC values of every block it covers, and drawing it once without that is worse than drawing it repeatedly and letting the last write stand — measured, a gradient went from three percent wrong to forty-five. Rather than restate the specification's forward transform and its scaling tables, the map from those DC values to those coefficients is measured from the inverse transform already here: feed it each lowest coefficient alone, see what average each covered block ends up with, and invert the matrix that falls out. The two cannot disagree, because one is derived from the other. A sixteen-by-sixteen picture came five times closer for it.

The rectangles are settled too, and the answer was a name. A shape's name states its rows and then its columns, so a sixteen-by-eight is eight pixels across and sixteen down; the table of pixel sizes here read every name the other way about and handed the inverse transform each rectangle as its own transpose. The squares could not show it and nothing else looked. That table is now derived from how many blocks a shape covers, which is the format's own, so there is one source for it and the two cannot drift apart again. With it, a rectangular transform improves the picture where before it made it forty times worse, and every shape is now drawn once from the block it starts at. How much of the luma channel the other two carry is also read per tile of eight blocks rather than once for the frame, which is what the format states; on a picture small enough to be one tile the two are the same number and the change cannot be seen, which is the case every file measured here falls into.

Two things are left, and the first of them is not wiring but writing. The edge-preserving filter is parsed and not run, and running the one that is here does not help: it is a single-pass bilateral filter standing in for the format's twelve-tap stencil, and connecting it — with the per-block reach computed properly from each block's quantisation step and stated sharpness — was tried and measured across seven files. Five moved a little closer, one moved further away, and the total was the same to within a part in a thousand. Swapping one approximation for another is not converging on the format, so it stays unconnected until the real filter is written. The second is that a VarDCT frame in more than one group is now sought section by section the way the modular path is — its low-frequency groups, its high-frequency global part and each group's coefficients are read from the offsets the table of contents gives rather than one after another — and that is necessary without yet being sufficient. A two-group gradient gets much further for it, far enough to be turned down by the end-of-stream check rather than by a field read at the wrong offset, which is a later failure and a better one. It did not decode then; it does now, for the reason the closing paragraphs give. The one that states an extra channel does decode now, and the reason it did not is worth keeping: a VarDCT frame's global modular stream carries no colour, because the colour is in the transforms, but it does carry the frame's extra channels at full size. A frame with none states a stream of no channels and nothing is read for it, so skipping that stream went unnoticed until a picture with an alpha plane turned up — there the plane sits in the bitstream and everything after it was read a plane too late. Those two turned out to be one thing, and it was not in the frame at all. Between the image metadata and the first frame sits a bundle carrying the inverse opsin matrix and the weights the upsamplers use, and it was never read. It costs one bit when a file leaves it alone, and the byte alignment that follows the metadata swallowed that bit — so leaving it out was invisible except when the metadata happened to end on a byte boundary and the alignment had nothing left to swallow. There the frame header, the table of contents and every section offset behind it came out one bit short. The two-hundred-wide picture is one of those, and so is the four-group one, whose table of contents had been handing back section sizes that were plain nonsense. The check that cannot be fudged is that a table of contents accounts for the whole file, and both now do: twelve bytes of header and one section of 9,458 for a file of 9,470, and twenty-three bytes and seven sections for one of 27,117.

The next one was the same mistake found a second time somewhere else. The arithmetic decoder inside the entropy reader keeps a bit reader of its own, and when a frame's streams were pointed at their own offsets that inner one was left on the stream the histograms had come from. A frame coded with prefix codes has no such decoder and was unaffected, which is why frames in more than one group had passed for as long as they had; a frame coded arithmetically took its symbols out of the padding at the end of its first section, which is cheap, plausible and wrong. A 257-wide picture's DC image came back in 234 bytes of a 2,077-byte section, at six tenths of a bit a sample; it now takes 1,897, and the values agree with what the same picture gives when it fits in one group.

The largest single correction was about where a transform starts. A transform bigger than one block covers a rectangle of cells and only the cell it starts at carries coefficients, and the format states which cell that is, per cell. This decoder threw that away when it built the strategy plane and worked the answer out again from the shapes of the neighbouring cells — which cannot tell two transforms of the same shape side by side from one transform twice the width. Most of a picture coded in large transforms is exactly that arrangement, so every second one was read as covered and took no coefficients where the file had put some. Carrying the flag through instead roughly halves the difference to libjxl wherever it applies, and moves four pictures from refused to decoded.

The last of those is now done, and it was the largest of them. A frame may state, for a group of shapes, a scan order of its own instead of the one the shape implies, and it states it as a permutation of that natural order rather than as positions, so the two are composed. The permutation was being read only to keep the decoder's place in the bitstream and then thrown away, and every coefficient of every block of every shape the frame had given an order to went somewhere other than where the file put it. Reading the permutation back is a Lehmer code — for each position in turn, how many of the values still unused are smaller than the one that goes there — walked over a Fenwick tree so both halves stay logarithmic. Orders are stated per bucket rather than per shape, and a shape shares its bucket with its own transpose, so both take whichever of the two comes first; computing one for each instead is a different answer and the wrong one.

The last thing measured is the plainest of them. Every transform shape is dequantised with a curve of its own, and the 64x64 and 64x32 shapes had none here — their coefficients were run through the 8x8 curve stretched over the block, which is a different curve entirely. A picture small enough to be a single transform is coded as exactly one of these from end to end, so the whole picture was scaled wrongly. With the two shapes' own bands in place a 64x64 gradient goes from differing in 116 of its 4,096 pixels, by as much as 24 levels, to 2 pixels and one level; the same picture in colour from 158 to 4; and a 300x200 gradient in two groups from 732 of 60,000 to 163. Nothing that did not use those two shapes moved at all.

Two more followed from looking at the worst single pixel rather than at how many differ. A picture whose height divides by eight states that height in eighths and then names its shape, and where the shape is none of the seven the format lists it states its width the same way — five bits of eighths, not the four-selector form a larger picture uses. Reading the wrong one is six bits too many on the very first field, and a 200x256 file had been failing there since it entered the corpus, the only one whose failure never moved while every other cause was found. And the Hornuss and 2x2 shapes, which are not plain transforms and so state their weights outright rather than as a curve, were being given the 8x8 curve; that shows up as single badly wrong blocks rather than as a picture slightly off everywhere, which is why counting differing pixels never found it.

Following that back through the shapes found the largest thing left, and it was not an algorithm at all. Every shape's weights come from a handful of numbers describing how the quantisation step grows with distance from the corner of the block, and those numbers are the format's rather than a decoder's to choose. Most of the ones here were plausible round figures — a 32x32 starting at 22,000 where the format says 15,718.408, with seven of them where the format states eight. The 8x8 curve was right, which is exactly why a picture made of plain 8x8 blocks came out nearly exact while the same picture coded in 32x32s came out twelve levels wrong everywhere inside each transform. What gave it away was encoding one picture at six different qualities: the error was small at the finest and at the coarsest and large in between, which is not what a quantisation fault looks like — it is what it looks like when the encoder changes which shapes it uses.

Putting the stated curves in place takes the corpus from 4,317 differing pixels to 1,306, and the worst pixel of most pictures from twenty or thirty levels down to below ten.

Every lossy file in the corpus decodes — 36 of them, from one group up to twelve. Against `djxl`, counted in pixels that differ out of the picture's own: a 16x16 one of 256; a flat 64x64 two of 4,096, a gradient two, a single dot two, a single block three, the gradient in colour four, a plasma eight; a 100x100 with an alpha plane nine of 10,000; a 96x96 16 of 9,216; a 128x96 18 of 12,288; a 128x128 26 of 16,384; a 160x160 40 of 25,600; a 200x150 plasma 49 of 30,000; a 192x192 55 of 36,864; a 300x200 gradient 59 of 60,000; a 224x224 72 of 50,176; a 200x256 73 of 51,200; a 250x250 86 of 62,500; a 256x256 88 of 65,536; a 400x300 in four groups 304 of 120,000. Hoisting that turned up the last of the group faults, and it was the same mistake in a third place: a block's quantisation step was being read at the block's position within its own group rather than within the picture. That is the same number for the group that starts at the corner and the wrong one for every other group, so it could not show in any picture small enough to be a single group — which is most test pictures. Reading it from where the block actually sits takes a 257x256 in two groups from 174 differing pixels of 65,792 to 91 and its worst pixel from 20 levels to 4, a 400x300 in four from 304 of 120,000 to 166, a 640x480 in six from 723 of 307,200 to 411, a 1,024x768 in twelve from 1,165 of 786,432 to 949, and a 260x48 from a worst pixel of 56 levels to 6. Not one single-group picture moves by a sample.

And one correction that had been tried and rejected became right once the curves were. The three shapes that divide the 8x8 block take the smaller shape's curve spread back over it — each row of a 4x8 covering two of the block's — rather than a curve built at the block's own size, which stretches it over twice the distance. Spreading it was measured once before and made those blocks slightly worse, so it was not kept; it was the numbers underneath that were wrong, and with those right the same change takes the worst pixel of a picture with an alpha plane from 25 levels to 8, a 128x96's from 4 to 2, and a 64x64 plasma's from 10 to 7. Rejecting it the first time was right on the evidence then available, and so was trying it again once the ground under it had moved.

The worst single pixel is usually under ten now, where before this work most of these files could not be read at all.

Counting pixels that differ had stopped being able to say much, because most of what was left was smaller than the eight-bit step it was being rounded into. `djxl` will write a decode as thirty-two-bit floats, already through the transfer curve, so the two can be compared before either is rounded — with both clamped to the representable range first, because libjxl keeps values outside it and this does not, and comparing those instead measures the clamp rather than the decoder. At that precision the remaining difference turned out to be unbiased and spread over every sample rather than concentrated anywhere, four tenths of a level on average across a plasma, which is the shape of something applied to every coefficient rather than to some feature of the picture.

It was. Quantising rounds towards zero, so a coefficient that comes back as one step was more likely a little under one than a little over, and the format says what to assume instead of leaving a decoder to take the number at face value: a lone step is worth slightly under one, by an amount stated per plane, and anything larger is pulled towards zero by a fixed amount divided by itself. A picture with any detail in it has a great many coefficients at exactly one step, so taking them at face value left a fraction of a level on nearly every sample — too small to see in an eight-bit count, too widespread to be found by looking for a broken feature.

With it, the decoder agrees with libjxl to within the precision floats are kept in: a 64x64 plasma's worst sample goes from six and a half levels out to a thousandth of one, a 128x96 to two ten-thousandths, and a flat picture, a gradient and a picture of one dot are exact. Rounded to eight bits, forty-three of the forty-five files measured here differ from `djxl` by at most one level anywhere. That last count is against `djxl`'s dithered output and so overstates the difference; see the closing paragraphs.

One frame in the corpus stayed stubbornly wrong after that, and it was the shortest header of the lot. A frame may state nothing at all, in one bit, meaning every field takes its default — and that includes the nested bundles, of which the loop filter is one. Its own defaults are the smoothing filter on and two passes of the edge-preserving one. Reading the short header as stating no filtering, and therefore meaning none, turns the frame that asks for the most into the frame that asks for nothing; with the smoothing filter left off, that picture was nine times further from libjxl than any other. One block of one picture stayed wrong after that, and it was the same mistake once more in the last place it could hide. A shape that divides a block gathers its pieces by the numbers the format states, so those pieces come out the written way round while the transform expects the stored way round. It shows only on the square pieces — a four-by-eight strip is stored with its short side first whichever way it is read, so turning it is the same as not turning it, and only a four-by-four can tell. Turning the quarters of a 4x4 block and the square quarter of a corner block takes that picture's worst sample from six and a half levels out to three thousandths.

With that, every one of the forty-five files measured here agrees with libjxl to within a single level at every sample, and to within about two ten-thousandths of a level before either is rounded. What is left is not a defect: the two decoders part only where a value sits closer to a rounding boundary than the difference between two independent float pipelines.

The same precision settled two things the eight-bit measurement could not. The smoothing filter is doing real work and doing it right: without it the same picture was nine times further out. The edge-preserving one is very nearly a no-op on a photograph, because the encoder marks about half its blocks as not to be filtered — which is why connecting it measured neutral, and why that was not evidence against it.

What it did not settle was the last level, and that turned out not to belong to this decoder at all. `djxl` does not write the value it decoded. Every eight-bit sample it writes has a value from a fixed 32x32 blue-noise pattern added to it first, offset differently per channel, so that quantisation shows up as noise rather than as banding — `kDither` in `lib/jxl/render_pipeline/stage_write.cc`, applied to all eight-bit output, with no switch to turn it off. Its own float output does not go through it, which is why the two disagree: `djxl`'s `.ppm` differs from `djxl`'s own `.pfm` in the same samples, and by the same one level, as this decoder did.

So every eight-bit count in the paragraphs above is too large, and the ones near the end are almost entirely pattern. Adding the same pattern to this decoder's output before comparing — like with like — the three fixtures kept for it go from 1,701, 4,889 and 9,218 samples differing to **0, 3 and 2** — five rather than three for the middle one on Windows, since which samples fall on the wrong side of a boundary depends on the platform's `MathF.Pow`. Across the whole corpus of 49 lossy files, from 16x16 to 1,024x768, 290 samples of 6,174,252 differ, none by more than one level, and every one of them is a value sitting nearer a rounding boundary than the two decoders agree. Measured before either is rounded, the largest disagreement anywhere in the corpus is **0.011 of one eight-bit level**.

Lossless files were never touched by it, which is why it went unnoticed for so long: their samples land on whole numbers, and a shift of less than half a step rounds back to where it started. Only lossy output has fractions for the pattern to move, so the moment the modular codec became exact the discrepancy looked like it belonged to the codec that was not.

That is the answer to the question the rest of this section was asking. The decoder was not a couple of levels out; the reference was noisy on purpose, and comparing against it had been measuring the noise. Lossy frames are handed back to callers as of that measurement. This reader does not dither — the nearest value is the honest answer to a decode, and a caller who wants libjxl's rendering can add the pattern themselves — so a decode here will differ from `djxl`'s `.ppm` on roughly a sixth of its samples by one level, and agree with `djxl`'s `.pfm`. `LibjxlLossyParityTests` pins both halves of that, including the count without the pattern, so that if libjxl ever stops dithering the fixtures are known to need rebuilding rather than the decoder.

Two things were being refused that had nothing to do with the coefficients. The first was splines, a layer that had been a stub: it read a one-bit flag for whether the frame had any and threw if it did. There is no such flag — a frame says so in its header, and the section begins on its entropy histograms — so the stub was reading a bit that belonged to something else. What the layer actually does is draw: each spline is a run of control points and four 32-coefficient curves giving colour and width along the path, tessellated centripetally, walked a pixel at a time, with a normalised Gaussian splatted at every step. Three things had to be right that are easy to get wrong, and each was caught by measurement rather than by reading. The zig-zag that unpacks signed values has to be cast back to a signed 32-bit number before it is widened, or every negative becomes four billion and the first curve that turns left is refused as out of bounds. A spline states its colour against the luma channel exactly as a block does, and the blue half of that relation starts at one rather than at nothing — passing zero left red and green already exact while blue was out by up to 133 levels, which is what made it findable. And the radius each Gaussian is drawn to comes from a constant libjxl puts behind a build flag; the flag defaults to the accurate setting, and taking the faster one costs only the faint outer edge of every splat, which showed up as six hundredths of a level and nothing more. With those three, a picture that is nothing but splines differs from libjxl's float decode in 52 samples of 12,582,912, all of them on a rounding boundary.

The second was not a gap in a codec but a wrong idea about what a file is. Two fixtures state that their frame is not the last one, and this reader was reading the first and stopping. What a file of several frames means depends on what kind of file it is: in a still picture they are layers — each may cover only part of it, may be drawn over an earlier one rather than replacing it, and may be kept aside for a later one to draw over — and the picture is the last of them after all of that; in an animation they are moments rather than layers, and the still picture is the first frame a viewer would show. Both are implemented now, and getting there turned up three separate faults that had nothing to do with each other.

The frame header decides one of its own fields on whether the frame covers the whole picture, and the parser here answered no to that question every time — it read the crop only to step past it. A frame that covers less than the picture has to say which older frame it is drawn over even when it replaces rather than blends, so skipping that field costs two bits and takes the whole rest of the header with it. Then the composition itself: where the frame lands, which of four kept-aside frames it is drawn over, and alpha compositing with the associated-alpha case kept apart from the ordinary one, because they are different formulas and not a scale factor apart.

The third was in the modular decoder and had been there all along. The `Select` predictor was PNG's Paeth filter. They are not the same: Paeth compares three ways and can return the corner sample, while the format's `Select` computes the gradient and takes whichever of the two neighbours it lands nearer, never the corner. The two agree on most pixels, which is why nothing had caught it — no file in the corpus used that predictor. When one finally did, a single wrong sample was enough: the samples a pixel is predicted from are also what the decision tree branches on, so one wrong value sends the next pixel down the wrong branch, reads it from the wrong context, and the reader runs off the end of the frame. That is what a four-frame animation of a traffic light was failing on, and it now decodes **byte for byte** against `djxl`.

The noise layer went in last and was the one place where being close would have been worthless. A frame may ask for the grain the encoder threw away to be put back, stating only how much of it there was at eight brightness levels; the field itself is generated. That makes it look like a decoder's own business, and it is the opposite: the generator is stated, seeded from the frame's index and the group's corner, so every decoder puts the same grain in the same places. A field of somebody else's random numbers is a different picture that happens to look equally grainy, and nothing about it would look wrong.

It measured wrong at first — a couple of levels out everywhere, with the two fields only a fifth correlated — and the reason was one number. libjxl raises its count of shown frames before it decodes a frame rather than after, so the first frame shown is seeded as the first and not the zeroth. Seeding it with a zero gives a field with nothing to do with libjxl's. With the one, the file agrees with libjxl's float decode in every one of its 9,216 samples. A picture of several groups is not one field but one per group, each starting the generator afresh from that group's corner, and how many times the generator turns per row is decided by the group's own width — so the narrow group at a right-hand edge takes fewer turns than the rest. They are laid into the same three planes and the filter that shapes them runs across the whole picture afterwards, which is what makes a group's edge take the numbers of the group beside it rather than a reflection of its own. Measured on five pictures from 260 square to 1,024 by 300, chosen so that groups are cut short in both directions, every one agrees with libjxl's float decode at every sample but a handful sitting on a rounding boundary.

Patches were the last of the layers and the one that found the oldest fault. Where a picture repeats itself the encoder codes the repeated thing once into a frame that is never shown and states where to stamp it, so reading them means reading frames that are kept aside rather than displayed, cutting rectangles out of them, and blending each copy in one of eight ways. All of that went in and the stamps landed in the right places and were still wrong, by up to fourteen levels, on the pixels they covered and nowhere else.

The kept-aside frame is stored in XYB, in units of each channel's own quantisation step, and a frame that states its own steps states them in hundred-and-twenty-eighths. This decoder took the stated number at face value. It had done so from the beginning and it had never mattered, because every file measured until now takes the default steps — and the defaults were right. A frame that states its own is the only one affected, and a patch source is exactly that kind of frame. With the divide in place the same file agrees with libjxl's float decode in all but 3 of its 98,304 samples, and all three of those are on a rounding boundary.

The last one refusing was not a codec at all. A picture may carry an embedded colour profile, and the profile is entropy-coded — every byte in a context built from the two before it, so there is no length to step over and the only way past it is to decode it. This reader decoded it in the wrong place: one bundle too early, before the custom-transform data rather than after. libjxl's own decoder names a field for that ordering and says so in a comment. Reading it early lands in the middle of the transform data and fails on a histogram that is not one, so a file with a profile could not be opened at all. Moved after the transform bundle, it decodes byte for byte.

The plainest confirmation came from the files that had been left out of all of this. Anything deeper than eight bits used to decode correctly and then be dropped on the way out, because the picture handed back was a byte array; they are carried at sixteen bits now, as `Rgb48` or `Gray16`, rather than narrowed to fit. libjxl applies the pattern only where the sample type is one byte wide, so at that depth the two decoders can be compared with nothing in between — and a 16-bit lossless file comes back **identical to `djxl` sample for sample**, seven of seven in the corpus. The 16-bit lossy file differs by at most two parts in 65,535, which is the same 0.01 of an eight-bit level the float comparison reports, arrived at without needing floats to see it.

The frame in more than one group turned out to be the same mistake a third time, one layer above the last two. A group's coefficients are read with the histograms the frame states once in its high-frequency global section, but out of that group's own run of bits, and the arithmetic decoder over those histograms was left on the section the histograms came from — so it took its state word, and every symbol after it, from the wrong place. libjxl builds a fresh one per group over the shared histograms, and the state word each begins with sits at the group's own offset; with a single group the two are the same position, which is the whole reason it stayed hidden. Every multi-group file measured here now decodes, and not one single-group picture moved by a pixel: a 300x200 in two groups 570 of 60,000, a 257x256 610 of 65,792, a 400x300 in four 1,102 of 120,000, a 640x480 in six 2,749 of 307,200, and a 1,024x768 in twelve 5,374 of 786,432 — under one percent in every case, which is closer in proportion than most of the single-group pictures above.

The AFV shapes went the same way, and they were the last of them. An AFV block is three curves laid together — its odd rows a 4x8, its even rows and odd columns a 4x4, and what is left the shape's own, five entries stated outright at the corner and eleven read off four bands — and all four turns of the shape share one table. The two measurements disagree about it, which is worth saying rather than picking the flattering one: the one-dot picture's worst pixel comes down from 165 levels to 149 while its count of differing pixels goes slightly up, which is what a locally more faithful table does when errors around it were cancelling against the old one.

Measuring per shape rather than per picture then said where the rest of the error is. Taking a 128x96 apart by the shape of each block: its 151 plain 8x8 blocks were 2.0 levels out on average — as near exact as the flat pictures — while every shape that is not a plain 8x8 sat between five and twenty-nine. Within that, the split was not between large and small but between a shape and its transpose: a 16x8 at 5.5 against an 8x16 at 29.0, a 32x16 at 6.8 against a 16x32 at 22.1. The tall ones were right and the wide ones were not.

The weights were the obvious suspect and are not the answer. A shape and its transpose share one table, which this built as two, laid out along opposite axes; building the one the format gives them moved the 8x16 from 29.0 to 26.5 and the 16x32 the other way from 22.1 to 25.0. That settled it rather than fixing it — the same table now served a shape at 6.8 and its transpose at 25.0, so whatever separated them was not the table.

What they also share is the permutation that states their scan order, and that is where it was. The order a permutation permutes is the natural order, and a shape and its transpose do not have the same one. libjxl can hand them a single order because it keeps every transform's coefficients in one normalised layout; this decoder keeps them in the shape's own, so a 16-wide shape was being handed the order of its 8-wide transpose and every coefficient in it went somewhere else. Reading the one permutation the file states and composing it onto each shape's own order takes the 8x16 from 29.0 to 5.0 and the 16x32 from 22.1 to 5.1, leaves the two that were already right exactly where they were, and moves no other shape at all. Across pictures: a 128x96 from 78 differing pixels of 12,288 to 62, a 400x300 from 1,102 of 120,000 to 1,022 with its worst pixel down from 71 levels to 54, a 200x150 from 362 of 30,000 to 340.

Two things were tried against the shapes that are left and neither is it, which is worth writing down so they are not tried twice. The three shapes that divide the block into smaller transforms have tables too short to cover it and fall back to the 8x8 one stretched; giving them the real thing — the smaller curve spread back over the block, which is what the format says — moves a 4x8 from 21.4 to 22.8 and an 8x4 from 21.0 to 21.8, the wrong way. And turning the rectangles' dimensions round wholesale moves almost every picture by a percent or two in both directions while moving the rectangular blocks themselves not at all. Neither was landed.

So what is left is the shapes that divide the 8x8 block rather than cover several of them — the pair that split it in half at 21, the four that quarter it, the 2x2 cascade at 23, the Hornuss and the AFV corner — and it is their inverse transforms rather than their weights.

Four things about those transforms have been checked and are not it, and the checks are cheap to redo if any of them is doubted. The two halves of a split block take their level from a sum and a difference of two coefficients, and that pair is unscaled: putting a half, a root two or a two on it makes a 128x96's split blocks 36 to 67 levels out against the 21 they are now, so the plain sum and difference is right. The block those halves are gathered from is the full sixty-four either way, so nothing is being read short. The coefficients each half takes — alternate rows of the block, and the shorter axis laid out first — are gathered the way the format states. And the weights, as above, are not it either. The transforms themselves were then held to two properties that need no reference decoder to check, and both hold. A block with nothing but its lowest coefficient comes back flat, at exactly that value, for every one of the twenty-one shapes — which matters because an encoder picks a shape per block and a flat region may well be covered by several different ones, so a disagreement between them would show up as stripes along the seams and nothing in the picture would say why. And a lone coefficient carries its whole weight into the block whichever shape holds it, so one quantisation step means the same thing across the family. Both are now tests.

The transforms were then written out a second time, slowly, from the definition — a sum over cosines, one axis then the other — and compared against the butterfly the decoder actually uses. They agree to a hundredth of a level for every whole-block shape from 8x8 to 32x32 and for both of the shapes that split a block in half, the second of these reproducing the gather, the sum-and-difference and the transpose that libjxl's own code spells out. That is now a test, and it needs no reference decoder to run. The coefficient order was checked the same way, against libjxl's walk of the diagonals: the same aspect mask, the same shift, the same seed, the same two passes, consistently transposed where this decoder keeps a block in the shape's own orientation rather than the normalised one libjxl uses.

So the transforms are the transforms, the orders are the orders, the weights have been ruled out and the error does not track detail — a 128x96's blocks are two levels out at every level of local contrast, and the shapes that are wrong are wrong evenly. Every part of the path has now been checked against something outside itself except one, and the fault is in what is left rather than in any of them: the picture is assembled without the edge-preserving filter, which is parsed and not run. That is the next piece of work, and it is the one thing left that would act unevenly from one shape to another, because an encoder chooses a block's shape and its filter strength out of the same local decision.

It is now written and run. Three passes, of which a frame asks for one, two or all three: the first weighs twelve neighbours, the other two weigh four, and the first two decide how alike two pixels are over a five-point cross rather than at the single pixel. How strongly it acts is per block, from that block's quantisation step and a sharpness the encoder stored beside it — and where the encoder stated no sharpness the format's own arithmetic takes the strength past a threshold that means the block is copied through untouched, which is how an encoder says to leave a block alone. About half the blocks of a photograph are marked that way.

It changes very little, and that is the answer to the question it was written to settle. Six files come slightly closer to libjxl and a dozen slightly further, and the corpus as a whole moves by under one percent — a gradient of 300x200 from 157 differing pixels of 60,000 to 152, a 128x96 from 61.7 of 12,288 to 61.1, against a 400x300 from 1,022 of 120,000 to 1,034. So the filter is not what the remaining error is, any more than the weights or the transforms or the orders were. It is kept because the format says to run it and this now runs it as the format states, not because it made a picture better.

Ruling all of those out is what found it, because it left only one place to look. A block is kept here the way the scan order fills it, which for an 8x8 is the transpose of the way the format writes it down. The two pair up and a transform over the whole block cannot tell them apart, because turning both the coefficients and the result round changes nothing — which is exactly why every whole-block shape decoded correctly and hid this for so long. The shapes that divide the block can tell, because they do not transform the block: they pick particular rows out of it by number, two alternating sets for the pair that split it, four for the ones that quarter it. Handed the block the other way round, every one of them was reading its neighbour's rows.

Turning it round at that boundary takes the pair that split a block from 21 levels out to 4, the 2x2 cascade from 23 to 1.2, and the corner shapes from 165 and 184 to 48 and 69. The worst single pixel in a picture falls with them: a one-dot picture from 149 levels to 12, a 128x96 from 35 to 8, a 100x100 with an alpha plane from 239 to 117, a 400x300 from 54 to 36. What is stated as the two levels of a split block — their sum and their difference — is now what the two halves come out at, which is a thing that can be asserted without a reference decoder and is.

That left one picture nearly exact and the rest not, and the difference between them said what was next. Taken apart by shape, a 128x96 of a grey subject came out between one and seven levels for every shape it uses, while a plasma of the same size came out at twenty for all of them, its plain 8x8 blocks included. A fault that spares one picture and touches every shape of another is not in the shapes; it is in what the two pictures do not share, which is colour. The two chroma planes are written down as what is left of them once their share of the luma has been taken out, and how large that share is is stated per tile of eight blocks by eight — not once for the frame, which is what this took for every tile. On a grey picture the encoder states nothing and the frame's own figure is right, which is exactly why that picture was already nearly exact and hid it.

Reading the share per tile, as the frame states it: a 200x150 plasma from 317 differing pixels of 30,000 to 128, a 64x64 plasma from 43.6 of 4,096 to 11.2, a 100x100 with an alpha plane from 104 of 10,000 to 27, a 400x300 from 1,026 of 120,000 to 800, a 192x192 with its worst pixel down from 69 levels to 23. The grey picture does not move at all, and neither do the flat or the gradient ones. Across everything measured here the total falls by another quarter.

What is left is a shorter list than it was. The edge-preserving filter now runs — libjxl's three passes, the twelve-tap first one and the two four-tap ones, each block's strength taken from its quantisation step and stated sharpness — and across 56 `cjxl` 0.13 pictures at every filter strength from none to three, with and without the smoothing filter and one to six groups in size, every sample lands within one level of `djxl`'s float decode, the 759 that differ by one all sitting within a fiftieth of a level of a rounding boundary. Which histogram set a group was coded with is stated in a field whose width is the log of how many sets the frame declares, and every file measured here — up to a 1,024x768 one in twelve groups — declares exactly one, so the field is zero bits wide and reading it could not be told apart from not reading it; it is left alone rather than written blind. A frame whose token stream did not return the arithmetic decoder to its initial state, or whose blocks did not each run to the end, is refused; those catch a reader that has lost the bitstream, though not on their own one that has followed it and rebuilt the picture wrongly, so they back up conformance rather than substituting for it. **JPEG XR** decodes every pixel format and coding option through a conversion of jxrlib's decoder, byte for byte with jxrlib, and refuses only what jxrlib refuses: an n-channel picture with interleaved alpha. Its writer covers Gray8, RGB24 and RGBA32. Camera RAW decodes the sensor data of DNG (uncompressed, lossless JPEG, lossy JPEG, Deflate with integer and floating-point predictors, JPEG XL; strips or tiles; colour-filter or LinearRaw; with its opcode lists), Fujifilm RAF (compressed lossless and lossy, X-Trans and Bayer, packed and unpacked, SuperCCD), Olympus/OM System ORF and ORI (compressed 12 and 14-bit, packed, unpacked) and Panasonic RW2, Leica RWL and Panasonic .RAW (RawFormat 1 to 8 and the older packed and unpacked layouts), each sample for sample against LibRaw; Pentax PEF (compression 65535 with default and MakerNote Huffman tables, 12 and 14-bit CFA and four pixel-shift frames) is also decoded, with an opt-in LibRaw corpus test; Canon CR2, Nikon NEF and Sony ARW2 are developed from their own paths, and other makers' raws are shown from their largest preview. Raw DNG is written uncompressed or as lossless-JPEG tiles. Refused by name: writing RAF, ORF, RW2 or PEF sensor data (no camera-authentic encoder exists to check one against); merging an EXR or SuperCCD SR file's second frame into a wider range (the first frame is developed, as LibRaw does); Olympus colour matrices (they come from per-camera tables, not the file, so ORF pictures use the camera's white balance and no matrix); Pentax PTX naming is unverified, camera-specific crop and colour calibration are not supplied, and pixel-shift frames are exposed separately rather than merged; Panasonic RawFormat above 8; a DNG opcode not marked optional that is not implemented.
- **Arc/Info ASCII Grid** — every number is read and written exactly; each cell of GDAL's own test grids and of files written here equals what GDAL 3.12.2 decodes. As a picture, whole numbers from 0 to 65535 keep their value as grey samples, and anything else is spread between the smallest and largest value over 16 bits, so a grid converted by way of a picture keeps its look and header but not those numbers. Cells without data are transparent; where the header names no marker, -9999 is one, as Esri states and GDAL does not. Partly transparent pixels are written opaque, and colours as grey. A grid with more or fewer values than its header states is refused.
- **Datum shift grids (NTv2, VDatum)** — every value and position of 213 files in use (85 NTv2, 128 VDatum; 1168 pictures) and of 600 files written here equals what GDAL 3.12.2 reads, and each file is written again byte for byte. An NTv2 file shows four pictures for each of its grids: shift of latitude, shift of longitude (positive to the west), accuracy of both. Whole numbers from 0 to 255 keep their value as grey samples, 16-bit samples are stored as 1/257 of theirs, and anything else is spread between the smallest and largest value over 16 bits. A picture saved as NTv2 becomes the shifts of latitude and loses its transparency, as the format knows no node without data; colours are written as grey. Velocity grids (`.gvb`) and the old text form of `.gtx` are refused, as no file of either was found.
- **NOAA grids (NADCON, GEOID, VERTCON, `.b`)** — every value and position of 313 files in use (122 NADCON and VERTCON 2, 5 GEOID, 186 `.b`) and of 799 files written here equals what GDAL 3.12.2 reads, and each is written again byte for byte. GDAL does not take `.94` and `.b` grids of heights as they are; for the comparison they got the name NADGRD and the kind of 16-bit numbers. One more file, of 32-bit numbers in little-endian order, GDAL takes for big-endian and refuses. No `.b` file in use had values other than floats; the other kinds follow NOAA's description. Values become grey samples as in NTv2 and VDatum. Nodes without data are transparent in VERTCON 2, the other formats know none. Shifts of longitude in `.los` are positive to the west, as the files have them. NADCON grids need at least 23 columns, so narrower pictures are refused.
- **Geoid grids (BYN, ISG)** — every value of 5 BYN grids and 228 ISG models in use, and of 400 files of each kind written here, equals what GDAL 3.12.2 reads, and so does every position in degrees. For 14 of the models GDAL needed a copy without comment, control characters and the name of a map projection, with blanks between numbers that touch, or without its check of the boundaries. BYN files are written again byte for byte, ISG files with the same texts and numbers. No BYN grid with scaled boundaries was found; GDAL takes them for thousands of seconds, which is followed unless they are too large for it. Refused by name: ISG files of scattered points, of which none was found and whose description contradicts itself, and values that are not listed row by row. Values become grey samples as in NTv2 and VDatum, and nodes without data are transparent.
- **Meta Raster Format** — every sample of 319 rasters written by GDAL 3.12.2 in nine packings and ten kinds of numbers, and of 900 written here, equals what GDAL reads, slices, overviews and big-endian samples included; JPEG tiles differ by at most 3 steps of 255 and have the same empty pixels. Rasters found online agree too. 5908 of 5909 QB3 streams equal what Esri's library 2.1.2 reads; the last one that library writes wrongly, and it is refused. LERC is written without loss, and QB3 is not written. Refused by name are JPEG tiles packed with Brunsli, tiles of a cache that were never fetched, and tiles with some of the bands. Floating-point and wide whole numbers are spread over 16-bit grey for the picture; `MetaRasterFile.ReadSamples` gives the numbers themselves.
- **Terrain grids (Binary Terrain, ZMap Plus)** — every value and boundary of 15 Binary Terrain and 17 ZMap Plus grids found online, and of 300 files of each kind written here, equals what GDAL 3.12.2 reads; Binary Terrain is written again byte for byte, ZMap Plus with the same numbers, remarks and layout. Eight of the ZMap Plus grids also equal their twins in GXF, within the digits those keep. GDAL got the grids of RMS without the remark behind their header, which it does not read. Two things follow the descriptions alone, as no file with them was found and GDAL reads them otherwise: Binary Terrain 1.0, whose fractions GDAL takes for whole numbers, and ZMap Plus values without a decimal point, whose last digits are the decimals. As a picture, whole numbers from 0 to 65535 keep their value as grey samples, and anything else is spread between the smallest and largest value over 16 bits. Nodes without data are transparent, partly transparent pixels are written opaque, and colours as grey. Refused by name: ZMap Plus files of points and polygons.
- **Exchange grids (GXF, GRASS ASCII, SIGDEM)** — every value of 24 GXF and 2 GRASS grids found online, and of 200 files of each format written here, equals what GDAL 3.12.2 reads, after its reading is completed where it leaves out the transform of plain numbers, the multiplier of GRASS and rows that run up or down. No SIGDEM file in use was found. Base-90 numbers of more than 8 digits are refused, as a double does not hold them. Whole values from 0 to 65535 keep their value as grey samples, anything else is spread between the smallest and the largest over 16 bits; points without data are transparent; colours are written as grey.
- **Heightfields (Terragen, Leveller, HF2)** — every height, position, scale and offset of 6 heightfields found online, of 300 files of each format written here and of 350 written by GDAL equals what GDAL 3.12.2 reads. The sample of the HF2 author is packed again byte for byte, and its heights are those of the same terrain in his two other formats within their precision. The one Leveller file in use is of version 6; GDAL's own Leveller writer states a wrong length, so nothing opens its files. None of the three knows a point without data: a transparent pixel becomes height 0. Whole heights from 0 to 65535 keep their value as grey samples, anything else is spread between the lowest and the highest over 16 bits; colours are written as grey.
- **Golden Software Surfer grids** — every value, node without data and position of GDAL's test grids, of a real Surfer 7 grid of 472x503, and of 900 grids written here and 2700 written by GDAL equals what GDAL 3.12.2 reads; binary grids are written again byte for byte. As a picture, whole numbers from 0 to 65535 keep their value as grey samples, and anything else is spread between the smallest and largest value over 16 bits. Nodes without data are transparent, partly transparent pixels are written opaque, and colours as grey. Values above the blank value are no data, as Golden Software states for version 1; GDAL takes them for measurements. Fault lines go by the vendor's description alone, as no file with them was found; rotation is kept and, as in Surfer, not applied. Surfer 6 grids hold at most 32767 columns and rows.
- **CUPS raster / PWG raster** — every page of files by Ghostscript and libcups, and of the Printer Working Group's own samples, holds the samples libcups reads, and what is packed here is packed as libcups packs it, byte for byte. A page is shown as rasterview shows it: inks taken away from white one after the other without a profile, `CIELab`, `ICC1` to `ICCF` and `CIEXYZ` turned into sRGB, gold, silver and white ink as black, and the inks of `Device` spaces as cyan, magenta, yellow and black where there are three, four or six of them and as black otherwise. Samples of Adobe RGB are not converted; the picture says what they are. In pictures made of a page, its colour space, resolution and the names of media and page size go along; the rest of the header is kept only from raster to raster. Pictures are written as version 2 with one page: black and white as a bit, everything else with 8 or 16 bits as grey, sRGB, or in CUPS raster RGBA; for PWG raster what is transparent becomes white. The two bytes of a pixel with 16 bits in all are taken in the order of the colours in either byte order, as the specification has them; libcups turns them round where the file has the other order than the machine. Apple's raster (`UNIRAST`) is another format and refused.
- **NITF** — every sample, geotransform and coordinate system of 93 images in GDAL's, OSGeo's and JITC's test files equals what GDAL 3.12.2 reads, but for ten: GDAL takes the bits of 12-bit samples in another order, the default tables of JPEG in the wrong order and unmarked red, green and blue for luminance and colour differences, lacks a value in its table for ARIDPCM, and does not read bi-level rows that end within a byte. For JPEG, djpeg confirms what is read here. Of 206 files written here in all packings, sample types and orders, GDAL reads each as it was meant but for the 12-bit ones, those of signed bytes, which it takes for unsigned, a bi-level one whose rows end within a byte, and lossless JPEG, for which it has no decoder and djpeg confirms the samples. The missing value of the ARIDPCM table was concluded from its symmetry and one picture. Rates of ARIDPCM other than 0.75, C6, C7 and I1 are refused by name, because neither a sample nor a program to compare with was found
- **ECW** — six real files of versions 2 and 3 are read. Opacity has the checksum GDAL's tests record from ERDAS's library, and the colours have its mean and deviation within 0.05 of a step in `jrc.ecw`; the colours of the version 3 file differ slightly from that library, by less than one step in the mean. Three synthetic files with every packing have the digests ecw2tiff records. Opacity is a mask, as that library shows it: half and more is opaque. Every band beyond the colours is a grey image of its own. A file read and written again keeps its coefficients, so nothing is lost; prefix codes are chosen anew. No other program has opened a file written here: the writer was checked by packing the streams of real files again, which gives the original bytes but for the order of equal prefix codes and the last bytes of arithmetic codes, and by the reader. New pictures are stored with 8 bits, as YCbCr or grey, each sample within about 5 steps at the finest setting; `EcwFile.FromRawImage` takes coarser ones and a place. Sides of one pixel are refused, because every stage has to be smaller than the picture. Not checked for want of a file: version 1, samples of other than 8 bits. Refused by name: signed samples, more than 16 bits, packed tables of tiles in version 3
- **DTED** — levels 0, 1 and 2 and any other size four digits can state, in every latitude zone; each height of GDAL's test cells, of two whole level 1 tiles and of cells written here equals what GDAL 3.12.2 decodes, and a cell read and written again is the same file. Tape labels, origins with longitude and latitude swapped, negatives in two's complement, FalconView's header layout and cells with only some of their columns are read. As a picture, heights from 0 to 32767 keep their value as grey samples, and a cell with negative ones is spread between its lowest and highest over 16 bits; the header and that range travel as `DTED.` text entries, from which the writer restores them. Posts without data are transparent. Partly transparent pixels are written opaque, colours as grey, and 16-bit pictures with samples above 32767 with 8 bits. Refused by name: a column that does not add up to its checksum while others do (where none does, the producer summed up something else, and `HasMatchingChecksums` says so), a cell cut off within a column, heights below -16000 in the writer (readers take them for two's complement), and the shortened columns of partial cells on magnetic tape, which GDAL does not read either.
- **ERDAS IMAGINE (HFA)** — every pixel type (u1 to c128), uncompressed and run-length blocks, spill (`.ige`) files, overviews in the file or in its `.rrd`, colour tables and histograms (spread by their unique-value bin functions, as GDAL does), no-data, statistics, `Map_Info`, `Projection`, `Datum`, the ESRI PE string and the `GDAL_MetaData` table are read; every layer is checked against what GDAL 3.13.3 decodes from GDAL's own test files and from files its HFA driver wrote. The writer lays files out as GDAL does, with its dictionary, and GDAL reads back every sample of every type it writes, compressed and spilled. Refused by name: an `.rrd` or `.aux` on its own (it holds another raster's overviews or description, as GDAL also refuses), a spill read from bytes alone (open the `.img` by its path), a block that runs past the end of the file (GDAL zero-fills it; this reader will not invent samples), and run-length blocks of f64 or complex samples, which the format does not define. Not done: the coordinate system is not converted to OGC WKT (the `Eprj_*` records and the PE string are surfaced instead, as `HFA:` text entries on the `RawImage`), a rotated transform (`MapToPixelXForm`) is read but not written, and overviews are not written. A `RawImage` holds u32 and s32 samples as 32-bit float, exact up to 2^24; the layer's `Samples` keep every value.
- **Esri BIL / BIP / BSQ** — a raster is known by the `.hdr` beside it, which has to state `NROWS` and `NCOLS`, and can be opened by its data or by that header; bytes alone are refused, because the data says nothing about itself. Every value, marker and geotransform of GDAL's own test files, of files GDAL writes and of files written here equals what GDAL 3.12.2 reads, and a raster read and written again is the same set of files. Samples of fewer than eight bits, `BANDROWBYTES`, `TOTALROWBYTES` and `BANDGAPBYTES` follow Esri's paper and were checked against layouts made with numpy: GDAL ignores all of them, and the files it writes with `NBITS` below 8 hold a byte a sample, which is recognised by their size. As a picture, bytes and unsigned 16-bit samples keep their value, fewer bits are spread over eight, other whole numbers from 0 to 65535 keep theirs, and anything else is spread between the smallest and largest value over 16 bits; sample type, marker, place and that range travel as `EHdr.` text entries, from which the writer restores whole numbers of up to 16 bits exactly. A single band with a `.clr` is drawn in its colours, values it leaves out in black as Esri states. Three bands are one colour picture; with more, each band follows by itself. The writer lays data out as the extension says, `.flt` as floating-point numbers. Fully transparent pixels get a value no other pixel has, partly transparent ones are written opaque. The stretch in a `.stx` can be asked for and is not applied. Refused by name: other sample sizes, 64-bit among them, and data shorter than the header states. `IMAGE.REP` files and the `.sch` headers of `.src` files are not read. GTOPO30 and SRTM30 `.dem` files with a `.hdr` open too, but that extension is not claimed.
- **FreeSurfer MGH / MGZ** — unsigned bytes and words, signed words, whole and floating-point numbers of 32 bits; voxels, voxel-to-RAS matrix and scan parameters of FreeSurfer's own volumes and of volumes written here equal what nibabel 5.5.0 reads. Tensors and complex numbers, which nibabel does not read, follow FreeSurfer's description and were checked with made-up volumes only. Every slice of every frame is an image. Bytes and unsigned words keep their value as grey samples, and so do other whole numbers where the volume lies between 0 and 65535; anything else is spread between the lowest and highest number of the volume over 16 bits, and that range travels as `MGH.` text entries, from which the writer restores the numbers. Tags are kept byte for byte; commands, transform path, phase-encoding direction, field strength and colour table can be asked for, but labels are not drawn in their colours, and the tags of warps that state no length are kept unread. Without a geometry a volume is taken for coronal as FreeSurfer does, where nibabel turns it the other way round. A picture becomes a single slice in grey; the types that FreeSurfer numbers but does not read (long, bitmap, double complex, RGB) are refused.
- **GIMP brush pipe** — every brush of the 26 pipes GIMP comes with, of 14 other real ones, of files GIMP exports and of files written here is the picture GIMP 3.2.8 opens, and a pipe read and written again is the same file. A mask is shown as GIMP shows it, paint black on white, so its bytes come out inverted; a single `.gbr` brush is shown as its stored bytes instead. Brushes may differ in size and kind; without a parameter line they take turns. Name, spacing and parameters go along as `gimp-brush-pipe-*` text entries, the names GIMP uses, and the writer restores them. Grey pictures are written as masks, all others as RGBA in 8 bits. CinePaint's 16-bit masks are shown in 8 bits, as GIMP does, and kept whole from pipe to pipe. A `.gih` of two text lines is told from a Giga Paint screen by its content. Bytes behind the stated number of brushes are left out, as GIMP does. Refused by name, as GIMP refuses them: brushes of three bytes a pixel, sides above 10000 pixels, and files cut off within a brush.
- **Adobe Photoshop brush** — each of the 262 sampled tips in 17 real files (versions 1, 2, 6.1, 6.2 and 10.2) equals what both GIMP 3.2.8 and ag-psd read. Written again, the sets are the same files but for zeros at the end; only tips that Photoshop packed in tiles, as it does with large ones, are packed anew. Paint is shown black on white. Brushes that Photoshop computes from numbers are kept in versions 1 and 2, but there is no picture of them, and a file with nothing else is refused. The settings, textures and folders of version 6 and up are kept and not interpreted, so the names of those brushes are not shown. 16-bit samples count to 32768, or to 65535 where one goes beyond that, as ag-psd has it; those, tips of one bit and versions 7 and 9 were checked with made-up files only. Pictures are written as version 2 in 8 bits of grey, with `photoshop-brush-name` and `photoshop-brush-spacing` from the text entries: later versions need settings that Adobe never described.
- **CLIP STUDIO PAINT** — `Flatten` gives the picture the application itself keeps: the same or at most 1 level beside it in five documents. In a sixth with 130 layers, every blend mode and every correction, 2.4 % of the pixels differ by more than 2 levels, along borders and in gradients that lie up to one pixel elsewhere. In a seventh the application keeps only a smaller copy, which it makes in its own way, so that 3 % differ by more than 3. Written documents have one layer; SQLite and clipparse read them, but CLIP STUDIO PAINT itself has opened none.
- **Procreate** — the picture shown is the one Procreate saved with its document. Laying the layers of five real documents over each other gives the same one: at most 6 of up to 4 million dots differ by more than 2, all of them ties between two colours. No sample is mirrored, stands upright or on its head, or has a group that is not opaque, so those follow Silicate alone. Written documents have one layer; their parts were checked with plistlib, liblzo2 and Pillow, but Procreate itself has opened none.
- **PaintTool SAI** — version 1 keeps no finished picture, only its layers. Those of five real drawings laid over each other differ by at most 9 of 255 from what the application exported, in the one with 65 layers; the others by at most 7. A visible layer of strokes, with a mask, a paper texture, a fringe or the mode Binary Color cannot be drawn, no sample has one: such a document is refused with the name of the layer, and `Flatten` draws the others. All but the header, the times and the tables of 7 real documents come out the same when they are put together anew, as do 409,272 packed tile planes. For version 2 the finished picture and all pixel layers of three real documents, unpacked and packed anew, are the same bytes; no sample has a clear canvas, whose colours are taken as not premultiplied as in every other program. Colours come back exactly in version 2, and in version 1 where the opacity is 5 of 255 or more. PaintTool SAI itself has opened no written file.
- **Classic Mac OS resources** — 44 real files hold 4106 pictures that can be shown, and each of the 2818 icons, cursors and colour patterns that rsrcdump or deark draws is the same there. Written again, every resource keeps its bytes, number, name and attributes. Pictures without a type of their own become `cicn` (up to 256 colours and a mask) or `PICT` (more colours, nothing transparent). A `PICT` that draws text or shapes is kept but not shown, and so are resources that are packed for the System and `ppat`s of one colour; `.r` is source text for Rez and is not claimed.
- **Yanagisawa PIC** — the 23 pictures of the dexvert corpus (X68000 in 4, 8 and 15 bits, MSX, PC-88VA with and without pairs, FM Towns, generic) show what RECOIL 7.0.1 does, colour for colour, also after being written again; so do made-up ones of every kind it reads. The others (PC-88VA in 8 and 12 bits, FM Towns mode 5, Macintosh, generic palettes, 12, 15, 16 and 24 bits) were checked with made-up files against wuimg and xv, no real one was found. RECOIL takes the palette of a generic picture for one of the X68000; here it is read as the author describes it. White of 15-bit pictures of the X68000 and FM Towns is 251, because the sixth bit their colours share is not stored. Pixels are not stretched: `PixelAspectRatio` tells how wide they were, about 4:3 on the X68000 above 16 colours. A picture becomes one for the X68000, the kind every reader opens, in the closest of its 65536 colours and in 4, 8, 15 or 16 bits, whichever holds them; every other kind, 24 bits without any loss among them, can be asked for by `FromRawImage(image, model, depth, mode)`. The comment is taken for Shift JIS. Refused by name: 32 bits, whose colours the author left open, and pictures above 67 million pixels.
- **netCDF classic** — CDF-1, CDF-2 and CDF-5, fixed and record variables, all eleven types and any attribute; every value and attribute of 83 files from GDAL's and Unidata's test suites, of files the netCDF library 4.10.1 writes and of files written here equals what that library reads, and every raster, marker and geotransform of the CDF-1 and CDF-2 ones equals what GDAL 3.12.2 makes of them (it reads no CDF-5). netCDF-4 (many `.nc`) is HDF5 and read as such. The first stored row is the lowest unless the coordinates say otherwise, as GDAL has it; where the longitudes run along the rows the raster is shown as it is stored. As a picture, bytes and shorts without a sign keep their value, other whole numbers from 0 to 65535 keep theirs, and anything else is spread between the smallest and largest value of the variable over 16 bits; name, type, marker, scale, place and that range travel as `netCDF.` text entries, from which the writer restores the variable. Three bands of bytes or shorts without a sign along a dimension called `band`, `rgb` or the like are one colour picture. A coordinate system is handed out as text where the file has it as `spatial_ref` or `crs_wkt`; one described only by CF grid-mapping attributes stays attributes. Longitudes and latitudes given for each pixel are read as variables and not applied, and the grids of GMT before version 4, a single dimension with the size in a variable, are read but not shown.
- **HDF5** — superblocks 0 to 3 with any user block, object headers 1 and 2, old and new groups, shared messages, compact, contiguous and chunked values with every kind of index; every attribute and dataset of 500 files from the test suites of the HDF5 library, GDAL and PureHDF and of files made with every filter and index equals what libhdf5 reads, and the same files written again still do. Rasters, markers and geotransforms equal what GDAL 3.12.2 makes of them: for netCDF-4 by the rules of netCDF, for HDF-EOS5 by the dimensions and corners its text gives, else with the last two dimensions as rows and columns. Beyond GDAL, bytes or words in rows, columns and three or four channels are one colour picture, members of compounds and both parts of complex numbers are rasters of their own, and every dimension above the second makes bands. Values are shown as those of netCDF are, and travel as `HDF5.` text entries. A picture becomes an image of the specification: indexed with its palette, grey or RGB, in chunks with Shuffle and Deflate unless it is small. Opacity, for which the specification has nothing, is a dataset of its own that an attribute `ALPHA` refers to; other readers show the picture without it. A file written again keeps links, attributes, references, types, comments and the user block, but whatever was compressed becomes Shuffle and Deflate, and types that several datasets share are written into each. Refused by name: values in other files, virtual datasets, filters that are plugins (Blosc, LZ4, Zstandard, ZFP and others), palettes of ranges, and colour models other than RGB and CMY; on writing also attributes above 64 KB, the references of HDF5 1.12 and links of an application's own kind. A dataset that needs far more room than its stored bytes can fill is refused. Projections of HDF-EOS5 are given as the file states them, not as WKT, and the longitudes and latitudes of a swath are rasters and not applied.
- **GRIB** — every value of 755 fields from the samples of ecCodes and the tests of GDAL, in both editions and all the packings above, equals what ecCodes 2.50.2 reads; the pictures, geotransforms and coordinate systems equal what GDAL 3.12.2 makes of them as far as it reads them, for it does not unpack the second-order packing of GRIB 1. A file read and written again is the same file. Each field on a grid with rows and columns is a picture, the northernmost row at the top. Numbers packed as whole ones from 0 to 65535 keep their value; any others are spread between the lowest and highest of the field over 16 bits, and points without a number are transparent. The rows of a reduced grid are stretched to the longest by the nearest point; `ReadValues` gives the numbers as they are stored. Parameter, centre, time, level, place, packing and range travel as `GRIB.` text entries, from which the writer restores the edition, the sections and the numbers. Any other picture becomes GRIB 2 around latitude and longitude 0: grey is one field, colours are one for each, 8 and 16 bits stay whole numbers, and floating-point samples stay as they are. Fully transparent pixels of a grey picture become points without a number, others opaque. Written are simple, JPEG 2000, PNG and IEEE packing in GRIB 2 and simple packing in GRIB 1. Refused by name: spherical harmonics, unstructured grids, a matrix at every point, and grids and bitmaps a message only names by their number.
- **MINC** — MINC 1 and MINC 2, also under gzip; every real value and the voxel-to-world matrix of files from nibabel's and libminc's tests, of files minc-tools 2.3 writes, of scans of whole heads and of files written here equal what nibabel 5.5.0 and libminc's `minctoraw` read, as far as each opens them, and the same files written again still do. Complex numbers, records, labels and the smaller images of MINC 2, which neither shows, equal what h5py reads by the rules of libminc. The last two dimensions are the rows and columns, in the order of the file, so that `yspace`, which grows to the front, has the back of the head at the top; all others count the pictures, and the smaller images follow the volume. Whole numbers that use all of 8 or 16 bits on one scale are shown as stored, and so are those that stand for themselves and lie between 0 and 65535; anything else is spread between the lowest and highest real value of the volume over 16 bits. Vectors of three parts are red, green and blue, those of other lengths a picture for each part; of complex numbers the magnitude is shown. Voxels outside the valid range hold nothing and are transparent. Version, real values, order, start, step and direction travel as `MINC.` text entries, from which the writer restores them. A picture becomes a volume of one slice, MINC 1 unless it is called `.mnc2` or came from MINC 2; pixels that are all transparent become voxels outside the valid range, others opaque. A file read and written again keeps everything else in it, patient, study, scan and history too, as netCDF and HDF5 do. Labels keep their names and are drawn as their numbers. Refused by name: characters as voxels, records of different types, vectors of records, and lowest and highest values that differ along different dimensions.
- **NASA PDS4** — every element, special constant, scaling and geotransform of products of the InSight, DART and MAVEN missions, of those from the tests of GDAL and pds4_tools, of products GDAL writes and of products written here equals what GDAL 3.12.2 reads, and the elements of those with four axes or a bit mask, which GDAL does not read or heed, equal what pds4_tools 1.4 reads; a product read and written again is the same files. Labels written of a picture alone validate against NASA's schemas of version 1.24. A product is opened by its label; the `.img` or `.dat` beside it is not taken for one. Only files beside the label are read. What is in a file that is not there is passed over and named, since archives offer browse pictures apart, unless nothing is left; files cut off are refused, and so are strings of bits, pictures in PDF, and labels with nothing but tables or texts. Every band of every array is a picture: three bands of an image are its colours, and three of many that the label names as such come first. Of an animated GIF or a TIFF with several pages the first picture is shown. Unscaled bytes keep their value, other whole values from 0 to 65535 are grey of 16 bits, and anything else is spread between the lowest and highest of the picture; of complex numbers the absolute value is shown. Elements without data are transparent, saturated ones black or white. Type, scaling, missing constant, unit, range and the whole label travel as `PDS4.` text entries, from which the writer restores elements and description. The label it writes describes one array; tables, other arrays, statistics and constants other than the missing one are left out of it. Partly transparent pixels are written opaque, and complex numbers are not written. The map is given as a geotransform and in the label, not as WKT.
- **USGS ISIS3 cube** — every sample, special pixel, base, multiplier and geotransform of 116 cubes from ISIS's own tests, of GDAL's test files, of files GDAL writes and of files written here equals what GDAL 3.12.2 reads, and a cube read and written again is the same file. Whole numbers of 32 bits and fractions of 64, which GDAL does not read, follow ISIS's own code and were checked with made-up cubes only. A label may put its samples into a file beside it, raw or a GeoTIFF; one that leads out of its folder is refused, and so are cubes that use the samples of another (`^DnFile`) and cubes cut off. Tables, history and original label are kept byte for byte as long as a cube is not turned into a picture, but are not interpreted; files other than the samples that a detached label names are not copied. The map is given as its label states it and as a geotransform, not as WKT. As a picture, three bands are colours and any other number is a picture each; whole values (sample times multiplier plus base) from 0 to 65535 are kept, and anything else is spread between the lowest and highest over 16 bits. Samples without data are transparent, saturated ones black or white. Map, band description of a whole cube, type, base, multiplier and range travel as `ISIS.` text entries, from which the writer restores the samples. It stores a picture as a type in which no pixel is a special one, so a picture of bytes with black or white in it becomes signed words. Partly transparent pixels are written opaque. ISIS2 cubes are not read by this format.
- **SRTM HGT** — tiles of 1201x1201, 1801x3601, 3601x3601 and 7201x7201 whole heights, and 3601x3601 heights with fractions or bytes, which only the size of the file tells apart; each post of whole tiles from AWS Terrain Tiles and Viewfinder Panoramas and of tiles written here equals what GDAL 3.12.2 decodes, and so does the place its name states. As a picture, whole heights from 0 to 32767 keep their value as grey samples, and others are spread between the lowest and highest over 16 bits; that range and the tile's name travel as `HGT.` text entries, from which the writer restores whole heights exactly. Posts without data are transparent. The writer takes sample type and archive from the extension and the place from the file's name; colours become grey, partly transparent pixels opaque, and 16-bit pictures with samples above 32767 are written with 8 bits. Bytes alone are taken for a tile only when their number is one's and all of them are heights found on Earth. Refused by name: any other size, and an archive with several tiles. NASADEM's `.err`, `.num` and `.img` and unpacked `.raw` masks have the same layout and are read by `SrtmHgtReader`, but these extensions are not claimed, as other files go by them.
- **EMF and EMF+** — all 58 metafiles taken from LibreOffice's tests are played, and the tests hold 24 of them and two made-up ones to what LibreOffice 26.8.3 or Wine 11.23 draws. Text is set in the bundled Liberation faces whatever font is named, without Arabic letters, joined scripts or right-to-left order. Picture effects and flood fills are refused by name, and a metafile inside another counts as 8 deep at most. What is written is a picture, never a drawing; LibreOffice shows each written file pixel for pixel. Compressed ones (`.emz`) are [#909](https://github.com/Hawkynt/PNGCrushCS/issues/909).
- **OpenDocument Drawing** — the tests hold 24 drawings, eleven of LibreOffice's own among them, to what LibreOffice 26.8.3 draws; a drawing of StarOffice is only known from one made by hand, which LibreOffice opens. Text is set in the bundled Liberation faces whatever font is named. Not drawn, and named by `NotDrawn`: scenes in three dimensions, the depth of extruded shapes, the bends of lettering, text that follows an outline, form controls, embedded programs, and pictures of a kind that is not read, such as StarView metafiles. Where nothing of the first page can be drawn, its small preview is shown enlarged. Drawings with a password are refused by name. A page that is one picture gives that picture back pixel for pixel.
- **Lottie** — 849 frames of 283 animations from the collections of lottie-spec, ThorVG, rlottie and dotlottie-rs were compared with what lottie-web 5.13.0 shows in Chromium: in half of them at most 0.13 % of the painted dots differ clearly. The largest differences were looked at one by one; they come from stand-in fonts, thin lines that are smoothed in another way, masks that lottie-web simplifies, a colour profile that is not applied, and files lottie-web does not get through. Expressions are not run, the values stored beside them are used. That, other merge modes, twists, layer styles, cameras and other effects are named by `NotDrawn`. lottie-web and LottieFiles' own player show written files as they are read here. No address in a file is ever followed.
- **JPEG XS** — picture files of the TDC profiles are refused, for their pictures are differences to the one before (`JpegXsSequence` decodes films of them); so are 2 or 5 to 8 components and sub-sampling other than 4:2:2 and 4:2:0. A bare codestream does not say whether its components are RGB or YCbCr: 4:4:4 without the colour transform is taken for YCbCr. There is no writer: coding is covered by patents of a licensing pool.
- **X-Face** — 214 of 218 portraits from mailing lists of 2002 to 2005 are read as `uncompface` reads them and written again byte for byte; the other 4 were damaged by the programs that sent them, and are refused. Pictures of any size but 48x48 are refused, and grey becomes black or white. The PNG picture of the field `Face:` is not read.
- **Microsoft Visio** — 84 drawings from the tests of libvisio, LibreOffice, Tika and POI and from elsewhere were laid beside what LibreOffice 26.8.3 or libvisio draws, page by page; the tests hold a good part of them to it. Page counts, names and sizes are those libvisio reads. Files older than Visio 5 are not read. Written files are opened by both programs; Visio itself has opened none, and binary files are not written for that reason. Text is set in the bundled Liberation faces whatever font is named. Not drawn, and named by `NotDrawn`: embedded objects and metafiles of kinds that are not read, line patterns and fills a document defines itself, glow, bevel and other effects of Visio 2013.
- **Artworx, iCE Draw, Binary Text** — 41 of 42 screens from art packs of 1994 to 2014 are drawn as FFmpeg 9.1 or ansilove 4.2.3 draws them, but for what those are known to read otherwise (see the SPEC.md files); the last is no text screen in spite of its record, and is refused. Fonts SAUCE names other than those of the IBM VGA and EGA in code page 437 are refused by name, blinking letters stand still. A cell holds two colours and a file 256 characters, so a photograph loses much. Without SAUCE nothing marks a `.bin` file as text, so it has to look like it to be read.
- **PCBoard, TUNDRA Draw** — 22 real files are drawn as ansilove 4.2.3 draws them with the same font, but for what it is known to read otherwise: it leaves out the `@` of e-mail addresses and of codes about the caller, and the last row of a `.tnd` file that moves the cursor (see the SPEC.md files). `@POS:n@` and `@CLREOL@`, which no real file here has, go by the manual of PCBoard 15.0. Written files have a SAUCE record with their width.
- **TheDraw fonts** — 1199 files with more than 3700 fonts are read and written again without a changed byte, and every sheet comes back from its own picture without a changed pixel. 8902 of 9096 letters are in the previews Roy/SAC publishes exactly as drawn here (see SPEC.md for the rest). Outlines are drawn in the characters the editor shows, blinking letters stand still. No other program has opened a written file. A written letter has at most 30x12 characters.
- **FIGlet and TOIlet fonts** — of 455 real fonts all but 4 of 131724 letters are what FIGlet 2.2.5 prints (see SPEC.md for the 4), and both programs print the fonts written here as they are drawn. Letters are not pushed together. Characters unscii-16 lacks are drawn as the plain one they derive from or as an empty box. A written font has 102 letters of at most 80x50 characters; colours make it one only TOIlet reads.
- **ImageMagick pixel enumeration** — 4096 colours in each of 39 colour spaces are converted to within 1 of 65535 of what ImageMagick 7.1.2 makes of them, and 140 real files of versions 6 and 7 are read. Files are written as ImageMagick writes them, byte for byte. `rgb` in a header of four fields is taken for sRGB, as the versions meant it that wrote most of them; ImageMagick 7 takes it for linear light. A file that ends before its last pixel is refused, unless its pixels leave gaps.
- **TeX fonts** — 99 GF fonts are written again byte for byte as Metafont wrote them, and packed byte for byte as `gftopk` packs them; 161 PK fonts hold the glyphs `pktogf` unpacks from them, and TeX Live's tools read the fonts written here. Glyphs stand in stored order, not at the place of their code. Colours and greys of a picture become black and white.
- **GNU Unifont HEX** — the seven builds of Unifont 18.0.02, up to 133890 glyphs in a file, hold the glyphs monobit reads from them and are written again byte for byte. Intel HEX files have the same extension and are not taken for fonts. Only pictures that are 128, 256, 384 or 512 pixels wide and a multiple of 16 high, or a single row of up to 16 glyphs, can be written.
- **GRUB fonts** — 14 fonts of `grub-mkfont` hold the glyphs monobit reads from them and are written again byte for byte; Deark reads what is written here. Compressed glyphs, which the format names but never defined, are refused.
- **DOS code page fonts** — the 574 fonts of 43 files, from DOS 4.00 to Windows NT, DR DOS, FreeDOS and the Linux console, hold the glyphs monobit reads from them; monobit and Deark read what is written here. A `.cpx` file is written again as a plain `.cpi` file. Files with fonts for printers only are refused. A picture is written as a font for code page 437; one that is not 128 pixels wide is scaled.
- **Amiga bitmap fonts** — 1525 real size files, 88 of them colour fonts, hold the pixels monobit reads from them, and monobit reads the same from what is written here. A contents file (`.font`) has no glyphs of its own: it has to be opened by its path, and sizes that are not there are left out. Outline fonts are refused. Colours have 4 bits a channel, as on the Amiga, and a picture has to be no wider than 65535 pixels.
- **Write coverage** — Read support does not imply authoring support. Use the exhaustive matrix above or filter `FormatRegistry.AllFormats` by `SupportsWrite` for the exact current set of formats that can encode an arbitrary `RawImage`.
- **PDF** — pages are rendered: the full document layer (xref streams, object streams, incremental updates, damaged-file recovery, the standard security handler with RC4 and AES-128/256 under the empty user password), the content-stream interpreter with every path, clipping, colour-space and image operator, ICCBased colour evaluated through the embedded profile under every rendering intent (converted from Little CMS, matching poppler patch for patch), PDF functions 0/2/3/4, shading types 1–7 and tiling patterns, text in embedded TrueType, CFF (Type 2 and Type 1 charstrings) and Type 1 fonts, composite fonts through all 138 of Adobe's predefined CMaps and Type 3 fonts, non-embedded standard fonts drawn with bundled Liberation faces and Symbol/ZapfDingbats with a Noto-based substitute (SIL OFL 1.1), JPX images with every component and `/SMaskInData`, transparency groups, soft masks and every blend mode, and overprint as an opt-in `PdfRenderOptions.SimulateOverprint`. Measured against poppler's `pdftoppm` on 103 pages of pdf.js's test corpus, 90 match within the stated bounds and none is refused; each of the other 13 was checked against Ghostscript as a second oracle and is a case where poppler departs from the specification (knockout groups, a zero-width function domain, a real-valued `mod`, mismatched or subsampled JPX components) or enlarges a full-page CCITT/JBIG2 scan by a pixel. Non-embedded CJK CID fonts of the Adobe-Japan1, -GB1, -CNS1 and -Korea1 collections are drawn with an installed font that covers the collection, searched in the platform font folders (`PdfRenderOptions.UseSystemFonts`, `FontDirectories`), and match poppler given the same fonts. Not implemented, and reported by name in the rendering's `Omissions`: non-embedded CID fonts of other collections (Adobe-Identity, Adobe-KR), or any when no installed font covers them; ICC profiles that carry only floating-point (D2Bx) tags, device-link and abstract profiles fall back to their /Alternate. A file needing a real password is refused.
- **PE** — image extraction only; PE writing is out of scope.
- **PE Authenticode** — editing any resource in a signed executable **removes its signature**, and the certificate table is dropped deliberately rather than carried through. The Authenticode digest covers the whole file apart from the checksum field, the security data directory and the certificate table itself, so there is no resource edit that leaves the signature valid — overwriting a leaf in place moves nothing and invalidates it just as surely as growing the section does. Of the three available behaviours, keeping the certificate is the only harmful one: the result would still advertise a signature, would no longer verify, and would be returned as a success, so anything reading a present certificate as "signed" is misled by a file this library produced. What comes back instead is an honestly unsigned binary, with the security directory zeroed and the table cut off the end. Where foreign data has been appended behind the certificate the directory is still cleared but the file is not truncated, because those bytes are not this editor's to delete. Re-sign the result if it has to stay signed.
- **Bundle size** — `~4.9 MB`, four assemblies. There is no way to take only the formats you need; if that matters, per-format NuGet packages may be published in future.
- **TFM** — targets `net8.0`. Older runtimes are not supported.
- Coverage breadth is larger than conformance depth. Some historical formats have scarce or no public samples; registry presence is not a promise that every obscure producer variant has been verified.
- **Not implemented yet** — every image and video format known to be missing, and every registered format whose reader refuses part of what the format defines, has one issue each, grouped by category in [`docs/MISSING-FORMATS.md`](https://github.com/Hawkynt/PNGCrushCS/blob/main/docs/MISSING-FORMATS.md).
- **Investigated and not implemented** — a format chased and left unread is recorded rather than passed over in silence. Where each one stopped, and what would change the answer, is in [`format-investigations.md`](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/format-investigations.md).
- The JPEG XL pixel path is measured against libjxl on 104 files plus the fixtures, not against every `.jxl` that exists. Do not treat its internal round-trip as proof of arbitrary `.jxl` compatibility.

## 📚 References

The format-specific links in [Extended format-family reference](#-extended-format-family-reference) are the detailed bibliography. This table records external material that materially shaped implementation, cross-checking, or conformance work: normative specifications and manuals, foreign source code used as implementation references or provenance, third-party encoders/decoders used as behavioural oracles, and catalogues/corpora used to find coverage gaps. An **oracle** is evidence against an external implementation, not a claim that every tool listed is independent — broad tools can share the same underlying codec libraries. Where this repository carries explicit third-party licence notices, [`THIRD_PARTY_NOTICES.md`](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/THIRD_PARTY_NOTICES.md) is authoritative for those licence terms; this table is technical provenance, not a licensing inventory.

| Reference | Kind | Used for |
| --- | --- | --- |
| [RFC 6386 — VP8 Data Format and Decoding Guide](https://www.rfc-editor.org/rfc/rfc6386) | Specification | VP8 bitstream syntax and boolean arithmetic coding. |
| [Go `x/image/vp8`](https://pkg.go.dev/golang.org/x/image/vp8) | Foreign source code | Source lineage for the managed VP8 lossy decoder. |
| [libwebp](https://github.com/webmproject/libwebp) | Foreign source code + oracle | WebP animation-compositor behaviour and `dwebp` pixel parity, including fancy chroma upsampling. |
| [AV1 Bitstream & Decoding Process Specification](https://aomediacodec.github.io/av1-spec/) | Specification | AV1 syntax, transforms, prediction, entropy contexts and in-loop filters. |
| [libaom](https://aomedia.googlesource.com/aom/) | Foreign source code + oracle | AV1 normative tables/algorithms and `libaom`-produced AVIF conformance corpus. |
| [rav1e](https://github.com/xiph/rav1e) | Foreign source code | AV1 range-encoder storage/carry logic used by the managed writer; see third-party notices. |
| [dav1d](https://code.videolan.org/videolan/dav1d) | Oracle | Sample-for-sample AV1 decode parity. |
| [libavif (`avifenc` / `avifdec`)](https://github.com/AOMediaCodec/libavif) | Oracle | Independent AVIF generation/acceptance and alpha-plane checks. |
| [SVT-AV1](https://gitlab.com/AOMediaCodec/SVT-AV1) | Oracle / corpus producer | Additional independently encoded AV1 bitstreams in the AVIF corpus. |
| [ITU-T T.800 / JPEG 2000 Part 1](https://www.itu.int/rec/T-REC-T.800) | Specification | JPEG 2000 codestream syntax and baseline coding rules. |
| [OpenJPEG](https://github.com/uclouvain/openjpeg) | Oracle | `opj_compress` / `opj_decompress` interoperability and pixel comparisons for JPEG 2000. |
| [GDAL MrSID tests (`autotest/gdrivers/mrsid.py`)](https://github.com/OSGeo/gdal/blob/master/autotest/gdrivers/mrsid.py) | Captured oracle + corpus | The two MrSID fixtures and the size, geotransform, coordinate system and statistics GDAL asserts for them when linked against the vendor's Decode SDK, and the `GDALChecksumImage` values its history asserted until 2007 (54132, 12816 and 26456). |
| [NC OneMap orthoimagery tiles](https://www.nconemap.gov/pages/imagery) | Captured oracle | North Carolina's 1995–2009 MrSID tiles and the JPEG-compressed COGs GDAL made from them with the vendor's SDK; the lossy MG3 reconstruction rule was recovered from them, and the hashes of three decodes that reproduce their COGs' JPEG coefficients exactly are held by an explicit test. |
| [Indiana IGIO orthophoto tiles (`gisimageryingov`)](https://registry.opendata.aws/in-imagery/) | Captured oracle | Five-band MG4 tiles (colour transform, near infrared, alpha) with the uncompressed GeoTIFFs they were encoded from: every kept bit matches its source. |
| [New Jersey OGIS orthophoto tiles (`njogis-imagery`)](https://njgin.nj.gov/njgin/edata/imagery/) | Captured oracle | 16-bit MG4 and 8-bit MG3 tiles with the 16-bit GeoTIFFs they were encoded from: every kept bit of the 16-bit MG4 files matches its source. |
| [JPEG XL / ISO/IEC 18181](https://jpeg.org/jpegxl/) | Specification / documentation | JPEG XL codestream, metadata, modular and VarDCT semantics. |
| [JPEG XS / ISO/IEC 21122](https://jpeg.org/jpegxs/) | Specification / documentation + oracle | Conformance streams (part 4) and the reference software (part 5). |
| [SVT-JPEG-XS](https://github.com/OpenVisualCloud/SVT-JPEG-XS) | Foreign source code + oracle | The JPEG XS decoder is converted from it (BSD-2-Clause-Patent). |
| [oxideav-jpegxs](https://github.com/OxideAV/oxideav-jpegxs) | Foreign source code | Boxes and packet order of JPEG XS (MIT). |
| [libjxl (`cjxl` / `djxl`)](https://github.com/libjxl/libjxl) | Foreign source code + oracle | Fast-lossless encoder provenance, decoder behaviour and extensive JPEG XL pixel parity. |
| [zune-jpegxl](https://github.com/etemesi254/zune-image/tree/dev/crates/zune-jpegxl) | Foreign source-code cross-check | Independent cross-check of the JPEG XL fast-lossless adaptation. |
| [ITU-T T.832 — JPEG XR](https://www.itu.int/rec/T-REC-T.832) | Specification | JPEG XR / HD Photo core coding rules. |
| [SharpAstro/Codecs](https://github.com/SharpAstro/Codecs) | Foreign source code | Vendored managed JPEG XR T.832 core; exact provenance is recorded in third-party notices. |
| [JXRLib](https://github.com/4creators/jxrlib) | Foreign source code + oracle | The JPEG XR decoder is converted from it (BSD-2-Clause); its encoder and decoder, driven through the glue API, wrote and decoded the conformance corpus. |
| [Microsoft Windows Imaging Component (WIC)](https://learn.microsoft.com/windows/win32/wic/-wic-about-windows-imaging-codec) | Documentation + oracle | JPEG XR container/pixel-format GUID behaviour and Windows interoperability. |
| [libheif](https://github.com/strukturag/libheif) | Oracle | HEIF/HEIC and AVCI decoding, colour handling, container interpretation and writer acceptance. |
| [libde265 (`dec265`)](https://github.com/strukturag/libde265) | Oracle | Independent HEVC decode acceptance for HEIF writer output. |
| [x264](https://code.videolan.org/videolan/x264) / [x265](https://bitbucket.org/multicoreware/x265_git/) | Corpus producers | Intra H.264/HEVC streams used to exercise AVCI and HEIF container paths. |
| [FFmpeg](https://ffmpeg.org/) | Oracle | HEVC, JPEG 2000, AVIF and broad cross-format decode comparisons. |
| [DjVuLibre](https://djvu.sourceforge.net/) | Foreign source-code provenance / reference implementation | ZP coder/decoder behaviour and probability-table provenance for DjVu. |
| [RECOIL](https://recoil.sourceforge.net/) | Reference implementation + oracle | Pixel-exact validation and writer acceptance for many retro-computing formats where it is the only complete external decoder. |
| [ImageMagick](https://imagemagick.org/formats/) | Oracle + format catalogue | Broad writer-generated corpus, pixel comparisons, acceptance checks and format-gap discovery. |
| [XnView / NConvert](https://www.xnview.com/en/image-formats/) | Oracle + format catalogue | Broad format coverage comparison and external writer/read acceptance. |
| [IrfanView](https://www.irfanview.info/main_formats.htm) | Oracle + format catalogue | Broad format coverage comparison and writer/read acceptance. |
| [libbpg (`bpgdec`)](https://bellard.org/bpg/) | Reference implementation + oracle | BPG container and HEVC-in-BPG syntax, and the decoder that judges what the BPG writer produces. |
| [Ghostscript](https://www.ghostscript.com/) | Oracle | Rendering the PostScript family — PDF, EPS, PostScript and Illustrator — to check that a written file draws what it claims. |
| [pyembroidery](https://github.com/EmbroidePy/pyembroidery) | Foreign source code + oracle | Independent PES stitch and thread reading for the embroidery digitiser; converted for the DST reader and writer (`DstReader.py`, `DstWriter.py`, `interpolate_trims`) and their oracle. |
| [LibreOffice](https://www.libreoffice.org/) | Oracle | Opening written OOXML packages under the application their content type claims, and rendering them to PDF for comparison. |
| [libcdr](https://github.com/LibreOffice/libcdr) | Documentation + behavioural oracle | CorelDRAW version and `DISP` preview semantics. |
| [olefile](https://github.com/decalage2/olefile) | Oracle | Compound-document structure for the legacy `.ppt` writer. |
| [FreeType](https://freetype.org/) and [Pillow](https://github.com/python-pillow/Pillow) | Foreign source code + oracle | What BDF readers accept beyond the specification; bitmaps and positions of the glyphs of 136 fonts. FreeType also for the glyphs of 416 PCF fonts, and for the libraries and glyphs of Windows fonts Also every outline of 67 Type 1 fonts. |
| [mkwinfont](https://www.chiark.greenend.org.uk/~sgtatham/fonts/) | Foreign source code | The 16-bit library the Windows font writer builds. |
| [bdftopcf](https://gitlab.freedesktop.org/xorg/app/bdftopcf) and [libXfont](https://gitlab.freedesktop.org/xorg/lib/libxfont) | Foreign source code + oracle | Tables and layouts of PCF fonts; the files the PCF writer has to reproduce byte for byte. |
| [fontTools](https://github.com/fonttools/fonttools) | Oracle | TrueType table parsing and glyph geometry for the font writer; the OpenType/CFF outlines and glyph sheets the CFF and CFF2 reader and writer are held to; the tables of font collections and WOFF files; the glyph sheets of Type 1 fonts. |
| [google/woff2](https://github.com/google/woff2) | Source, oracle | The WOFF2 table transforms are converted from it (MIT); what it unpacks is what the WOFF2 reader and writer are held to. |
| [ExifTool](https://exiftool.org/) | Documentation + oracle | CR3/Canon box layout cross-checks and byte-exact preview/thumbnail extraction. |
| [Tom's Editor supported formats](https://tomseditor.com/blog/supported-formats) | Format catalogue / oracle | Coverage-gap checks and spot conversions for obscure formats. |
| [Telparia file-format samples](https://telparia.com/fileFormatSamples/image) | External corpus | Additional real-world samples used by parity tooling. |
| [Microsoft OpenType specification](https://learn.microsoft.com/typography/opentype/spec/) | Specification | TrueType/sfnt table and glyph parsing; the CFF2 table, its item variation store and the `blend` and `vsindex` operators. |
| [Adobe Technical Notes #5176 and #5177](https://adobe-type-tools.github.io/font-tech-notes/pdfs/5176.CFF.pdf) | Specification | The Compact Font Format and the Type 2 charstring language, for the OpenType/CFF reader and writer. |
| [Apple TrueType Reference Manual](https://developer.apple.com/fonts/TrueType-Reference-Manual/index.html) | Reference manual | Independent cross-check for TrueType outlines and table semantics. |
| [Autodesk DXF Reference](https://help.autodesk.com/cloudhelp/2025/ENU/AutoCAD-DXF/files/GUID-20172853-157D-4024-8E64-32F3BD64F883.htm) | Reference manual | ASCII DXF file structure, group codes, sections and entity semantics. |

## ❤️ Support

If this project saves you time or money, consider supporting its development:

[![GitHub Sponsors](https://img.shields.io/badge/GitHub-Sponsor-EA4AAA?logo=githubsponsors)](https://github.com/sponsors/Hawkynt)
[![PayPal](https://img.shields.io/badge/PayPal-Donate-00457C)](https://www.paypal.me/hawkynt)

## 📜 License

Licensed under LGPL-3.0-or-later — see the repository [LICENSE](https://github.com/Hawkynt/PNGCrushCS/blob/main/LICENSE).

Several codecs here are managed adaptations of permissively licensed reference code, and the terms those came under travel with them. [THIRD_PARTY_NOTICES.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/THIRD_PARTY_NOTICES.md) names each one, what was taken and under which licence — the AV1 range encoder from rav1e, the JPEG XL fast-lossless encoder from libjxl, and the JPEG XR T.832 core from SharpAstro. Attribution is a licence term, not a courtesy.
