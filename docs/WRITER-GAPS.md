# Writer gaps in the image and video registries

Snapshot at commit `6e447eafede136655e851a97daf44c2e5c7dc880`. A probe against
the compiled registries counted 987 image readers, 263 video decoders and 189
container demuxers. The sets below compare image `SupportsWrite`, video codec
names in `AllCodecs` and `AllEncoders`, and container names in `AllFormats` and
`WritableFormats`. A registered writer can still lack valid modes or produce
files that an original reader rejects. GPR is one such case.

## Image readers without writers (10)

| Registry key | Input needed for equivalent writing |
| --- | --- |
| `CasioBay` | Casio Bayer samples and camera layout |
| `EmbeddedDibPreview` | The enclosing document and its preview resource |
| `Gtx` | GX2 texture surfaces and mip levels |
| `HasselbladFff` | Hasselblad sensor data and calibration |
| `Ipg` | A collection of source tiles and their file types |
| `Lytro` | Light-field planes and capture calibration |
| `MrSid` | The raster and the applicable MrSID generation |
| `Ncer` | Cell layout and associated tile and palette resources |
| `QuickTake` | Apple QuickTake sensor data and model-specific coding |
| `Source2Texture` | Source 2 texture resource and its mip levels |

## Video decoders without encoders (32)

| Decoder | Decoder |
| --- | --- |
| Apple ProRes RAW | Intelligent Games MOV Video |
| Ascon SKS | Interactive Pictures VID |
| Beam Software VB | Interspective animation |
| Blackmagic RAW codec | Iterated Systems ClearVideo |
| Creative ZEN CMV stacked JPEG | JAM video |
| CUP | Landru FILM (visual preview) |
| CyberFlix DreamFactory STEP | Lord of the Rings AV video |
| Dark Moon UM | Manic Karts AMF Video |
| Data East Sega CD FMV | Microcosm CA2 (scalable RLE) |
| Death Rally HAF | Mobiclip video |
| DPEG | NXV RGB565 |
| Ecco LMS tiles | Star Control II 3DO TrueMotion |
| EVA animation (T. Yamamoto) | Giga Link Video Codec (GLCC) |
| Gates of Skeldal MGIF | GTE Vantage animation |
| Highlander FMV Video | ILDA Image Data Transfer Format |
| Infinity IMM4 | Infocom/Activision PMV |

## Demuxers without muxers (43)

`AlienVirusAni`, `Arriraw`, `Avx`, `Braw`, `Cfast`, `Cfdf`, `Cfo`, `CreativeCmv`,
`Crm`, `Dhav`, `DkAnimation`, `Egg`, `Emblaze`, `Eva`, `Gng15`, `GngAni`, `Hvqm`,
`Hxvs`, `Ifv`, `IkarionMvi`, `Imv`, `Ingenient`, `Iv8`, `Ksv`, `Kux`, `Lfd`,
`Lmlm4`, `LuoDat`, `Lvf`, `MagicLanternDiff`, `MgsVp3`, `MsnwcTcp`, `Mvr`, `Mxg`,
`Nxv`, `OriginFlic`, `R3d`, `Rt4`, `Siff`, `Sma`, `Stargunner`, `Ty`, `Vid1`.

## Writer oracle checks

- **GTX.** AboodXD's GPL-3.0 GTX Extractor 5.4 created five one-surface 17 × 9
  RGBA8 sRGB files and a two-surface UNORM file. Its DDS reader recovered the
  original images pixel-for-pixel in all seven comparisons. The [GTX format
  specification](../Hawkynt.FileFormats.Images/Formats/Gtx/SPEC.md) records the
  tested tile modes and block alignment needed for a future writer.
- **NCER.** NitroPaint's cell editor supports editing and saving Nintendo DS
  cell banks alongside the tile and palette resources. Its mapping-mode and OBJ
  controls can produce vectors for cell placement and hardware sprite size.
  [NitroPaint cell editor](https://github.com/Garhoogin/NitroPaint#cell-editor).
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

## Existing registrations and missing formats

GPR already registers a reader and writer. The [GPR specification](../Hawkynt.FileFormats.Images/Formats/Gpr/SPEC.md)
records native sample comparisons and an external writer acceptance failure.
Rawzor has neither registration. See the [RWZ research specification](RAWZOR-SPEC.md).
For formats such as Landru FILM or Embedded DIB Preview, reproducing the preview
and authoring the complete source object require different inputs. Encoders
and muxers should be tested independently before claiming full file creation.
