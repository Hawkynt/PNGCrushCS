# Makh-Shevet SMA (version 1)

## Container contract

The animation comprises a 12-byte header, an array of 8-byte frame records, and consecutive coded frame payloads. Multi-byte integers are little-endian.

| Offset | Type | Meaning |
| --- | --- | --- |
| 0 | u8 | 0x10 |
| 1 | u16 | Version 1 |
| 3 | u16 | Width |
| 5 | u16 | Height |
| 7 | u8 | Undocumented; retain verbatim |
| 8 | u32 | Frame count |

Each record has four opaque bytes (related engine research interprets these as two placement coordinates), then a u32 payload size. The first payload begins at 12 + 8 * frame count. Each size includes its mode byte; sizes must account for the entire remaining file. Require positive dimensions, at least one frame and nonempty payloads. Reject inconsistent tables, truncated payloads and trailing bytes, without allocating from untrusted counts.

One video stream, codec tag `SMA `, textual ID `SMA`. No clock, audio, subtitles or key-frame index is documented. Report unknown time base/frame rate, null packet timestamps and conservative non-key flags. Expose byte 7 as stream container-private data and the first four record bytes as packet container-private data. Packet slices retain the mode and all coded data in file order; enumeration is repeatable.

The mode byte is 3 or 32 for apparent whole-frame skips, 4 for tiled colour-cache coding, and other values for scanline coding. Scanline submodes 0/1/2/3/4/7/8 and tile submodes 0/1/2/3/4/8 are described by the wiki. Do not remove skip packets or interpret an opaque payload as an independently decodable picture. No palette/background binding, complete line/tile grammar or reliable timing is specified for standalone playback. Pixel decoding (including rendering skips), encoding, seeking to key frames and viewer playback/conversion are not supported. The issue explicitly designates the format read-only: do not register a writer.

## Observable behaviour

- Given a valid header and table with scanline, tile and skip packets, when demuxed, then geometry, count, packet bytes and private fields match the records; skip packets remain in sequence.
- Given a non-SMA signature or invalid geometry, when probed, then SMA is not identified. Given a valid header prefix, probing does not require the entire file.
- Given a truncated table, zero length, oversized payload or surplus body, when opened, then reject with InvalidDataException.
- Given an unknown stream index, when enumerated, then return no packets. Given SMA packets submitted for decode or mux, then the registry refuses by name.

## Evidence

Sourcing rung 4: [MultimediaWiki SMA (revision 15840)](https://wiki.multimedia.cx/index.php?title=SMA&oldid=15840) and [author's notes](https://codecs.multimedia.cx/2024/12/). Related [PHP research](https://github.com/gmegidish/master-of-dimension-rewrite/blob/master/decode-ani.php) has no declared license and is incomplete; used solely to corroborate factual offsets, little-endian dimensions and external palette/background context, not as implementation code or an oracle. No compatible reference implementation, normative specification or independently accessible SMA sample was located. The blog identifies a disc-change animation as a possible future real-file fixture. Constructed fixtures test framing only; they are not evidence of real-file or pixel interoperability.
