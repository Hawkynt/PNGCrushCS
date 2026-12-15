# Maelstrom ANM: format specification and evidence

Scope: [#1316](https://github.com/Hawkynt/PNGCrushCS/issues/1316), the 1992 strategy game, not Deluxe Paint ANM or an Amiga IFF ANIM.

## Established layout

| Location | Field |
| --- | --- |
| File offset 0 | ASCII ANIM |
| File offset 8 | ASCII BPIC |
| Subsequent chunks | DFRM (inter-picture data) |
| BPIC payload offset 0 | Unknown byte |
| 1 | Picture coding: 0 raw, 1 RLE |
| 2 | Two-byte height |
| 4 | Two-byte width |
| 6 | Pixel depth (8) |
| 7 | Number of palette colours |
| 8 | Three bytes per palette entry, then picture data |

BPIC's raw picture contains one byte per pixel. Its RLE data consists of a command byte and either a literal block (command 0..127, length command + 1) or a repeated byte (command 128..255, length 257 - command). In particular 128 is a run of 129, not a PackBits no-op.

DFRM updates a previous indexed picture, column by column. Each column has a byte count of its commands. A command in 1..127 advances the row without changing it; one in 128..255 copies the next 256 - command index bytes down the column. Command 0 consumes a length byte and a repeated palette index. Unwritten pixels retain their prior indices. Zero-length runs are not established by the available description and are refused by this partial implementation.

## Observable behaviour of the payload primitives

The primitives take an already isolated picture-data span and caller-supplied pixel dimensions. They do not establish the on-disk framing or palette representation.

- Given both signature markers at the stated positions, when the signature is examined, then it matches; a missing or altered marker does not.
- Given a raw indexed picture and its exact output span, when decoded, then every index is copied unchanged.
- Given an RLE picture containing literal and repeat commands, when decoded, then the destination contains exactly those indices, including commands 127, 128 and 255.
- Given a previous picture in row-major memory and a delta consisting of skips, repeated values and literals, when applied, then only the specified pixels in each column change.
- Given a malformed/truncated command, a row overrun or an output-size mismatch, when processed, then the operation reports InvalidDataException; it never reads or writes outside the supplied spans. Output may have been partly updated on failure and must not be published as a frame.
- Given an unsupported BPIC mode, when decoded, then it is refused by name.

## Remaining container requirements (not implemented)

Before registering a reader or writer, establish byte order of the dimensions and chunk fields, exact chunk length accounting and any padding, palette count/colour representation, frame rate or lack thereof, and whether other chunk kinds exist. Determine which DFRM byte range contains the commands and whether any extra header or terminator is present. Never scan compressed payloads for apparent ASCII tags to infer packet boundaries.

Once confirmed, demux complete BPIC/DFRM chunks lazily, preserve packet bytes, use the textual codec identity maelstrom-anm, identify intra versus dependent frames, and report truncation without emitting partial packets. Implement a packet-copy writer with exactly the same framing; the issue identifies this as a playback format, so a separate new-picture encoder is not promised. Unknown chunks and unsupported streams must be refused explicitly rather than discarded. Do not invent audio, palette update chunks, a seek index or timing if the corpus does not support them.

## Sources and validation

- [MultimediaWiki: Maelstrom ANM](https://wiki.multimedia.cx/index.php/Maelstrom_ANM), revision 16059: payload grammar and chunk names.
- [Kostya's April 2025 notes](https://codecs.multimedia.cx/2025/04/): corroborates intra/inter RLE.
- [TrID definition](https://github.com/digipres/digipres.github.io/blob/a94ad492780f717ae2b3157b6e61f6ac5bd7b86f/_sources/registries/trid/triddefs_xml/defs/a/anm-mldemo.trid.xml): scan of nine files establishes both signature offsets and DFRM.
- [NihAV game tool](https://nihav.org/game_tool.html): GPL-3.0 according to #1316; oracle only, no source copied. The release page is accessible, but the archive could not be downloaded.
- [FFmpeg sample index](https://samples.ffmpeg.org/game-formats/anm-maeldemo/) and [dexvert mirror](https://sembiance.com/fileFormatSamples/video/maelstromANM/): nine listed samples; binary downloads were unavailable.

Tests for the isolated primitives use constructed command bytes and expected indices, not oracle-captured data. No claim of real-file conformance, palette expansion, audio support or mux compatibility is made. Keep the missing-formats entry and support table unchanged until the container actually works.
