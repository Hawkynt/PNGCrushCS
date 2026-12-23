# Blu-ray movie playlist (MPLS) and clip information (CLPI)

Issue [#1136](https://github.com/Hawkynt/PNGCrushCS/issues/1136).

## Provenance

Rung 1: converted from [libbluray](https://code.videolan.org/videolan/libbluray) (LGPL-2.1-or-later), revision `c0aaaab2150192aa329dd11c5531db545e5d902b` — `bdnav/mpls_parse.c`, `mpls_data.h`, `clpi_parse.c`, `clpi_data.h`, `bdparse.h`, `bdmv_parse.c`, `uo_mask.c`, `navigation.c` (clip naming), `decoders/m2ts_filter.c` and `hdmv_pids.h` (in/out filtering, PIDs); `index_parse.c` and `hdmv/mobj_parse.c` for what a minimal disc needs. Blob ids are in `THIRD-PARTY-NOTICE.libbluray.txt`. Constants (coding types, video format, frame rate and audio rate codes, user operation bit order, HDMV PIDs) are copied exactly.

Test fixtures: the four playlists of [domyd/mpls](https://github.com/domyd/mpls) (`assets/`, commit `c3e378f8`, MIT OR Apache-2.0), committed with the MIT notice.

## Common framing

All numbers are big endian. Each file starts with a four-character type (`MPLS` or `HDMV`) and a four-character version; the versions libbluray accepts are `0100`, `0200`, `0240` and `0300`, and so do these readers. Every structure is a length (8, 16 or 32 bits) followed by that many bytes. The reader works on exactly the block a length introduces: a field that would run past its block is refused, where libbluray would read it out of the next structure. Bytes a block holds past the fields known (libbluray seeks over them), reserved bits, and bytes between sections are kept in the model so that `ToBytes()` reproduces the input byte for byte. Sections must lie in file order without overlapping; files whose section addresses point backwards are refused (no authoring tool writes them, and they could not be written back unchanged).

Times are 45 kHz units (a 90 kHz timestamp shifted right by one).

## MPLS

| Offset | Field |
| --- | --- |
| 0 | `MPLS`, version |
| 8 | play list address, marks address, extension data address (0 = none), 32 bits each |
| 20 | 20 reserved bytes |
| 40 | AppInfo: length32; reserved8, playback type8 (1 sequential, 2 random, 3 shuffle), playback count16 (reserved for sequential), UO mask64, flags16 (random access, audio mix, lossless bypass, MVC base view R, SDR conversion notification, 11 reserved) |

PlayList (at its address): length32, reserved16, play item count16, sub path count16, play items, sub paths.

PlayItem: length16 (libbluray refuses < 18); clip id (5 chars), codec id (`M2TS` or `FMTS`), 11 reserved bits, multi-angle1, connection condition4, STC id8, in time32, out time32, UO mask64, random access1 + 7 reserved, still mode8, still time16 (reserved unless still mode 1). Multi-angle: angle count8 (libbluray reads 0 as 1), 6 reserved bits, different audio1, seamless angle1, then per further angle clip id, codec id, STC id. Then the STN table.

STN: length16, reserved16, counts8 of video, audio, PG, IG, secondary audio, secondary video, PiP PG, Dolby Vision, 4 reserved bytes, then the streams in the order video, audio, PG followed by PiP PG, IG, secondary audio, secondary video, DV. Each stream is a stream entry block (length8: type 1 = PID16; type 2 = sub path id8, sub clip id8, PID16; types 3/4 = sub path id8, PID16) and an attributes block (length8: coding type8; video codings 0x01/0x02/0x1B/0xEA/0x24: format4 rate4, HEVC adds dynamic range4, colour space4, CR flag1, HDR10+ flag1; audio codings 0x03/0x04/0x80–0x86/0xA1/0xA2: format4 rate4 language(3); PG/IG 0x90/0x91: language(3); text 0x92: character code8 language(3)). A secondary audio stream is followed by a count8, reserved8, that many primary audio references8 and a padding byte after an odd count; a secondary video stream by two such lists (secondary audio, PiP PG). The model keeps each block as its first byte plus the rest and reads the fields out of that on demand.

SubPath: length32, reserved8, type8, 15 reserved bits + repeat1, reserved8, count8, sub play items. SubPlayItem: length16 (libbluray refuses < 24), clip id, codec id, 27 reserved bits + connection condition4 + multi-clip1, STC id8, in32, out32, sync play item id16, sync start PTS32; multi-clip: clip count8 then further clips (id, codec, STC).

Marks (at their address): length32, count16, then 14 bytes each: reserved8, type8 (1 entry/chapter, 2 link), play item16, time32, entry PID16 (0xFFFF none), duration32.

Extension data (sub path extension, PiP metadata, HDR static metadata) is kept raw from its address to the end of the file; its internal addresses are relative to the block.

## CLPI

| Offset | Field |
| --- | --- |
| 0 | `HDMV`, version |
| 8 | sequence info, program info, CPI, clip mark, extension data addresses (32 bits each; clip mark and extension may be 0) |
| 28 | 12 reserved bytes |
| 40 | ClipInfo: length32; reserved16, clip stream type8, application type8, 31 reserved bits + ATC delta flag, TS recording rate32, source packet count32, 128 reserved bytes, TS type info (length16 + validity8 + format id(4) + rest); if ATC delta: reserved8, count8, 14-byte entries (delta32, clip id, codec, reserved8); if application type 6: reserved8, font count8, 6-byte entries (font id(5), reserved8) |

SequenceInfo: length32, reserved8, ATC count8; per ATC sequence: SPN start32, STC count8, STC id offset8, 14-byte STC sequences (PCR PID16, SPN start32, presentation start32, end32).

ProgramInfo: length32, reserved8, program count8; per program: SPN start32, PMT PID16, stream count8, group count8; per stream: PID16 and an attributes block (length8: coding8; video incl. 0x20 MVC: format4 rate4 aspect4 2 reserved OC1 then HEVC CR1 dynamic range4 colour space4 HDR10+1 7 reserved / 17 reserved; audio: format4 rate4 language(3); PG/IG/0xA0: language(3) reserved8; text: character code8 language(3); then a 12-byte ISRC; then padding).

CPI: length32 (0 = no CPI), 12 reserved bits + type4, then the EP map: reserved8, stream count8, 12-byte entries (PID16, 10 reserved, EP stream type4, coarse count16, fine count18, start address32 relative to the EP map start). Each stream map: fine table address32 relative to the stream map, coarse entries (fine reference18, PTS14, SPN32), fine entries (angle change1, I end offset3, PTS11, SPN17).

ClipMark is kept raw (its length-prefixed body); extension data raw to the end of the file.

### EP map arithmetic

libbluray reads entry `f` of coarse entry `c` (fine entries `ref[c]` up to `ref[c+1]`, a reference past the fine entries clamped to the last) as `pts45 = ((coarse.pts & ~1) << 18) + (fine.pts << 8)` and `spn = (coarse.spn & ~0x1FFFF) + fine.spn`; `ClpiClipInfo.EntryPoints()` does the same. `ClpiEpMapStream.Build` stores fine PTS = bits 9–19 of the 90 kHz PTS and fine SPN = low 17 bits; coarse PTS = bits 19–32 and the whole SPN; a new coarse entry starts whenever PTS bits 19–32 or SPN bits 17+ change. libbluray then reads back `pts45 = (PTS90 >> 9) << 8` and the exact SPN for every point (checked against libbluray on a built file crossing every boundary).

## Containers

`MplsContainer` (`.mpls`, `.mpl`) and `ClpiContainer` (`.clpi`, `.cpi`) match only their eight signature bytes at offset 0 (`MPLS`/`HDMV` + accepted version) and answer no opinion otherwise. No other registered container begins with either.

Streams: MPLS from the first play item's STN table in table order, CLPI from every program's streams. Kind, codec tag and FFmpeg codec name follow the coding type (0x01 `mpeg1video`, 0x02 `mpeg2video`, 0x1B `h264`, 0x24 `hevc`, 0xEA `vc1`, 0x03/0x04 `mp2`, 0x80 `pcm_bluray`, 0x81 `ac3`, 0x82/0x85/0x86/0xA2 `dts`, 0x83 `truehd`, 0x84/0xA1 `eac3`, 0x90 `hdmv_pgs_subtitle`, 0x92 `hdmv_text_subtitle`, 0x91 interactive graphics as data with no codec name). Picture size from the format code (480i/p 720×480, 576i/p 720×576, 720p, 1080i/p, 2160p), frame rate from the rate code (24000/1001, 24, 25, 30000/1001, 50, 60000/1001), sample rate 48/96/192 kHz (combination codes 12 and 14 report the full stream's 192/96 kHz), channels for mono and stereo. Time base 1/90000. The PID is in `ContainerPrivateData`, two bytes big endian.

Packets need the disc tree: a container opened with `FromFile` looks for `../STREAM/<clip>.m2ts` (`.M2TS`, `.mts`, `.MTS`; `FMTS` clips `.fmts`/`.FMTS` first, as libbluray names them) and demuxes it with the transport stream reader. For MPLS, play items are concatenated: a packet of item k is shifted by `2 × (sum of earlier item lengths − in time)`, and the primary video, audio, PG and IG streams on the HDMV PIDs (0x1011+, 0x1100+, 0x1200+, 0x1400+) are cut as libbluray's `m2ts_filter` cuts them: dropped until a unit with PTS in [in, out] arrives, dropped again from the first unit after out (at out for graphics). Only STN entries of type 1 are matched, by PID, using the first play item's PIDs. The whole clip is read rather than libbluray's EP-map packet range, and angle 0 is played. Opened from bytes, a playlist or clip information file walks no packets (its location is gone), but streams and metadata are complete.

Metadata: duration (sum of play item lengths; for CLPI the STC presentation spans), chapters as `Chapter n` text entries at the entry marks' playlist times, every mark's 14 bytes as a `MPLS`/`mark` container entry (data type = mark type), and the raw file as a container entry.

## Writing

There is no registered writer: a disc tree spans folders, which the muxer companion-file contract cannot express. `MplsPlaylist.ToBytes()`, `ClpiClipInfo.ToBytes()`, `ClpiClipInfo.Create(...)`/`ClpiEpMapStream.Build(...)` and `BluRayDisc.WriteTree(root, ts, streams)` are the public writing API. `WriteTree` takes a 188-byte single-program transport stream (as `TransportStreamWriter` writes it), moves its streams to the HDMV PIDs and rewrites the program map (one-packet sections only) with a fresh CRC, prefixes every packet with a TP_extra_header (copy permission 0, 30-bit arrival timestamp at 864 ticks of 27 MHz per packet, i.e. 6 000 000 bytes/s — also the value written as TS recording rate, whose unit libbluray does not use and which is unverified), pads to whole 6144-byte aligned units with null packets, and writes `index.bdmv` (first play and title 1 → movie object 0, top menu none), `MovieObject.bdmv` (one object, one `PlayPL 0` command), `PLAYLIST/00000.mpls` (one play item from the earliest PTS, rounded down to the EP map's 512-tick resolution so that libbluray finds the first entry point inside the item, to one frame past the latest, one entry mark, STN from the streams), `CLIPINF/00000.clpi` (one program, one ATC/STC sequence, EP map at every video unit starting with the random access indicator, or the first unit when none does) and `STREAM/00000.m2ts`. Stream types a Blu-ray clip does not carry (e.g. AAC, or AC-3 as private data 0x06) are refused by name. EP map I-end offsets are written as 0 and are not computed.

## Verification

- All four domyd playlists and a synthetic playlist using every structure they lack: every field libbluray's parser reads (dumped by `libbluray-facts.c` against libbluray c0aaaab2) equals this reader's, and `ToBytes()` gives the input byte for byte.
- A built CLPI with entry points across PTS bit 19/20, SPN bit 17/18, 33-bit timestamps and two PIDs: libbluray's entry points equal this reader's and equal `(PTS90 >> 9) << 8` / SPN.
- Trees written by `WriteTree` from this package's MPEG-2 encoder: `bd_info` (libbluray 1.5.1) finds one HDMV title with first play, `bd_list_titles -a` lists the playlist with one clip, one chapter and its duration, and `ffprobe -playlist 0 bluray:<root>` (FFmpeg n9.1 through libbluray; FFmpeg only accepts titles of three minutes or more, so that test repeats its clip to 200 seconds) hands out the packets `MplsContainer.ReadPackets` does — all 5000, size, PTS, DTS and key flag — after adding back the in-time shift (`MplsOracleTests`, category ExternalTool).
- Truncated, foreign, absurdly counted and randomly damaged inputs are refused with `InvalidDataException` before any count drives an allocation (`MalformedInputProbe`).

Not verified: real Blu-ray clips (none redistributable), sub path and angle playback beyond angle 0, the extension data contents, physical players.
