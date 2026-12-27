# Companions of Xanth PIC — container framing

Issue #1218. Scope: the later Legend VGA PIC layout used for the game's cutscene resources. PIC is also used for non-movie sprite resources; there is no magic signature distinguishing these. The container layer preserves records, not rendered pictures.

## Evidence and license

- [ScummVM Legend fork, picture reader](https://github.com/dreammaster/scummvm/blob/legend/engines/legend/gfx/picture.cpp) and [flags](https://github.com/dreammaster/scummvm/blob/legend/engines/legend/gfx/picture.h): GPL-2.0-or-later, sourcing rung 2. Only factual field layout is used; no code or tables are ported.
- [Reverse-engineering notes, May 2024](https://codecs.multimedia.cx/2024/05/all-of-legendary-animation-formats/): describes full pictures, replacement and XOR updates, and PKWARE DCL compression.
- [Xanth native-port PIC loader](https://github.com/Blizz127/Companions-Of-Xanth-Decompile/blob/main/port/src/pic_loader.c) (MIT project, published source only): corroborates 12-byte entries, VGA palette flag and DCL, and describes a zero-offset index terminator and signed coordinate pairs. Its [asset oracle notes](https://github.com/Blizz127/Companions-Of-Xanth-Decompile/blob/main/port/src/asset_oracle.c) explicitly exclude the retired PIC renderer from the oracle surface. Treat this as framing evidence, not proof of gameplay parity; no code from it is reused.
- [NihAV game tool](https://nihav.org/game_tool.html), version 0.6.0, is the requested external oracle. Its archive was not retrievable in this environment; its Xanth-specific playback behavior remains unverified. No compatible PIC demuxer was found.
- [Catalog of a 1993 release](https://github.com/darkstar/tdc-database/blob/f4f539a3c75ac2dbef728987be29d4c1ae8ad20e/1993/6079.0%20-%20Companions%20of%20Xanth.yaml) identifies XANTH_91.PIC as 514276 bytes, CRC32 65f51a48. This is a sample identifier, not sample bytes or an oracle result.

## Indexed records

All integers are little-endian. The file begins with contiguous 12-byte index entries. The first entry's absolute data offset delimits the index region. Support a whole number of 12-byte entries, optionally followed by a four-byte zero offset or a full 12-byte zero terminator. The zero terminator is described by the Xanth-specific PIC loader; the all-zero full entry is accepted as padding, not as a picture. Preserve the exact terminator bytes as stream-level container-private data; no other index padding is inferred. These terminator variants are structurally tested but not verified on original clips. The entry layout is:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | absolute start of record |
| 4 | 1 | count of coordinate pairs |
| 5 | 1 | flags (bit 4 indicates palette, low nibble is depth code) |
| 6 | 2 | picture width |
| 8 | 2 | picture height |
| 10 | 2 | other attributes, retained verbatim |

The record starts with count times four bytes of 16-bit X/Y pairs (exposed as signed coordinates, matching the Xanth loader). If flag 0x10 is set, the next 768 bytes are palette data for later games. The remaining bytes up to the following entry offset (or EOF) contain the compressed picture. DCL begins with literal mode 0 or 1 and dictionary parameter 4 through 6. Preserve compressed bytes, including any padding. Do not interpret undocumented attributes or convert palette components in the demuxer.

## Packet contract

One video stream, codec ID xanth (four-character local tag XANT). Each index entry produces one packet in table order. Packet data is the compressed picture; container private bytes are the eight index bytes following the offset plus coordinate and palette bytes. Width/height are the maximum indexed picture extent in each dimension, not a claim about a fixed playback canvas. The count is the number of indexed pictures. No timing is established by the available index description, so timestamps, rate and time base remain unknown; no keyframe claim is made. Do not synthesize audio or an index of independently decodable frames.

The signature probe is conservative: no magic is registered; validate the index and first record's DCL header when available. Whole-memory detection examines the full index even when it extends beyond the registry's normal 4096-byte probe window. For file detection, walk the index using a fixed-size 12-byte scratch buffer and seek to the first DCL header; reject invalid offsets or a truncated index before attempting a payload read. A large index does not require a proportional allocation or reading the picture bodies. Generic PIC sprite resources may share this structure. The reader rejects malformed offsets, empty dimensions, and missing coordinate/palette/header bytes. Packet walking is lazy: an out-of-file later record raises InvalidDataException after previous complete records have been yielded. The last record is delimited only by EOF. The packet walk verifies DCL end-of-stream and back-reference bounds without expanding pixels; bytes after the terminator remain opaque padding. A damaged bitstream raises InvalidDataException at the affected record, including the final record.

A packet-copy writer may rebuild the offset table and preserve record data byte-for-byte; it accepts only the above packet representation, not arbitrary video, audio, or timed packets. No new picture encoder or game playback compatibility is claimed. The issue's writing scope is read-only except for fixture writing.

## Observable behavior

- Given two indexed records including a palette and coordinates, when demuxed, then the stream and both opaque payloads and private fields match the recorded bytes.
- Given the demuxed packets, when remuxed, then index offsets are rebuilt and the original bytes are preserved.
- Given an invalid index boundary or non-increasing offset, when opened, then the file is refused.
- Given a later record truncated before its compressed header, when enumerated, then the earlier complete record is returned and the damaged record is refused.
- Given foreign or explicitly timed packets, when muxed, then they are refused rather than silently converted.

## DCL picture payload

The [existing CompressionWorkbench PKWARE DCL decoder](https://github.com/Hawkynt/CompressionWorkbench/tree/main/Compression.Core/Dictionary/PkwareDcl) (LGPL-3.0, adapted from MIT StormLib, rung 1) supplies the token tables and lookup reader. The [zlib blast reference](https://github.com/madler/zlib/blob/master/contrib/blast/blast.c) independently defines both literal modes, dictionary sizes and a known-answer vector. Adapt the sibling decoder to support validation without expanding pixels; keep the format available in standalone builds without introducing a project cycle or a new package dependency. The format-specific Huffman code lengths are fixed, not inferred from the file. Bits are consumed least-significant first; Huffman codes use complemented canonical order, whereas extra bits are ordinary little-endian bit fields. A zero token bit is followed by a literal (eight raw bits or a literal code); a one token bit is followed by a length code and extra bits. Length 519 terminates the stream. Other matches have a coded distance plus two extra bits for length two, or the dictionary parameter's number of extra bits otherwise, then add one. A distance cannot exceed the number of bytes already produced. Overlapping matches repeat forward.

A packet-level picture API unpacks exactly width times height VGA palette indices using a caller-supplied maximum output size (default 64 MiB). Reject missing end codes, invalid headers/distances, excess output, incorrect decompressed size and invalid record framing. This API returns the indexed rectangle, not a composed movie frame. Container packet walking and writing validate token boundaries without allocating decompressed bytes, preserving all padding and private data. No claim is made that every cutscene rectangle is a standalone frame.

Given the published blast input 00 04 82 24 25 8F 80 7F, when a 13×1 picture is unpacked, then the expected ASCII bytes are AIAIAIAIAIAIA. Truncating any byte from that stream must fail. Synthetic raw and coded literal cases cover all three dictionary parameters and reject references before the start of the output.

## Palette expansion

The Xanth-specific retired loader uses bit replication `(component << 2) | (component >> 4)`, which differs by one for some six-bit values from integer scaling. The later Legend engine's [screen palette conversion](https://github.com/dreammaster/scummvm/blob/legend/engines/legend/gfx/screen.cpp) treats the PIC palette as VGA six-bit components, scaling each to 8 bits by floor(component × 255 / 63). NihAV's na_game_tool 0.6.0 (`xanth` plugin) widens by bit replication as well, so this reader follows the Xanth loader and NihAV, not the Legend engine. Palette bytes follow the coordinate pairs in RGB order. Expose a packet's local palette as 768 RGB24 bytes; no local palette returns null, and values above 63 are malformed. A caller may explicitly supply a previously expanded 768-byte palette to decode a rectangle without its own palette; a local palette takes precedence. Refuse an absent effective palette or output exceeding the byte ceiling. This decodes rectangle colors, not XOR or replacement composition.

Given two records with different local palettes, each rectangle uses its own palette, including the first pixel after a change. Given an unpaletted record, the caller's prior palette can be used without changing it.

## Direct record access and explicit composition

The first index entry determines the record count. Accessing a record by its zero-based index reads only that entry and its payload; it does not decode or validate preceding records. This is indexed picture access, not random access to a composed movie frame. Invalid indices throw ArgumentOutOfRangeException; damaged addressed records throw InvalidDataException.

The reverse-engineering description establishes full replacement and rectangular replacement/XOR operations. The Legend picture reader establishes one-based coordinate-pair selection, with selection zero meaning (0,0). Neither source establishes which selector or update operation the Xanth cutscene engine chooses for each record. Accordingly the composition API requires the caller to choose Full, Replace, or Xor and a coordinate-pair index, instead of guessing those choices from the flags.

A canvas has fixed positive dimensions and an RGB24 byte ceiling. Full updates must cover the whole canvas at origin zero. Replace/Xor updates require a previously initialized canvas and a rectangle wholly inside it (negative or partially off-canvas origins are explicitly refused; retail clipping semantics are not established). A packet-local palette replaces the effective palette before rendering; otherwise retain the previous palette. XOR applies to the eight-bit indices, not to expanded RGB components. After applying an update, expand the entire canvas through the effective palette, including unchanged indices. Return an independent RGB24 snapshot. Refuse missing palettes, malformed rectangles, unknown update modes, invalid coordinate selectors, and deltas before a full frame without changing the existing canvas state.

The packet-copy writer accepts only an empty index terminator or four or twelve zero bytes as stream-level container-private data, and preserves them verbatim. It refuses foreign stream private data and metadata that cannot be represented; it does not silently discard those fields.

Observable cases:
- Given a valid second indexed record and a corrupt first payload, direct access to record two returns the second packet; walking from the start rejects the first record.
- Given a full canvas, a replacement at a selected coordinate and an XOR update at that coordinate, each output reflects the exact index operation; a changed palette also recolors untouched pixels.
- Given a delta before initialization or a rectangle extending past the canvas, reject it without changing the previous state.
- Given metadata or foreign stream-private fields, reject mux initialization explicitly.

## Outstanding playback evidence

The exact full/delta mode flags, composition coordinates, frame timing, audio presence and real cutscene sequence require the Xanth-specific oracle or real files. RGB24 comparisons, audio comparisons, viewer playback and game consumption of output are not verified. Do not remove the format from the missing-format ledger until this work is complete.
