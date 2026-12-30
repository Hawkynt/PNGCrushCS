# Writer gaps in the image and video registries

Compiled registry snapshot at `b2757a66` with Casio BAY encoding enabled.
The probe counted 1016 image readers, 278 video decoder entries and 200
container demuxers. Image and container comparisons use `SupportsWrite`
and `WritableFormats`. The codec comparison also checks tags and mode
constraints where decoder and encoder names differ.

## Image readers without raster writers (15)

| Registry key | Input needed for equivalent writing |
| --- | --- |
| `EmbeddedDibPreview` | The enclosing document and its preview resource |
| `Flir` | Radiometric samples with calibration and capture metadata |
| `FlirFpf` | Radiometric samples and the camera response profile |
| `FotomanPixtura` | Original Kodak RADC capture data and an equivalent RADC encoder |
| `HasselbladFff` | Hasselblad sensor data and calibration |
| `Ipg` | A collection of source tiles and their file types |
| `Lytro` | Light-field planes and capture calibration |
| `MinoltaRd175` | Original three-CCD sensor rows and interpolation metadata |
| `MrSid` | The raster and the applicable MrSID generation |
| `PhaseOne` | Sensor samples, calibration blocks and the IIQ or EIP container layout |
| `QuickTake` | Apple QuickTake sensor data and model-specific coding |
| `SinarSti` | Original CaptureShop exposures and per-shot data |
| `SonyArq` | Four-component Sony pixel-shift samples and capture calibration |
| `Source2Texture` | Source 2 texture resource and its mip levels |
| `TitleMaker` | The title elements, text and associated image assets |

## Video codecs with outstanding encoder gaps

| Decoder | Decoder |
| --- | --- |
| Apple ProRes RAW | Intelligent Games MOV Video |
| Ascon SKS | Interactive Pictures VID |
| Blackmagic RAW codec | Iterated Systems ClearVideo |
| Creative ZEN CMV stacked JPEG | JAM video |
| CUP | Landru FILM (visual preview) |
| CyberFlix DreamFactory STEP | Lord of the Rings AV video |
| Dark Moon UM | Manic Karts AMF Video |
| Data East Sega CD FMV | Microcosm CA2 (scalable RLE) |
| Death Rally HAF | Mobiclip video |
| DPEG | Infinity IMM4 |
| Ecco LMS tiles | Star Control II 3DO TrueMotion |
| EVA animation (T. Yamamoto) | Giga Link Video Codec (GLCC) |
| Gates of Skeldal MGIF | GTE Vantage animation |
| Highlander FMV Video | Infocom/Activision PMV |
| Interspective animation | |

## Demuxers without muxers (38)

The compiled registry has 200 demuxers.

`AlienVirusAni`, `Avx`, `Braw`, `Cfast`, `Cfdf`, `Cfo`, `Clpi`, `CreativeCmv`,
`Dhav`, `DkAnimation`, `Egg`, `Emblaze`, `Eva`, `Gng15`, `GngAni`, `Hvqm`,
`Hxvs`, `Ifv`, `IkarionMvi`, `Imv`, `Ingenient`, `Iv8`, `Ksv`, `Kux`, `Lfd`,
`Lmlm4`, `LuoDat`, `Lvf`, `MagicLanternDiff`, `MgsVp3`, `Mpls`, `MsnwcTcp`, `Mvr`, `Mxg`,
`Rt4`, `Sma`, `Ty`, `Vid1`.

## Authoring specifications for image writer gaps

