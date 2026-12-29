# Writer coverage and specification handoff

The compiled registries at commit `5b8e8751` expose 1,090 image entries, 200
container demuxers, 278 video decoder entries and 248 encoder entries. This
inventory follows the registered formats and the input profiles documented for
those formats. It records gaps in authoring as well as missing writer entries.

## What an implementation handoff covers

A complete profile specifies the following from the reference format and its
available encoder, decoder or original corpus.

| Area | Evidence needed |
| --- | --- |
| Identity | Signatures, versions, tag aliases, revision and device-specific dialects, and what selects each dialect |
| Domain input | Pixel planes, sensor samples, stitches, structured document objects or coded packets, with all dependencies such as palettes and companion resources |
| Parameters | Allowed values and valid combinations for bit depth, geometry, sample layout, compression, codec flags, color space and any authoring preferences |
| Serialization | Byte order, units, field sizes, defaults, offsets, indexes, framing, padding, finalization and integrity fields where defined |
| Metadata | Defined structured fields, units and encoding, per-frame and track scope, opaque records, absence versus zero, and rewrite or byte-preservation rules |
| Verification | Reference source and revision, inputs covering parameter boundaries and mixed combinations, expected payload bytes or decoded values, and original-reader acceptance |

For a coded container, test muxing existing packets independently of encoding
new frames. For physical captures, editable design files and compound documents,
structured authoring uses the domain input and its metadata. A rendered preview
can be a separate supported input profile. Preserve unparsed bytes if the format
permits exact passthrough. A changed size or offset requires a defined rewrite
rule. Unknown field meanings require evidence before an API exposes them as
editable properties. Lossless preservation compares samples, timing and metadata
as well as pixels. Equivalent lossy encoders may choose different coding decisions
within the format's constraints.

A registry count checks available entry points. It gives no evidence about
support for every version or metadata field. A format with an existing writer
still needs profile coverage, including combinations across options and
metadata variants.

Of the 1,045 raster writers, 581 entries declare a `VerifiedBy` value.
Two of these entries advertise typed write capabilities. Of 162 muxers and
248 video encoders, 61 and 191 respectively declare a `VerifiedBy` value.
These are registry declarations. They do not measure verified combinations
or count typed writer APIs outside the registry.

## Image entries without a raster writer (45)

`FormatEntry.SupportsWrite` checks whether a raster adapter is registered.
The rows below include structured writers reached through a different entry
point. For the stitch formats, retain needle, thread, command and coordinate
semantics independently of raster digitization.

