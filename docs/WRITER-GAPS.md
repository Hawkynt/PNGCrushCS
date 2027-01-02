# Writer coverage and specification handoff

The compiled registries at commit `3d2894be` expose 1,143 image entries, 204
container demuxers, 287 video decoder entries and 252 encoder entries. This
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

Of the 1,097 raster writers, 624 entries declare a `VerifiedBy` value.
Two of these entries advertise typed write capabilities. Of 166 muxers and
252 video encoders, 64 and 195 respectively declare a `VerifiedBy` value.
These are registry declarations. They do not measure verified combinations
or count typed writer APIs outside the registry.

## Image entries without a raster writer (46)

`FormatEntry.SupportsWrite` checks whether a raster adapter is registered.
The rows below include structured writers reached through a different entry
point. For the stitch formats, retain needle, thread, command and coordinate
semantics independently of raster digitization.

| Registry key | Starting evidence | Domain input and remaining authoring evidence |
| --- | --- | --- |
| `EmbeddedDibPreview` | [BTN 2.0, AutoSketch 5–10 and Callisto 2 bitmap resources](../Hawkynt.FileFormats.Images/Formats/EmbeddedDib/SPEC.md) | Just Buttons verifies editable BTN template rewrites and replacement BMPs at 8, 24 and 32 bits. NConvert verifies rewritten AutoSketch 5–10 previews under both `.skf` and `.cad`, and contiguous Callisto 2 preview edits. Original QuickCAD 7/8 saves and native drawing-object authoring remain open. |
| `Flir` | [FFF and radiometry](../Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md#fff-and-radiometric-jpeg-authoring) | ExifTool verifies raw and PNG payloads, both directory byte orders and multipart JPEG. [FLIR sequence authoring](../Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md#jpeg-ls-rawdata-and-sequence-timing) verifies lossless and native near-lossless JPEG-LS values, timestamp fields and per-frame calibration. Native application acceptance, nonzero checksums and further records remain open. |
| `FlirFpf` | [FPF authoring](../Hawkynt.FileFormats.Images/Formats/Flir/SPEC.md#fpf-authoring-profile) | Native version 2 temperature export and four sample types in both byte orders verified at the row level. Native version 1 and big-endian exports and other producer image types remain open. |
| `FotomanPixtura` | [Pixtura authoring](../Hawkynt.FileFormats.Images/Formats/FotomanPixtura/SPEC.md#authoring-profile) | LibRaw verifies five-bit Kodak RADC for 768 × 512 pixels. Original preview and camera header fields and native application acceptance need evidence. |
| `HasselbladFff` | [Paired Huffman and Ixpress authoring](../Hawkynt.FileFormats.Images/Formats/HasselbladFff/SPEC.md) | LibRaw verifies two TIFF byte orders, ten predictor values, one, two and four exposures, and Ixpress CFA/RGB. Full Phocus/FlexColor acceptance, more native multi-shot layouts and model-derived calibration remain open. |
| `Ipg` | [IPK01 and IPK03 handoff](https://github.com/Hawkynt/PNGCrushCS/pull/1972) | Encoded atlas, mask, edge or preview payloads, size groups and tile settings. Both generations can start from the wire spec. Native editor saves for all IPK03 groups and rendering-setting authoring still need evidence. |
| `JpegXs` | [JPEG XS stills](../Hawkynt.FileFormats.Images/Formats/JpegXs/SPEC.md) | Bare and boxed codestream framing is specified. Cover codestream profiles, subsampling, colour and temporal coding separately from wrapping existing codestreams. |
| `Lytro` | [LFP, LFR and XRAW authoring](../Hawkynt.FileFormats.Images/Formats/Lytro/SPEC.md#package-authoring) | TNT verifies F01, Illum and XRAW sensor packages and nine modern image/depth combinations. Desktop H.264 playback, standalone calibration packages and additional editable fields remain open. |
| `MinoltaRd175` | [MDC physical layout](../Hawkynt.FileFormats.Images/Formats/MinoltaRd175/SPEC.md#physical-mdc-authoring) | The original Windows reader verifies the 512-byte header and permutation of all 1,482 CCD rows. The complete planes include samples lost in the LibRaw projection. Editable capture settings and full Grabber acceptance remain open. |
| `MrSid` | [Raster authoring and metadata rewrites](../Hawkynt.FileFormats.Images/Formats/MrSid/SPEC.md#raster-authoring-and-metadata-rewrites) | All samples recover from seven fresh MG3 and MG4 raw-plane rasters, including 16-bit and NIR bands. Two native lossy MG3 payloads reconstruct exactly by plane selection. Metadata edits preserve coded rasters in all three generations. [MG2 Huffman and raster authoring](../Hawkynt.FileFormats.Images/Formats/MrSid/SPEC.md#mg2-raster-authoring) covers seven fresh 8-bit rasters and exact recoding of seven originals. Other sample types, composite mosaics, metadata profiles and native acceptance remain open. |
| `PhaseOne` | [IIQ and EIP authoring](../Hawkynt.FileFormats.Images/Formats/CameraRaw/PhaseOne/SPEC.md) | LibRaw verifies five IIQ modes in both byte orders, including row controls. Legacy EIP manifests and ZIP payload preservation are specified. Native Capture One acceptance, newer EIP profiles, IIQ-X and model-specific calibration remain open. |
| `QuickTake` | [QuickTake 100/150 and 200](../Hawkynt.FileFormats.Images/Formats/QuickTake/SPEC.md) | LibRaw verifies sensor authoring for 100 and 150. Original files establish native PICT wrapping and both thumbnail profiles. Exposure metadata and Apple application acceptance of fresh files remain open. |
| `SinarSti` | [CaptureShop exposure authoring](../Hawkynt.FileFormats.Images/Formats/SinarSti/SPEC.md#structured-authoring) | LibRaw verifies one and four physical shots, the four-slot composite, both TIFF byte orders and tested private WB text. Original CaptureShop multi-shot dialects and sixteen exposures remain open. |
| `SonyArq` | [Pixel-shift ARQ authoring](../Hawkynt.FileFormats.Images/Formats/SonyArq/SPEC.md#four-channel-authoring) | Independent merge and LibRaw checks cover alignment and exact four-channel storage for four and sixteen exposures. Motion correction, protected metadata preservation and Imaging Edge acceptance remain to be verified against native files. |
| `Source2Texture` | [Resource layout](../Hawkynt.FileFormats.Images/Formats/Source2Texture/SPEC.md), [Workshop authoring](https://www.source2.wiki/CommunityGuides/animatedTextures) | ValveResourceFormat verifies fresh legacy and modern resources, mixed LZ4 mips, six embedded image codes and sprite sheets. Native engine and compiler dependency acceptance and the wider format and flag combinations remain open. |
| `TiaSeries` | [SER layout](../Hawkynt.FileFormats.Images/Formats/TiaSeries/SPEC.md) | RosettaSciIO verifies both versions, both ranks, both tag kinds and all ten sample types. Two real series repack exactly. [EMI template authoring](../Hawkynt.FileFormats.Images/Formats/TiaSeries/SPEC.md#emi-template-authoring) covers embedded rasters, XML length changes and numbered SER companions. Fresh outer documents, spectrum objects and native acceptance remain open. |
| `TitleMaker` | [Structured title writer and native display checks](../Hawkynt.FileFormats.Images/Formats/TitleMaker/SPEC.md#native-1991-authoring-and-display-checks) | The original DOS batch and managed writer produce identical bundles from the same GIFs. EGA, CGA and Hercules verify fresh rasters. The native player requires GIF87a with a global table. VGA pixel parity and a single-raster conversion profile remain open. |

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
| `AmecoNew` | [NEW authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#ameco-new-gunold-stc-and-inbro-inb-authoring) covers the original repeated terminator and the Tarz count including its single end, jump-triplet trims and stationary color changes. Machine acceptance remains open. |
| `BitsVoltsBro` | [BRO authoring](../Hawkynt.FileFormats.Images/Formats/BitsVoltsBro/SPEC.md) covers named and blank headers, signed moves, 15 needle codes, three terminal profiles and Wilcom split positioning. Native acceptance remains open. |
| `BrotherPmv` | [PMV authoring](../Hawkynt.FileFormats.Images/Formats/BrotherPmv/SPEC.md) covers the existing stitch writer, table defaults, raw template edits, and three trailer profiles. Native device settings and high coordinate bits remain open. |
| `Csd` | Distinct CSD header/record dialects, stitch encoding and color/needle tables. Use supported vendor import/export for any protected variant. |
| `DataStitchStx` | [STX authoring](../Hawkynt.FileFormats.Images/Formats/DataStitchStx/SPEC.md) covers 1.00 and 1.10 offsets, palette edits, GIF relocation and EXP controls. Further producer metadata and native acceptance remain open. |
| `ElnaEmd` | [EMD authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#elna-emd-authoring) covers the JEMD0 template and zero-filled Tarz header with checked stitch, trim and change controls. The JEMD0 producer count and physical machine limits remain open. |
| `EltacExy` | [EXY authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#eltac-exy-and-fortron-fxy-authoring) covers the counted and native zero-filled headers, DST trims and thread controls. Split jobs and a standalone counted export remain open. |
| `EmbroideryDat` | [DAT authoring](../Hawkynt.FileFormats.Images/Formats/EmbroideryDat/SPEC.md) covers headerless Barudan, the counted Sunstar profile, and the Star stream verified against Toyota 10O. Sunstar header options, additional Star controls and machine acceptance remain open. |
| `FortronFxy` | [FXY authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#eltac-exy-and-fortron-fxy-authoring) covers counted and native zero-filled headers, twelve needle codes, trims and per-profile terminators. Split jobs and machine acceptance remain open. |
| `GunoldStc` | [STC authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#ameco-new-gunold-stc-and-inbro-inb-authoring) covers both header layouts, eight-character Tarz name, both count rules, trims, and fifteen observed needle values. Physical machine limits remain open. |
| `InbroInb` | [INB authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#ameco-new-gunold-stc-and-inbro-inb-authoring) covers named and blank headers, both sign-bit profiles, terminators, and moving or stationary color changes. Physical machine acceptance remains open. |
| `JanomeJpx` | [JPX authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#janome-jpx-authoring) covers publisher preview and stitch-only layouts and the compact Tarz header with independently checked palette edits. Cutwork commands and native machine acceptance remain open. |
| `Ksm` | [KSM authoring](../Hawkynt.FileFormats.Images/Formats/Ksm/SPEC.md) covers both observed headers, needle and travel controls, native template replay, and a checked reader vector. Physical motion limits and machine acceptance remain open. |
| `MitsubishiMit` | [MIT authoring](../Hawkynt.FileFormats.Images/Formats/MitsubishiMit/SPEC.md) covers the 0.2 mm grid, section sequences and trim boundaries checked against paired FXY exports. Other controls and native machine acceptance remain open. |
| `Ofm` | [Compound, OFM8 and OFM9 authoring](../Hawkynt.FileFormats.Images/Formats/Ofm/SPEC.md) covers preview and project-title rewrites, hybrid offset updates, expanded stitch records and thread metadata. Native shell checks cover OFM8 and the compound BMP. Full editor, machine and newer object schema verification remains open. |
| `PfaffMax` | [MAX authoring](../Hawkynt.FileFormats.Images/Formats/PfaffMax/SPEC.md) covers the counted absolute path, thread text, and a checked signed-coordinate rewrite. Native acceptance and other header fields remain open. |
| `Phb` | [PHB0003 template authoring](../Hawkynt.FileFormats.Images/Formats/Phb/SPEC.md) covers the label, enclosing lengths and equivalent PEC encodings. Native acceptance and other revisions remain open. |
| `Phc` | [PHC0012 authoring](../Hawkynt.FileFormats.Images/Formats/Phc/SPEC.md) covers three native section headers, previews and nested length changes. Machine placement and other revisions remain open. |
| `Sew` | [Janome SEW compact and preview profiles](../Hawkynt.FileFormats.Images/Formats/Sew/SPEC.md) cover native block counts, palettes, bitmap slots, and stitch records. Native machine and complete hoop settings remain open. |
| `Shv` | [SHV authoring](../Hawkynt.FileFormats.Images/Formats/Shv/SPEC.md) covers both framing variants, four producer profiles and indexed previews. Designer I companions and native acceptance remain open. |
| `SpxEmbroidery` | [SPX authoring](../Hawkynt.FileFormats.Images/Formats/SpxEmbroidery/SPEC.md) covers nested sizes, the fixed UTF-16BE name profile, geometry caches and byte-exact stitch replay. Other header and record options remain open. |
| `Toyota100` | [100 and 101 authoring](../Hawkynt.FileFormats.Images/Formats/Toyota10o/SPEC.md#100-and-101-streams) covers both verified control sets, sign coding, and termination. Other producer flags and native acceptance remain open. |
| `Toyota10o` | [10O and 00O authoring](../Hawkynt.FileFormats.Images/Formats/Toyota10o/SPEC.md) covers the optional prologue, signed motion, counts, both bounds orders, and paired thread data. Native machine validation remains open. |
| `Vp4` | [VP4 structural authoring](../Hawkynt.FileFormats.Images/Formats/Vp4/SPEC.md) covers native presence flags, nested transforms, thread and notes edits, and a checked synthetic two-design file. Rotation, native acceptance and other artwork metadata remain open. |
| `WilcomEmb` | [EMB preview and summary authoring](../Hawkynt.FileFormats.Images/Formats/WilcomEmb/SPEC.md) covers compound-storage repacks, title edits, and both preview streams across the MiniFAT cutoff. Native editor acceptance and design-object authoring remain open. |
| `ZengHsingZhs` | [ZHS authoring](../Hawkynt.FileFormats.Images/Formats/ZengHsingZhs/SPEC.md) covers packed moves, arithmetic block sums, text and BMP offsets. Both readers verify rewritten path and thread metadata. Native acceptance and other machine controls remain open. |
| `ZskDsb` | [DSB authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#zsk-dsz-gold-thread-gt-and-barudan-dsb-authoring) covers Wilcom and sign-clear control dialects. Native sign-clear writing limits and machine acceptance remain open. |
| `ZskDsz` | [DSZ and GT authoring](../Hawkynt.FileFormats.Images/Formats/Embroidery/SPEC.md#zsk-dsz-gold-thread-gt-and-barudan-dsb-authoring) covers needle controls, observed header variants, and terminal framing. Native GT exports and machine acceptance remain open. |
| `ZskZxy` | [ZSK TC authoring](../Hawkynt.FileFormats.Images/Formats/ZskZxy/SPEC.md) covers legacy and current multiblock exports, design metadata, thread slots, and verified geometry and palette edits. Device settings and native acceptance remain open. |

## Demuxers without muxers (38)

The `Mux` field is absent for each entry below. Some packet-only formats can
start with a verified remux contract once the writer has the original stream
and packet metadata. A native render or full-object writer is a distinct profile.

| Registry key | Starting evidence | Authoring boundary and required checks |
| --- | --- | --- |
| `AlienVirusAni` | [FLI variant reader](../Hawkynt.FileFormats.Video/Formats/AlienVirusAni/) | Alternate FLI magic, packet flavors and original subchunk extent recovery. Obtain authored frames for each native dialect. |
| `Avx` | [AVX](../Hawkynt.FileFormats.Video/Formats/Avx/AVX-SPEC.md) | NihAV verifies all three picture modes, both audio depths and multiple FLX blocks. Native timing, opaque words and original stride variants remain open. |
| `Braw` | [BRAW container](../Hawkynt.FileFormats.Video/Formats/Braw/FORMAT.md) | BMFF tracks, sample tables, proprietary sensor packets, timecode, lens, camera and ancillary JSON. Obtain controlled camera output or an authorized native authoring reference. |
| `Cfast` | [CFAST](../Hawkynt.FileFormats.Video/Formats/Cfast/FORMAT.md) | Disney Animation Studio packet variants, palette/timing, geometry and native chunk headers. |
| `Cfdf` | [DreamFactory container](../Hawkynt.FileFormats.Video/cfdf-format.md) | Linear v4 and D5 bank resources, offsets, shared payloads, sound and object metadata. Validate asset structure and output as distinct profiles. |
| `Cfo` | [CFO](../Hawkynt.FileFormats.Video/Formats/Cfo/SPEC.md) | NihAV verifies copy, word delta, byte run and palette replacement in fresh streams. Preserve command-slot ordering and verify active commands in the game engine. |
| `Clpi` | [CLPI tables](../Hawkynt.FileFormats.Video/Formats/Mpls/SPEC.md) | Clip-program/PID data, sequence and entry-point indexes, time-to-source-packet map, extensions and corresponding M2TS. |
| `CreativeCmv` | [Creative CMV](../Hawkynt.FileFormats.Video/Formats/CreativeCmv/SPEC.md) | Leading WAVE record, JPEG picture layouts, cadence and dimensions. Verify encoder and recorder/player pairing independently. |
| `Dhav` | [DHAV](../Hawkynt.FileFormats.Video/Formats/Dhav/SPEC.md) | Channel, subnumber, clock and packed calendar, extensions, checksum, optional preamble and footer. FFmpeg verifies two extension profiles and a clock wrap. Two recorder samples verify the additive header sum and AVC/A-law extension sequences. Native preamble metadata and recorder acceptance remain open. |
| `DkAnimation` | [DK Animation](../Hawkynt.FileFormats.Video/Formats/DkAnimation/FORMAT.md) | External background/palette plus picture fragments and WAVE chunks. Preserve unknown controls and verify original scheduling. |
| `Egg` | [EGG / YQS](../Hawkynt.FileFormats.Video/Formats/Egg/EGG-SPEC.md) | Saturn sector padding, opaque coded frames, sequence and timing. Verify each sector/flag variant and associated assets. |
| `Emblaze` | [EV2](../Hawkynt.FileFormats.Video/Formats/Emblaze/FORMAT.md) | Original player and managed demux verify native remux, fresh audio/video transport, payload totals and seek flags. Native H.263-derivative encoding and other producer revisions remain open. |
| `Eva` | [EVA](../Hawkynt.FileFormats.Video/Formats/Eva/eva-format.md) | EVA3/4/5 header and timing differences, video packet codec and version-specific audio records. |
| `Gng15` | [.15](../Hawkynt.FileFormats.Video/Formats/Gng15/FORMAT.md) | Sprite/image record geometry and packed offsets with companion palette or resources as specified. |
| `GngAni` | [Guts'n'Garters ANI](../Hawkynt.FileFormats.Video/Formats/GngAni/FORMAT.md) | Nested set/frame offsets, palettes and sprite metadata. Preserve sparse frame ordering and relative references. |
| `Hvqm` | [HVQM](../Hawkynt.FileFormats.Video/hvqm-container-spec.md) | HVQM2 and HVQM4 version-dependent headers, frame sizes/types, interleave and audio descriptors. Use separately identified video or synthetic frames. |
| `Hxvs` | [HXVS/HXVT](../Hawkynt.FileFormats.Video/Formats/Hxvs/FORMAT.md) | Both demuxers verify eight AVC/HEVC, audio and index combinations. The original HEVC index verifies multiple seek entries at the same timestamp and the native A-law framing. Camera acceptance and other flags remain open. |
| `Ifv` | [IFV indexed authoring](../Hawkynt.FileFormats.Video/Formats/Ifv/SPEC.md) | Five native index sets establish clocks, flags, capacity and offsets. Four authored AVC and optional PCM fixtures verify single and compact continued groups in two readers. The recorder's opaque metadata and native acceptance remain open. |
| `IkarionMvi` | [MVI](../Hawkynt.FileFormats.Video/Formats/IkarionMvi/SPEC.md) | Record headers, palettes, sizes, picture order and associated sound semantics. Distinguish mux from playback rendering. |
| `Imv` | [ICOM IMV](../Hawkynt.FileFormats.Video/Formats/Imv/IMV-SPEC.md) | NihAV verifies two linked sectors, both raw modes, masked deltas and 22,050 Hz PCM. Native global metadata and other recording variants remain open. |
| `Ingenient` | [Ingenient](../Hawkynt.FileFormats.Video/Formats/Ingenient/SPEC.md) | Per-frame lengths and geometry, wall-clock text and uninterpreted header words. FFmpeg verifies fresh JPEG sequences with varying secondary lengths and date text. The vendor header semantics remain open. |
| `Iv8` | [IV8 RTP authoring](../Hawkynt.FileFormats.Video/Formats/Iv8/SPEC.md#authoring-one-video-stream) | 100 archived headers establish the single-video profile. Eight authored vectors cover exact fragment sizes, sequence and clock rollover, B-pictures and skipped records in two readers. Native acceptance and other record kinds remain open. |
| `Ksv` | [KSV1](../Hawkynt.FileFormats.Video/Formats/Ksv/SPEC.md) | File/record fields, start codes and timing. Verify native indexes and profile flags. |
| `Kux` | [KUX](../Hawkynt.FileFormats.Video/Formats/Kux/FORMAT.md) | Youku prefix and FLV data, metadata and changes in trailer/index behavior. Use public container framing and authorized samples. |
| `Lfd` | [Landru resources](../Hawkynt.FileFormats.Video/Formats/Lfd/SPEC.md) | Named resource directory, animation/script object graph and external assets. Preserve opaque resources independently of FILM playback. |
| `Lmlm4` | [LMLM4](../Hawkynt.FileFormats.Video/Formats/Lmlm4/SPEC.md) | 512-byte records, native type/channel and padding. FFmpeg verifies channel-zero I/P/B pictures and MP2 audio. Opaque audio types and multi-channel capture still need native evidence. |
| `LuoDat` | [Luo DAT](../Hawkynt.FileFormats.Video/Formats/LuoDat/SPEC.md) | Secondary signature, DVR clocks, record offsets and audio/network metadata flags. |
| `Lvf` | [LVFF authoring](../Hawkynt.FileFormats.Video/Formats/Lvf/SPEC.md#authoring) | Two readers verify 65 archived video packets, fresh H.264, PCM and G.711 combinations, and rollover and termination. Native acceptance and opaque recorder metadata remain open. |
| `MagicLanternDiff` | [DIFF](../Hawkynt.FileFormats.Video/magic-lantern-diff-spec.md) | Chunk lengths, Amiga frame data, palettes and optional timing fields. Verify original playback and unknown chunk ordering. |
| `MgsVp3` | [MGSTS](../Hawkynt.FileFormats.Video/Formats/MgsVp3/SPEC.md) | VP3 picture records, keyframe/repeat cases, chunk headers, timing and associated tracks. |
| `Mpls` | [MPLS](../Hawkynt.FileFormats.Video/Formats/Mpls/SPEC.md) | Playitems, subpaths, multi-angle playlists, marks, per-stream attributes, extensions and CLPI dependencies. Test playback ordering and timestamps. |
| `MsnwcTcp` | [MSN webcam](../Hawkynt.FileFormats.Video/Formats/MsnwcTcp/SPEC.md) | SwitchBoard preamble, two geometries, raw flags, per-packet timestamp and opaque word. FFmpeg verifies framing and timestamps. Native Mimic packet and session compatibility remain open. |
| `Mvr` | [MVR](../Hawkynt.FileFormats.Video/Formats/Mvr/SPEC.md) | DVR payload types, clocks, stream changes and vendor recording metadata fields. |
| `Mxg` | [MxPEG clip](../Hawkynt.FileFormats.Video/Formats/Mxg/SPEC.md) | Both demuxers verify full and sparse MxPEG, audio and timestamps. Native MXF and MXM lengths, audio placement and FFmpeg short-tail behavior are documented. Extended camera fields remain open. |
| `Rt4` | [RT4](../Hawkynt.FileFormats.Video/Formats/Rt4/SPEC.md) | Panasonic DVR revisions, clocks, channel and payload changes, index/termination rules. Retain recovery and canonical writing as separate paths. |
| `Sma` | [SMA](../Hawkynt.FileFormats.Video/Formats/Sma/SPEC.md) | Version-1 record framing and timing, original sequence flags and ancillary data. |
| `Ty` | [TiVo TY](../Hawkynt.FileFormats.Video/Formats/Ty/SPEC.md) | Segment/header choices, PES and timing, discontinuities, stream metadata and record alignment. Cover capture generation differences with authorized media. |
| `Vid1` | [VID1](../Hawkynt.FileFormats.Video/vid1-container-spec.md) | Source packet framing and codec metadata by subtype. Check opaque header retention, stream layout and real-player behavior. |

## Video decoder entries without a matching encoder (34)

The compiled probe compares decoder and encoder names first, then passes each
encoder's default tag to each decoder's acceptance predicate without a textual ID
or codec-private data. The 34
rows have neither match. A match only establishes routing. Aliases, textual IDs,
geometry, and codec-private data can change the supported profile. In particular,
check the factories of ARRIRAW, both Caimans dialects, Defcon 5, DNxUncompressed,
Kalisto CRH and v210x where a shared name did not produce a default-tag match.
Beam VB has a differently named matching VBV1 encoder. Apple ProRes RAW has a
registered encoder and still requires per-profile coverage.

| Decoder | Starting evidence | Remaining encoding and metadata work |
| --- | --- | --- |
| Ascon SKS | [SKS](../Hawkynt.FileFormats.Video/ascon-sks-format.md) | Palette, rectangle and frame-control combinations, including native delta commands. |
| AV1 | [AOMedia bitstream](https://aomediacodec.github.io/av1-spec/), [video decoder](../Hawkynt.FileFormats.Video/notes/av1.md) | AVIF has a separate still writer. Video authoring needs reference and operating-point control, time ordering, colour metadata, film grain and profile coverage in its encoder entry point. |
| AV2 | [AV2 1.0.0](https://av2.aomedia.org/v1.0.0/index.html), [decoder profile](../Hawkynt.FileFormats.Images/Codecs/Av2/SPEC.md) | Start with the AOMedia AVM reference. Verify tool and profile combinations, picture timing and operating points independently from the carrier. |
| Blackmagic RAW codec | [BRAW](../Hawkynt.FileFormats.Video/Formats/Braw/FORMAT.md), [Blackmagic RAW SDK](https://www.blackmagicdesign.com/developer/product/camera) | Original sensor coding, compression profiles, sensor geometry and per-picture calibration. A clip muxer alone cannot produce coded sensor data. |
| Creative ZEN CMV stacked JPEG | [CMV](../Hawkynt.FileFormats.Video/Formats/CreativeCmv/SPEC.md) | Stack geometry, chroma and JPEG header conventions per player, and fresh player-readable output. |
| CUP | [CUP](../Hawkynt.FileFormats.Video/Formats/Cup/SPEC.md) | Palette and delta commands across packet modes and picture timings. |
| CyberFlix DreamFactory STEP | [DreamFactory](../Hawkynt.FileFormats.Video/cfdf-format.md) | STEP command stream and versioned palette/predictor/geometry rules, separately from CFDF bank muxing. |
| Dark Moon UM | [UM](../Hawkynt.FileFormats.Video/Formats/DarkMoonUm/SPEC.md) | Pixel opcode coverage and native frame boundaries with the existing packet writer. |
| Data East Sega CD FMV | [Data East FMV](../Hawkynt.FileFormats.Video/data-east-sega-cd-spec.md) | Pixel/tile coding, palette and dialect selection across documented record families. |
| Death Rally HAF | [HAF](../Hawkynt.FileFormats.Video/haf-format.md) | Frame-kind opcode inversion and palette/reference lifetime. |
| Dolby Vision | [Dolby Vision composition](../Hawkynt.FileFormats.Video/Codecs/DolbyVision/SPEC.md) | RPU authoring, base and enhancement layer compatibility, HDR metadata and carrier signaling need verified profiles. Base video encoding is a separate dependency. |
| DPEG | [DPEG](../Hawkynt.FileFormats.Video/Formats/Dpeg/SPEC.md) | NihAV verifies marker 0/7 tile opcodes, marker 3 square passes and mono ADPCM. Native indexes and stereo layout remain open. |
| Ecco LMS tiles | [LMS](../Hawkynt.FileFormats.Video/Formats/Lms/SPEC.md) | Tile order, palette/bank selection, motion and supported tile operands. |
| EVA animation (T. Yamamoto) | [EVA](../Hawkynt.FileFormats.Video/Formats/Eva/eva-format.md) | EVA3/4/5 picture syntax and native bit-depth, nibble and delta choices. |
| Gates of Skeldal MGIF | [MGIF](../Hawkynt.FileFormats.Video/Formats/Mgif/SPEC.md) | The original engine verifies width 14. NihAV verifies the width-13 profile and a palette change applied to a partial picture. Original text and audio interleave remain open. |
| Giga Link Video Codec (GLCC) | [GLCC reference spec](../Hawkynt.FileFormats.Video/Codecs/Glcc/SPEC.md) | The structured writer already emits video references. The vendor driver verifies Microsoft RLE inside those references. ACM verifies two PCM audio profiles. Complete AVI audio interleave and the DirectShow/DV path remain open. |
| GTE Vantage animation | [Vantage](../Hawkynt.FileFormats.Video/Formats/Gav/SPEC.md) | Palette/indexed picture variants and original command selection. |
| H.266/VVC (ITU-T H.266 \| ISO/IEC 23090-3) | [VVC decoder profile](../Hawkynt.FileFormats.Images/Codecs/H266/SPEC.md), [coded HEIF carriers](../Hawkynt.FileFormats.Images/Formats/Heif/SPEC.md#authoring-a-still-item-from-existing-h266-data) | Authoring a coded item is verified for existing picture NALs. Video encoder coverage still needs profile, chroma and bit-depth combinations, layers, timing and codec metadata. |
| Highlander FMV Video | [Highlander](../Hawkynt.FileFormats.Video/Formats/HighlanderFmv/SPEC.md) | Picture bitstream and native frame parameters with the existing packet writer. |
| Infinity IMM4 | [IMM4](../Hawkynt.FileFormats.Video/Codecs/Imm4/FORMAT.md), [archived decoder](https://samples.ffmpeg.org/drivers32/newcodecpack/) | Original encoder or recorder capture with representative block and field modes and codec-private data. |
| Infocom/Activision PMV | [PMV](../Hawkynt.FileFormats.Video/Formats/Pmv/) | Palette changes, picture command modes and native timing metadata. |
| Intelligent Games MOV Video | [AzMov](../Hawkynt.FileFormats.Video/Formats/AzMov/SPEC.md) | Locate the game-specific writer or capture per version. Verify palette and full versus dependent picture modes. |
| Interactive Pictures VID | [Interactive Pictures VID](../Hawkynt.FileFormats.Video/Formats/InteractivePicturesVid/SPEC.md) | Picture commands, palette/delta rules and timing with the existing packet writer. |
| Interspective animation | [Interspective](../Hawkynt.FileFormats.Video/Formats/Interspective/SPEC.md) | All bitmap modes and opcodes need authored pixel vectors. Preserve typed packet metadata through the existing writer. |
| Iterated Systems ClearVideo | [Verified AVI and QuickTime profiles](https://github.com/Hawkynt/PNGCrushCS/pull/1972) | Version-5 DCT/quadtrees are specified. Older selectors, 64-pixel tiles, native rate control and original QuickTime acceptance still need evidence. |
| JAM video | [JAM](../Hawkynt.FileFormats.Video/Formats/Jam/SPEC.md) | NihAV-verified raw, intra and previous-picture authoring recipes are ready. Verify native control and partial palette records separately. |
| JPEG XS | [JPEG XS video carrier](../Hawkynt.FileFormats.Video/Codecs/JpegXs/SPEC.md) | Separate new codestream production from wrapping existing pictures. Verify temporal and field profiles, sample layout, colour metadata and each carrier. |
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
| HEIF with H.266 | [VVC still-item remux](../Hawkynt.FileFormats.Images/Formats/Heif/SPEC.md#authoring-a-still-item-from-existing-h266-data) verifies all fitting NAL length widths, both extent locations, ICC and numeric colour, crop, rotate and mirror, Exif and XMP in 29 authored carriers. The registered HEIF writer emits H.265 for VVC inputs. Six [coded-sequence layouts](../Hawkynt.FileFormats.Images/Formats/Heif/SPEC.md#authoring-a-sequence-from-existing-h266-samples) also verify mixed durations and sample-table variants. Fresh VVC coding and full auxiliary profiles remain open. |
| Nintendo GX2 GTX | [GTX specification](../Hawkynt.FileFormats.Images/Formats/Gtx/SPEC.md) records native texture preservation, RGBA8 and version coverage. Verify each texture format, swizzle/mipmap layout and metadata combination for fresh raster authoring. |
| NXV | [NXV capture evidence](https://github.com/Hawkynt/PNGCrushCS/pull/1972) covers 1.0.0 native byte comparisons and the documented 3.0.1 layout. Original 3.0.2/4.0.0 recordings or early converters remain necessary to specify those writers. |
| Rawzor | [Canon CR2](RAWZOR-CR2.md) covers byte-exact EOS 350D RAW, EOS 40D RAW and EOS 40D sRAW. The [earlier specification](https://github.com/Hawkynt/PNGCrushCS/pull/1972) covers 19 Canon CIFF identities and all six Nikon D700 modes. Older Rawzor releases, other cameras and full DNG reconstruction remain open. |

## Authoring specifications for image writer gaps

| Registry key | Independently checked profile | Remaining native evidence |
| --- | --- | --- |
| [QuickTake](../Hawkynt.FileFormats.Images/Formats/QuickTake/SPEC.md) | 100 predictor packing, 150 Kodak RADC, both sizes and native PICT thumbnail and picture framing | Camera-specific exposure fields and fresh-file acceptance by Apple software |
| [CameraRaw Kodak KDC](../Hawkynt.FileFormats.Images/Formats/CameraRaw/Kodak/SPEC.md#dc50-and-dc120-camera-native-authoring) | Three DC50 RADC and four DC120 authoring settings, both previews, original TIFF positions and editable metadata. LibRaw verifies exact mosaics from all nine authored files. | DC40 and other Kodak camera carriers, private calibration semantics and native Kodak software acceptance |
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