| Registry key | Independently checked profile | Remaining native evidence |
| --- | --- | --- |
| [QuickTake](../Hawkynt.FileFormats.Images/Formats/QuickTake/SPEC.md) | 100 predictor packing, 150 Kodak RADC, both sizes and native PICT thumbnail and picture framing | Camera-specific exposure fields and fresh-file acceptance by Apple software |
| [FotomanPixtura](../Hawkynt.FileFormats.Images/Formats/FotomanPixtura/SPEC.md) | 768 × 512 mixed-tree Kodak RADC with sensor samples recovered by LibRaw | Original PXN header records, preview and vendor acceptance |
| [SinarSti](../Hawkynt.FileFormats.Images/Formats/SinarSti/SPEC.md) | One and four exposures in either TIFF byte order. LibRaw recovered each plane, the composite and tested metadata | Original multi-shot CaptureShop layouts, including sixteen-shot STI, and other private settings |
| [Flir](../Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md#fff-and-radiometric-jpeg-authoring) | Standalone FFF and multipart radiometric JPEG. Raw and PNG samples in both directory byte orders with exact ExifTool extraction | JPEG-LS and sequence writer oracles, proprietary checksums and editable metadata |
| [FlirFpf](../Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md#fpf-authoring-profile) | Native version 2 temperature export and all four sample types in both byte orders with typed row verification | Native version 1 and big-endian specimens and other producer image types |

## Writer oracle checks

- **Casio BAY.** The writer packs all 21 known native sensor layouts. Repacking
  preserves masked margins and unused bits. LibRaw recovered every sample from
  authored examples in all 21 layouts. Raster export selects the model by its
  active image size.
  [Casio BAY specification](../Hawkynt.FileFormats.Images/Formats/CasioBay/SPEC.md).
- **GTX.** The registry writes RGBA8, and the structured writer preserves
  GX2 texture surfaces and mip data. GTX Extractor 5.4 recovered all pixels
  from a generated RGBA8 file. Nine reference files serialize byte-for-byte.
  Versions 6.0, 6.1 and 7.1 also passed pixel comparisons with GTX Extractor.
  The upstream layout library checked four thick tile modes.
  [GTX specification](../Hawkynt.FileFormats.Images/Formats/Gtx/SPEC.md).
- **Beam/SIFF.** Writes VBV1 version 1 and 2, FCPK and SOUN. The picture encoder
  covers indexed VBV1 and FCP and both RGB555 operand forms. NihAV reads the
  generated VB and FCP pictures. Both original VB clips and the original SON
  sample remux byte for byte.
  [SIFF specification](../Hawkynt.FileFormats.Video/Formats/Siff/FORMAT.md).
- **ILDA.** Raster encoding emits point formats 0, 1, 4 and 5, with a palette
  for indexed output. An independent IDTF parser accepted all four layouts.
  The existing native section muxer retains original point and palette data.
  [ILDA specification](../Hawkynt.FileFormats.Video/ilda-spec.md).
- **NXV.** Video encoding supports the documented 1.0.0 and 3.0.1 RGB565
  modes. Fresh 1.0.0 files with interleave intervals 1, 2 and 4 match
  NXVBuilder byte for byte. The muxer also reconstructs a recording from
  an original header and packet sequence. All 201 pictures in Bear.nxv
  repack exactly. The original converters identify 3.0.2 and 4.0.0.
  Those picture layouts and fresh 3.0.x and 4.0.0 files remain open.
  [NXV specification](../Hawkynt.FileFormats.Video/Formats/Nxv/FORMAT.md).
- **NCER.** The writer builds cell banks in all five mapping modes and writes
  the NCGR and NCLR companions for raster input. Fifteen nitrogfx vectors and
  92 real cell banks serialize byte for byte. NitroPaint renders authored
  4-bit and 8-bit sets to the expected pixels.
  [NCER specification](../Hawkynt.FileFormats.Images/Formats/Nitro2D/SPEC.md).
- **Stargunner.** The writer muxes indexed FLC and RGB555 FLX as PGBP and can pack
  an existing AF12 file byte for byte. Camoto recovered all four original freeware
  cutscenes after repacking. NihAV read newly muxed indexed pictures and FFmpeg
  recovered the authored RGB555 words.
  [PGBP specification](../Hawkynt.FileFormats.Video/game-flic-variants.md#stargunner-packed-flc-pgbp).
- **Source 2 textures.** Valve's Workshop Tools can compile `.vtex` source to
  `.vtex_c` with chosen compression. The compiler provides a path to actual
  engine-compatible output when the source texture and resource settings are
  available. [Source 2 texture authoring guide](https://www.source2.wiki/CommunityGuides/animatedTextures).
- **MrSID.** GeoExpress is the vendor authoring tool for MG4, with a separate
  decoder SDK available for reading files. A licensed writer run is needed to
  generate controlled compression and metadata vectors.
  [GeoExpress getting started](https://www.extensis.com/hubfs/Migration/Extensis-GeoExpress-Getting-Started-EN.pdf?hsLang=en#page=2).
- **ClearVideo.** The public `ClearVideo.zip` contains `clrviddd.dll`, the UCOD
  playback wrapper, and `clrviddc.dll`, its core. The `ucod2` folder also has
  `clrvidcc.dll`, which exposes the `WinDLLSHIM` interface through its open,
  close, chunk and query functions. The archived binaries identify a candidate
  compression path. Generation of original-tool UCOD files still needs to be
  demonstrated. [Vendor files](https://samples.ffmpeg.org/V-codecs/UCOD/official_UCOD/),
  [ucod2 binaries](https://samples.ffmpeg.org/drivers32/UCOD-ClearVideo/ucod2/).
- **IMM4.** Archived Video for Windows and vendor playback packages are
  decoder candidates. An original IMM4 encoder or DVR capture set is still
  needed to establish writer compatibility across modes. [GOM IMM4 driver](https://www.gomlab.com/en/codec-info?bitType=2&codecType=1&id=161&page=4),
  [binary archive](https://samples.ffmpeg.org/drivers32/newcodecpack/).
- **Origin FORM/FLIC.** The muxer writes INTR and ENDG archives with native
  AF11 or AF12 timing and named opaque resources. The complete-object writer
  preserves embedded FLIC framing and alignment bytes. NihAV decodes fresh
  AF11 animations from both form types with the expected pixels.
  [Origin FORM/FLIC specification](../Hawkynt.FileFormats.Video/game-flic-variants.md).

## Existing registrations and missing formats

GPR already registers a reader and writer. The [GPR specification](../Hawkynt.FileFormats.Images/Formats/Gpr/SPEC.md)
records native reader comparisons and GoPro acceptance of managed RGGB and GBRG
files with aligned and padded geometry.
Rawzor has neither registration. See the [RWZ research specification](RAWZOR-SPEC.md).
For formats such as Landru FILM or Embedded DIB Preview, reproducing the preview
and authoring the complete source object require different inputs. Encoders
and muxers should be tested independently before claiming full file creation.