| Registry key | Starting evidence | Domain input and remaining authoring evidence |
| --- | --- | --- |
| `EmbeddedDibPreview` | [Reader](../Hawkynt.FileFormats.Images/Formats/EmbeddedDib/) | Compound document with its original preview resource. Identify each host's preview storage and update that host's resource directory or offsets. |
| `Flir` | [FFF and radiometry](../Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md) | Raw thermal plane, camera response, palette, environmental parameters and optional visible image. Cover FFF record order, JPEG APP segment splitting, per-device calibration and unknown record preservation. |
| `FlirFpf` | [FPF layout](../Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md) | Thermal sample representation and full capture header. Verify each sample datatype, original timestamp/calibration fields and header-size variants against FLIR software. |
| `FotomanPixtura` | [Pixtura layout](../Hawkynt.FileFormats.Images/Formats/FotomanPixtura/SPEC.md) | Kodak RADC sensor samples and exposure fields. Verify original RADC quantization, predictors and block variants through an original producer. |
| `HasselbladFff` | [FFF layout](../Hawkynt.FileFormats.Images/Formats/HasselbladFff/SPEC.md) | Sensor planes, calibration, compression and preview data. Cover camera-produced FFF/3FR packaging and Phocus export profile separately. |
| `Ipg` | [IPK01 and IPK03 handoff](https://github.com/Hawkynt/PNGCrushCS/pull/1972) | Encoded atlas, mask, edge or preview payloads, size groups and tile settings. Both generations can start from the wire spec. Native editor saves for all IPK03 groups and rendering-setting authoring still need evidence. |
| `Lytro` | [LFP layout](../Hawkynt.FileFormats.Images/Formats/Lytro/SPEC.md) | Light-field planes, JSON metadata and calibration dependencies. Verify picture order, all referencing rules and generation-specific block maps. |
| `MinoltaRd175` | [MDC wire layout](../Hawkynt.FileFormats.Images/Formats/MinoltaRd175/SPEC.md) | Three original CCD sample streams, 513-byte header and trailing record bytes. The rendered mosaic cannot supply lossless source rows. LibRaw verifies the structured authoring profile. Camera-specific header/tail semantics remain open. |
| `MrSid` | [SDK generations and metadata](https://www.extensis.com/support/developers), [reader](../Hawkynt.FileFormats.Images/Formats/MrSid/SPEC.md) | Raster or scene tiles, MG2/3/4, lossless/lossy settings, band types, CRS, nodata and composite metadata. Generate a licensed GeoExpress corpus for the three generations. |
| `PhaseOne` | [IIQ/Phase One reader](../Hawkynt.FileFormats.Images/Formats/CameraRaw/PhaseOne/) | Sensor plane, calibration and IIQ/EIP frame layout. Resolve compression selector, bit depth, black levels, offset table, calibration dependencies and preview/profile embedding per camera. |
| `QuickTake` | [QuickTake 100/150 and 200](../Hawkynt.FileFormats.Images/Formats/QuickTake/SPEC.md) | Sensor values, model, CFA, exposure and preview. Verify model-specific QTKN/QTK and JPEG coding with original captures and camera software. |
| `SinarSti` | [CaptureShop exposure layout](../Hawkynt.FileFormats.Images/Formats/SinarSti/SPEC.md) | Each capture plane and exposure/calibration record. Verify single/multi-shot serialization, preview layout and private fields in CaptureShop. |
| `SonyArq` | [Pixel-shift ARQ layout](../Hawkynt.FileFormats.Images/Formats/SonyArq/SPEC.md) | Four component planes, capture offsets, camera maker information and calibration. Verify alignment/order and compression variants from Imaging Edge output. |
| `Source2Texture` | [Resource layout](../Hawkynt.FileFormats.Images/Formats/Source2Texture/SPEC.md), [Workshop authoring](https://www.source2.wiki/CommunityGuides/animatedTextures) | Texture resource, mip chain, faces or array slices, compression and color metadata. Compile Workshop vectors covering resource-block, format and flag combinations. |
| `TiaSeries` | [SER layout](../Hawkynt.FileFormats.Images/Formats/TiaSeries/SPEC.md) | RosettaSciIO verifies both versions, both ranks, both tag kinds and all ten sample types. Two real series repack exactly with preserved sidecar metadata. Fresh EMI document authoring remains open. |
| `TitleMaker` | [Structured title writer](../Hawkynt.FileFormats.Images/Formats/TitleMaker/SPEC.md) | Title elements, text, GIF streams and resources. Use the existing structured writer for domain inputs and specify any raster-to-title mapping separately. |

### Stitch and embroidery entries

Start with the individual reader and the [shared stitch specification](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md).
[Pyembroidery](https://github.com/EmbroidePy/pyembroidery) and
[libembroidery](https://github.com/Embroidermodder/libembroidery) can supply
behavioral evidence where they implement the exact dialect. A documented native
export in [Wilcom's machine format list](https://docs.wilcom.com/embroiderystudio/27/en/OnlineHelp/Management/formats/formats-7.htm)
provides a separate route to capture the stitch records and metadata. Confirm
which export revision the authoring application actually emits.

| Registry key | Fields and cases to settle for writing |
| --- | --- |
| `AmecoNew` | Record count, signed-magnitude deltas, jumps, color changes and terminator convention. |
| `BitsVoltsBro` | Native header name and dimensions, short steps and extended jump/needle controls. |
| `BrotherPmv` | Brother sewing-pattern point spacing, bounds and control sections. Start with Pyembroidery's PMV writer. |
| `Csd` | Distinct CSD header/record dialects, stitch encoding and color/needle tables. Use supported vendor import/export for any protected variant. |
| `DataStitchStx` | STX1 header offsets and style fields around EXP commands, including trim and color transitions. |
| `ElnaEmd` | JEMD0 header, forward-skip controls, trims, jumps and end records. |
| `EltacExy` | EXY/E00–E02 header and Tajima-style commands, split jobs, coordinates and length limits. |
| `EmbroideryDat` | Sunstar versus Barudan DAT identity and each variant's distinct command/header layout. |
| `FortronFxy` | FXY/F00–F02 headers, DSZ-like control bytes and naming/split-job rules. |
| `GunoldStc` | Design name field, relative steps, needle selection and file bounds. |
| `InbroInb` | Design header and padded section, moves during color changes, command ordering and signed magnitudes. |
| `JanomeJpx` | Thread indices, record offsets, thumbnail/metadata records and color-change moves. |
| `Ksm` | Header/bounds, Pfaff needle and movement records including stop and trim cases. |
| `MitsubishiMit` | Quantization at 0.2 mm, interleaved command bits, color-change sequences and termination. |
| `Ofm` | Document/object model, machine stitch layer, coordinates, thread catalogs and metadata. Obtain native OFM save fixtures. |
| `PfaffMax` | Header/geometry, fixed-width coordinate records and stitch-command metadata. |
| `Phb` | Brother PHB wrapper revision, embedded PEC offsets, thread and preview fields. |
| `Phc` | Brother PHC wrapper revision, embedded PEC placement, thread and preview fields. |
| `Sew` | Janome palette and stitch limits, no-motion controls, header identity and terminators. Check current Pyembroidery and a native export. |
| `Shv` | Husqvarna header presets, thread count/colors, coordinates and thumbnail data. Check current Pyembroidery and a native export. |
| `SpxEmbroidery` | Nine-byte stitch layout plus opaque bytes and required header/control fields from an original writer. |
| `Toyota100` | 100/101 sign coding, zero and limit displacements, stitch/color controls and unknown byte. |
| `Toyota10o` | 10o command/control words and optional 00o design sidecar. Verify content retention independently. |
| `Vp4` | Multi-design/blocks, thread and palette metadata, lengths, control records and graphics fields. |
| `WilcomEmb` | Design document creation through a supported Wilcom exporter, OLE stream hierarchy, properties and preview payloads. Preserve opaque design streams on container-only repacks. |
| `ZengHsingZhs` | HSING11 offsets, packed coordinates, checksum controls, and thread catalog/description fields. |
| `ZskDsb` | Distinct DSB control-byte dialects and DST-style name/header fields. Verify explicit and implicit needle variants. |
| `ZskDsz` | DST-style text fields, Z record controls, needle numbering and the compatible Gold Thread variant. |
| `ZskZxy` | Leading design and thread blocks, RGB and needle IDs, and both single-block and multi-block layouts. |

## Demuxers without muxers (38)

The `Mux` field is absent for each entry below. Some packet-only formats can
start with a verified remux contract once the writer has the original stream
and packet metadata. A native render or full-object writer is a distinct profile.

| Registry key | Starting evidence | Authoring boundary and required checks |
| --- | --- | --- |
| `AlienVirusAni` | [FLI variant reader](../Hawkynt.FileFormats.Video/Formats/AlienVirusAni/) | Alternate FLI magic, packet flavors and original subchunk extent recovery. Obtain authored frames for each native dialect. |
| `Avx` | [AVX](../Hawkynt.FileFormats.Video/Formats/Avx/AVX-SPEC.md) | Fixed audio preamble, FLX records and payload order. Verify preamble and exact picture cadence against original video-only records. |
| `Braw` | [BRAW container](../Hawkynt.FileFormats.Video/Formats/Braw/FORMAT.md) | BMFF tracks, sample tables, proprietary sensor packets, timecode, lens, camera and ancillary JSON. Obtain controlled camera output or an authorized native authoring reference. |
| `Cfast` | [CFAST](../Hawkynt.FileFormats.Video/Formats/Cfast/FORMAT.md) | Disney Animation Studio packet variants, palette/timing, geometry and native chunk headers. |
| `Cfdf` | [DreamFactory container](../Hawkynt.FileFormats.Video/cfdf-format.md) | Linear v4 and D5 bank resources, offsets, shared payloads, sound and object metadata. Validate asset structure and output as distinct profiles. |
| `Cfo` | [CFO](../Hawkynt.FileFormats.Video/Formats/Cfo/SPEC.md) | NihAV verifies copy, word delta, byte run and palette replacement in fresh streams. Preserve command-slot ordering and verify active commands in the game engine. |
| `Clpi` | [CLPI tables](../Hawkynt.FileFormats.Video/Formats/Mpls/SPEC.md) | Clip-program/PID data, sequence and entry-point indexes, time-to-source-packet map, extensions and corresponding M2TS. |
| `CreativeCmv` | [Creative CMV](../Hawkynt.FileFormats.Video/Formats/CreativeCmv/SPEC.md) | Leading WAVE record, JPEG picture layouts, cadence and dimensions. Verify encoder and recorder/player pairing independently. |
| `Dhav` | [DHAV](../Hawkynt.FileFormats.Video/Formats/Dhav/SPEC.md) | Channel, subnumber, clock and packed calendar, extensions, checksum, optional preamble and footer. FFmpeg verifies two extension profiles and a clock wrap. DVR acceptance and the checksum rule remain open. |
| `DkAnimation` | [DK Animation](../Hawkynt.FileFormats.Video/Formats/DkAnimation/FORMAT.md) | External background/palette plus picture fragments and WAVE chunks. Preserve unknown controls and verify original scheduling. |
| `Egg` | [EGG / YQS](../Hawkynt.FileFormats.Video/Formats/Egg/EGG-SPEC.md) | Saturn sector padding, opaque coded frames, sequence and timing. Verify each sector/flag variant and associated assets. |
| `Emblaze` | [EV2](../Hawkynt.FileFormats.Video/Formats/Emblaze/FORMAT.md) | Stream descriptors and packet timing/size fields. Find original authoring evidence for flags and ancillary chunks. |
| `Eva` | [EVA](../Hawkynt.FileFormats.Video/Formats/Eva/eva-format.md) | EVA3/4/5 header and timing differences, video packet codec and version-specific audio records. |
| `Gng15` | [.15](../Hawkynt.FileFormats.Video/Formats/Gng15/FORMAT.md) | Sprite/image record geometry and packed offsets with companion palette or resources as specified. |
| `GngAni` | [Guts'n'Garters ANI](../Hawkynt.FileFormats.Video/Formats/GngAni/FORMAT.md) | Nested set/frame offsets, palettes and sprite metadata. Preserve sparse frame ordering and relative references. |
| `Hvqm` | [HVQM](../Hawkynt.FileFormats.Video/hvqm-container-spec.md) | HVQM2 and HVQM4 version-dependent headers, frame sizes/types, interleave and audio descriptors. Use separately identified video or synthetic frames. |
| `Hxvs` | [HXVS/HXVT](../Hawkynt.FileFormats.Video/Formats/Hxvs/FORMAT.md) | AVC versus HEVC structure, optional A-law, record revision, clocks and channel flags. Verify native camera acceptance. |
| `Ifv` | [IFV](../Hawkynt.FileFormats.Video/Formats/Ifv/SPEC.md) | DVR table and payload offsets, timing and keyframe flags. Rebuild index and test channel or configuration changes against the native reader. |
| `IkarionMvi` | [MVI](../Hawkynt.FileFormats.Video/Formats/IkarionMvi/SPEC.md) | Record headers, palettes, sizes, picture order and associated sound semantics. Distinguish mux from playback rendering. |
| `Imv` | [ICOM IMV](../Hawkynt.FileFormats.Video/Formats/Imv/IMV-SPEC.md) | Frame and block tables, clock/size metadata and audio or picture payloads as documented. Verify original reader limits. |
| `Ingenient` | [Ingenient](../Hawkynt.FileFormats.Video/Formats/Ingenient/SPEC.md) | Per-frame lengths and geometry, wall-clock text and uninterpreted header words. FFmpeg verifies fresh JPEG sequences with varying secondary lengths and date text. The vendor header semantics remain open. |
| `Iv8` | [IV8](../Hawkynt.FileFormats.Video/Formats/Iv8/SPEC.md) | IndigoVision packet kinds, clocks, record header aliases and proprietary recorder metadata. |
| `Ksv` | [KSV1](../Hawkynt.FileFormats.Video/Formats/Ksv/SPEC.md) | File/record fields, start codes and timing. Verify native indexes and profile flags. |
| `Kux` | [KUX](../Hawkynt.FileFormats.Video/Formats/Kux/FORMAT.md) | Youku prefix and FLV data, metadata and changes in trailer/index behavior. Use public container framing and authorized samples. |
| `Lfd` | [Landru resources](../Hawkynt.FileFormats.Video/Formats/Lfd/SPEC.md) | Named resource directory, animation/script object graph and external assets. Preserve opaque resources independently of FILM playback. |
| `Lmlm4` | [LMLM4](../Hawkynt.FileFormats.Video/Formats/Lmlm4/SPEC.md) | 512-byte records, native type/channel and padding. FFmpeg verifies channel-zero I/P/B pictures and MP2 audio. Opaque audio types and multi-channel capture still need native evidence. |
| `LuoDat` | [Luo DAT](../Hawkynt.FileFormats.Video/Formats/LuoDat/SPEC.md) | Secondary signature, DVR clocks, record offsets and audio/network metadata flags. |
| `Lvf` | [LVFF](../Hawkynt.FileFormats.Video/Formats/Lvf/SPEC.md) | Recorder headers, coded stream map, packet records and indexes, with revision-specific metadata. |
| `MagicLanternDiff` | [DIFF](../Hawkynt.FileFormats.Video/magic-lantern-diff-spec.md) | Chunk lengths, Amiga frame data, palettes and optional timing fields. Verify original playback and unknown chunk ordering. |
| `MgsVp3` | [MGSTS](../Hawkynt.FileFormats.Video/Formats/MgsVp3/SPEC.md) | VP3 picture records, keyframe/repeat cases, chunk headers, timing and associated tracks. |
| `Mpls` | [MPLS](../Hawkynt.FileFormats.Video/Formats/Mpls/SPEC.md) | Playitems, subpaths, multi-angle playlists, marks, per-stream attributes, extensions and CLPI dependencies. Test playback ordering and timestamps. |
| `MsnwcTcp` | [MSN webcam](../Hawkynt.FileFormats.Video/Formats/MsnwcTcp/SPEC.md) | SwitchBoard preamble, two geometries, raw flags, per-packet timestamp and opaque word. FFmpeg verifies framing and timestamps. Native Mimic packet and session compatibility remain open. |
| `Mvr` | [MVR](../Hawkynt.FileFormats.Video/Formats/Mvr/SPEC.md) | DVR payload types, clocks, stream changes and vendor recording metadata fields. |
| `Mxg` | [MxPEG clip](../Hawkynt.FileFormats.Video/Formats/Mxg/SPEC.md) | JPEG app markers, camera timestamps and audio records, plus MxPEG codec metadata and reference tiles. |
| `Rt4` | [RT4](../Hawkynt.FileFormats.Video/Formats/Rt4/SPEC.md) | Panasonic DVR revisions, clocks, channel and payload changes, index/termination rules. Retain recovery and canonical writing as separate paths. |
| `Sma` | [SMA](../Hawkynt.FileFormats.Video/Formats/Sma/SPEC.md) | Version-1 record framing and timing, original sequence flags and ancillary data. |
| `Ty` | [TiVo TY](../Hawkynt.FileFormats.Video/Formats/Ty/SPEC.md) | Segment/header choices, PES and timing, discontinuities, stream metadata and record alignment. Cover capture generation differences with authorized media. |
| `Vid1` | [VID1](../Hawkynt.FileFormats.Video/vid1-container-spec.md) | Source packet framing and codec metadata by subtype. Check opaque header retention, stream layout and real-player behavior. |

## Video decoder entries without a matching encoder (29)

The compiled probe compares decoder and encoder names first, then passes each
encoder's default tag to each decoder's acceptance predicate without a textual ID
or codec-private data. The 29
rows have neither match. A match only establishes routing. Aliases, textual IDs,
geometry, and codec-private data can change the supported profile. In particular,
check the factories of ARRIRAW, both Caimans dialects, Defcon 5, DNxUncompressed,
Kalisto CRH and v210x where a shared name did not produce a default-tag match.
Beam VB has a differently named matching VBV1 encoder. Apple ProRes RAW has a
registered encoder and still requires per-profile coverage.

| Decoder | Starting evidence | Remaining encoding and metadata work |
| --- | --- | --- |
| Ascon SKS | [SKS](../Hawkynt.FileFormats.Video/ascon-sks-format.md) | Palette, rectangle and frame-control combinations, including native delta commands. |
| Blackmagic RAW codec | [BRAW](../Hawkynt.FileFormats.Video/Formats/Braw/FORMAT.md), [Blackmagic RAW SDK](https://www.blackmagicdesign.com/developer/product/camera) | Original sensor coding, compression profiles, sensor geometry and per-picture calibration. A clip muxer alone cannot produce coded sensor data. |
| Creative ZEN CMV stacked JPEG | [CMV](../Hawkynt.FileFormats.Video/Formats/CreativeCmv/SPEC.md) | Stack geometry, chroma and JPEG header conventions per player, and fresh player-readable output. |
| CUP | [CUP](../Hawkynt.FileFormats.Video/Formats/Cup/SPEC.md) | Palette and delta commands across packet modes and picture timings. |
| CyberFlix DreamFactory STEP | [DreamFactory](../Hawkynt.FileFormats.Video/cfdf-format.md) | STEP command stream and versioned palette/predictor/geometry rules, separately from CFDF bank muxing. |
| Dark Moon UM | [UM](../Hawkynt.FileFormats.Video/Formats/DarkMoonUm/SPEC.md) | Pixel opcode coverage and native frame boundaries with the existing packet writer. |
| Data East Sega CD FMV | [Data East FMV](../Hawkynt.FileFormats.Video/data-east-sega-cd-spec.md) | Pixel/tile coding, palette and dialect selection across documented record families. |
| Death Rally HAF | [HAF](../Hawkynt.FileFormats.Video/haf-format.md) | Frame-kind opcode inversion and palette/reference lifetime. |
| DPEG | [DPEG](../Hawkynt.FileFormats.Video/Formats/Dpeg/SPEC.md) | Opcode modes and reference timing with a packet writer already present. |
| Ecco LMS tiles | [LMS](../Hawkynt.FileFormats.Video/Formats/Lms/SPEC.md) | Tile order, palette/bank selection, motion and supported tile operands. |
| EVA animation (T. Yamamoto) | [EVA](../Hawkynt.FileFormats.Video/Formats/Eva/eva-format.md) | EVA3/4/5 picture syntax and native bit-depth, nibble and delta choices. |
| Gates of Skeldal MGIF | [MGIF](../Hawkynt.FileFormats.Video/Formats/Mgif/SPEC.md) | Independent reference for palette, differential commands and frame termination. |
| Giga Link Video Codec (GLCC) | [GLCC reference spec](../Hawkynt.FileFormats.Video/Codecs/Glcc/SPEC.md) | The structured writer already emits video references. The vendor driver verifies Microsoft RLE inside those references. ACM verifies two PCM audio profiles. Complete AVI audio interleave and the DirectShow/DV path remain open. |
| GTE Vantage animation | [Vantage](../Hawkynt.FileFormats.Video/Formats/Gav/SPEC.md) | Palette/indexed picture variants and original command selection. |
| Highlander FMV Video | [Highlander](../Hawkynt.FileFormats.Video/Formats/HighlanderFmv/SPEC.md) | Picture bitstream and native frame parameters with the existing packet writer. |
| Infinity IMM4 | [IMM4](../Hawkynt.FileFormats.Video/Codecs/Imm4/FORMAT.md), [archived decoder](https://samples.ffmpeg.org/drivers32/newcodecpack/) | Original encoder or recorder capture with representative block and field modes and codec-private data. |
| Infocom/Activision PMV | [PMV](../Hawkynt.FileFormats.Video/Formats/Pmv/) | Palette changes, picture command modes and native timing metadata. |
| Intelligent Games MOV Video | [AzMov](../Hawkynt.FileFormats.Video/Formats/AzMov/SPEC.md) | Locate the game-specific writer or capture per version. Verify palette and full versus dependent picture modes. |
| Interactive Pictures VID | [Interactive Pictures VID](../Hawkynt.FileFormats.Video/Formats/InteractivePicturesVid/SPEC.md) | Picture commands, palette/delta rules and timing with the existing packet writer. |
| Interspective animation | [Interspective](../Hawkynt.FileFormats.Video/Formats/Interspective/SPEC.md) | All bitmap modes and opcodes need authored pixel vectors. Preserve typed packet metadata through the existing writer. |
| Iterated Systems ClearVideo | [Verified AVI and QuickTime profiles](https://github.com/Hawkynt/PNGCrushCS/pull/1972) | Version-5 DCT/quadtrees are specified. Older selectors, 64-pixel tiles, native rate control and original QuickTime acceptance still need evidence. |
| JAM video | [JAM](../Hawkynt.FileFormats.Video/Formats/Jam/SPEC.md) | NihAV-verified raw, intra and previous-picture authoring recipes are ready. Verify native control and partial palette records separately. |
| Landru FILM (visual preview) | [LFD](../Hawkynt.FileFormats.Video/Formats/Lfd/SPEC.md) | Full object/script authoring needs the film resources and command graph. Test preview rendering as its own signal. |
| Lord of the Rings AV video | [LOTR AV](../Hawkynt.FileFormats.Video/Formats/LotrAv/FORMAT.md) | Palette, keyframes, motion/reference state and game-specific packet modes. |
| Manic Karts AMF Video | [AMF](../Hawkynt.FileFormats.Video/amf-format.md) | Fresh picture commands and palettes per supported AMF variant. |
| Microcosm CA2 (scalable RLE) | [CA2](../Hawkynt.FileFormats.Video/microcosm-codec-spec.md) | Scalable RLE fill modes, palette dependencies and original header presets. |
| Mobiclip video | [Mobiclip source lineage](../Hawkynt.FileFormats.Video/Codecs/THIRD-PARTY-NOTICE.Mobiclip.txt) | Profile-specific blocks, motion and quantization for supported carriers. Locate an original encoder and per-platform configurations. |
| REDCODE RAW | [REDCODE](../Hawkynt.FileFormats.Video/Codecs/Redcode/SPEC.md) | Original sensor and wavelet/JPEG 2000 subprofiles, color calibration, frame metadata and vendor-produced reference captures. |
| Star Control II 3DO TrueMotion | [DUK demuxer](../Hawkynt.FileFormats.Video/Formats/Duk/), [decoder](../Hawkynt.FileFormats.Video/Codecs/DukVideoDecoder.cs) | 3DO controls, block/delta ranges, timing and original host playback. Verify this dialect independently of PC TrueMotion. |

## Registered formats with known partial writer coverage

| Format | Evidence and remaining work |
| --- | --- |
| GoPro GPR | [GoPro `gpr_tools` authoring spec](https://github.com/Hawkynt/PNGCrushCS/pull/1972) includes six quality presets, five input packings and five geometries with byte-exact elementary streams. Bind the native transform and packed-row rules to the exposed writer options and retain DNG metadata as structured fields. |
| Nintendo GX2 GTX | [GTX specification](../Hawkynt.FileFormats.Images/Formats/Gtx/SPEC.md) records native texture preservation, RGBA8 and version coverage. Verify each texture format, swizzle/mipmap layout and metadata combination for fresh raster authoring. |
| NXV | [NXV capture evidence](https://github.com/Hawkynt/PNGCrushCS/pull/1972) covers 1.0.0 native byte comparisons and the documented 3.0.1 layout. Original 3.0.2/4.0.0 recordings or early converters remain necessary to specify those writers. |
| Rawzor | [Rawzor specification](https://github.com/Hawkynt/PNGCrushCS/pull/1972) covers 19 Canon CIFF identities and all six Nikon D700 modes. Older archive payloads and remaining sensor callbacks need independent captures. DNG metadata extraction succeeds while full reconstruction fails in the tested SDKs. |

### Rawzor 0.47 with Canon CR2

The public Linux x64 [Rawzor SDK](https://www.squeezechart.com/sdk.7z)
contains `rwz_sdk.so` with SHA-256
`ecb5fa294b9d258ba9148d471f91294ebb899d4c2971d112da29930abba71b66`.
REA and Ghidra 12.1.4 recovered the dispatch at ELF `0x3a350`. Trace the
indirect sensor call at `0x3a394` after reconstructing the metadata. The
full-size Bayer and subsampled sRAW paths select distinct callbacks.
Addresses below are ELF addresses. Ghidra adds `0x100000` at its default
image base for this binary.

| Original camera file | SHA-256 | Callback | Strip offset / length | Lossless JPEG SOF3 | TIFF `0xc640` |
| --- | --- | --- | --- | --- | --- |
| [EOS 350D](https://www.rawsamples.ch/raws/canon/350d/RAW_CANON_350D.CR2) | `e496788ece326162723b1ade9bb55b61c56d59738400892166e044d1e5ddc175` | `0x1e9e0` | 462,977 / 6,254,086 | 1,758 × 2,328, 12 bits, two `1×1` components | `1, 1758, 1758` |
| [EOS 40D RAW 1.0.3](https://www.rawsamples.ch/raws/canon/40d/RAW_CANON_40D_RAW_V103.CR2) | `b2079d0b03140872d747742e123f6476ffe39bd113b1f9af706d472dc632bc24` | `0x1e9e0` | 1,402,056 / 9,928,200 | 1,972 × 2,622, 14 bits, two `1×1` components | `1, 1952, 1992` |
| [EOS 40D sRAW 1.0.3](https://www.rawsamples.ch/raws/canon/40d/RAW_CANON_40D_SRAW_V103.CR2) | `152382ce4dbf644899d12b41b4c577f07638aa3ec5745ac344c36bad93826125` | `0x1e0e0` | 1,475,980 / 5,324,885 | 1,944 × 1,296, 15 bits, components `2×1`, `1×1`, `1×1` | `3, 976, 960` |

Read the raw IFD offset at byte 12 and find the strip from TIFF tags `0x0111`
and `0x0117`. In all three strips, SOI is followed by DHT, SOF3, SOS,
scan bytes and EOI. SOS selects predictor 1 and point transform 0. The
full-size strips use DC table 0 for component 1 and table 1 for component 2.
The sRAW strip uses DC table 1 for both subsampled chroma components.
The SOF3 width in a two-component strip counts sample pairs. Keep the
slice widths in the source coordinate system used by each callback.
[CR2 marker and slice reference](https://github.com/lclevy/canon_cr2/blob/main/readme.md).

For a metadata-only probe, write a 62-byte version-47 envelope, set both
remaining section offsets to the end of metadata, and set the original
size to the source file length. In the metadata prefix set all four range
values to that length, the auxiliary size to zero, and record the
uncompressed and bzip2-compressed sizes. Compress the complete original
file as the metadata body. `m_rwz_get_meta_only` returned 0 and reproduced
all bytes for all three probes. The full-decode traces stopped before
consuming a sensor stream. This establishes callback selection and native
JPEG layout. To complete a writer profile, derive each callback's model
reset and sample traversal, encode the omitted sensor stream, and verify
that `m_rwz_decompress` restores the original CR2 including the entropy
scan, marker bytes and metadata.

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
- **ClearVideo.** The original UCOD playback wrapper and its core accept the
  authored AVI profile documented in the reference handoff. The QuickTime
  profile was checked with FFmpeg. The `ucod2` archive contains `clrvidcc.dll`
  with `WinDLLSHIM` open, close, chunk and query functions. A native encoder
  run is needed to establish writer options and output for earlier selectors.
  [Verified profiles](https://github.com/Hawkynt/PNGCrushCS/pull/1972),
  [vendor files](https://samples.ffmpeg.org/V-codecs/UCOD/official_UCOD/),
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
