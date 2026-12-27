# Interactive Pictures VID (version 1)

## Evidence and scope

Source: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Interactive_Pictures_VID), format description; [NihAV game tool](https://nihav.org/game_tool.html) lists support since 0.5.0 (GPL-3.0, incompatible for code reuse). No compatible implementation or public sample was found. The na_game_tool 0.6.0 source settles the per-frame length fields and serves as the oracle (rung 2); no code is taken from it. No upstream implementation code is reused. The reverse engineer's [December 2025 account](https://codecs.multimedia.cx/2025/12/) identifies the English and French speech variants and the general variant without speech, and confirms the 16 distinct custom RLE traversals; it does not specify their permutations.

## Wire layout

All multi-byte fields are little endian. Header occupies 256 bytes:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | VID followed by byte 1 |
| 4 | 4 | Number of frames |
| 8 | 5 | Unknown, retained verbatim |
| 13 | 2 | Width (8–320) |
| 15 | 2 | Height (8–240) |
| 17 | 1 | Unknown, retained verbatim |
| 18 | 1 | Integer frames per second |
| 19 | 2 | Initial palette entry count (at most 256) |
| 21 | 4 | Audio sample rate (zero means no declared audio) |
| 25 | 231 | Reserved bytes, retained verbatim |

The header is followed by three bytes per initial VGA palette entry. Each frame holds its audio, palette update and video in that order, each payload preceded by its unsigned 16-bit byte count; the audio length and payload are present only when the header declares an audio rate (na_game_tool 0.6.0 reads them only then, and a file without speech has none). Palette updates replace the upper end of the palette and apply to the corresponding frame.

## Packet contract

Video stream 0 uses tag `IVD ` and codec id `ivd`, a frame-index time base, 8-bit indices and the initial palette as codec private data. Its container private data preserves the original 256-byte header. Each video packet comprises a two-byte little-endian palette-update byte count, then the palette bytes and coded tile bytes (no audio); this is the local codec packet representation, not a new disk format. No keyframe flag is inferred from tile contents. Audio, if declared, uses stream 1 with opaque `IVDA` packets and the same frame-index time base: sample width, signedness and channel count are not established by the available documentation, so no sample-level timestamps are claimed. Audio precedes its corresponding video packet. Zero-length audio is omitted. No index is documented.

The packet-copy writer accepts this representation only, preserves unknown header fields and palette bytes, regenerates frame count and sizes and refuses out-of-order timestamps, unexpected streams, oversized chunks and unsupported metadata. Additional private data on the audio stream and packet fragmentation boundaries other than one whole packet are refused because VID has no documented representation for them. It is not a picture encoder. The format is a legacy playback format and no new-picture encoder is claimed.

## Documented picture subset

The picture decoder supports complete 8x8 raw tiles (opcode 00, 64 row-major palette indices) and solid tiles (opcode FF, one index). Tiles are traversed left to right and top to bottom. Geometry that is not a whole number of tiles is refused. Palette RGB components are expanded from six bits by bit replication; the initial palette occupies the low entries, and the frame-local update replaces the highest entries. Unstated entries begin black. The scan order and expansion are conventional interpretations, not independently verified.

Other documented opcodes (01–10, 80, 81, FB, FD) are refused by name until their scan tables, mask order and indexing are established. Unknown opcodes are also refused. No picture encoder is provided.

## Observable behaviour

- Given a valid header and two frames, when demuxing, then dimensions, rate, initial palette, audio payload and frame-associated palette updates are preserved.
- Given the demuxed streams and packets, when muxing, then reopening yields the same packets and header bytes.
- Given a truncated final frame, when walking packets, then earlier complete frames remain available and an InvalidDataException identifies truncation.
- Given a wrong magic, implausible dimensions or an invalid palette length, then the reader rejects it. Given no declared audio rate, then frames carry only the palette and video lengths.
- Given an audio stream with extra private bytes or a packet with multiple fragments, when muxing, then the writer refuses the unrepresentable data rather than silently discarding it.
- Given an unknown tile opcode, the demuxer preserves its bytes; decoding is a separate concern.

- Given a raw tile and a solid tile with a high-palette update, when decoding, then each picture uses the palette in force on that frame.
- Given unsupported tile coding or a truncated raw tile, then decoding fails explicitly rather than inventing pixels.

## Oracle

na_game_tool 0.6.0 (`-ifmt ivd`) decodes the writer's two-frame raw/solid fixture to the same RGB24 pictures (`InteractivePicturesVidWriterReadsBackThroughNihav`).

## Unverified

Real files, precise PCM coding and sample timestamps, keyframe classification, the raw/solid picture subset's exact pixel reconstruction, other tile opcodes (including the sixteen RLE scans and mask ordering), native game playback and viewer conversion remain unverified/unsupported. Do not remove the missing-format tracking entry until the remaining scope is addressed.
