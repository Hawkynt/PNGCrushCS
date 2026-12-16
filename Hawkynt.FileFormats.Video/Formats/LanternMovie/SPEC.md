# Lantern Movie v2 / v3 — format specification

Status: incomplete evidence; not an implemented format. Tracking: [#1305](https://github.com/Hawkynt/PNGCrushCS/issues/1305).

## Established identity

All offsets below are zero-based. The signature bytes come from the tracking issue;
they establish a candidate format, not a valid complete movie.

| Variant | Offset 0 | Offset 8 | Minimum probe bytes | Oracle format |
| --- | --- | --- | ---: | --- |
| v2 | `FORM` | `WABM` | 12 | `lantern-iff` |
| v3 | `RIFF` | `WABMhead` | 16 | `lantern-riff` |

Both variants use the `.mov` extension, which is not sufficient for identification.
The reference developer describes both as little-endian RLE animations, including
the IFF-like v2. His earlier notes describe 16-bit RLE updates to DIB data.
This does not establish a complete frame syntax or imply that the pixel depth
is 16 bits. Do not apply generic big-endian IFF parsing to v2.

## Evidence still required

The exact chunk size convention (including padding), header fields and widths,
frame boundaries, RLE commands, palette representation and timing, audio presence
and coding, key-frame semantics, duration, and optional indexes are not established
by the public descriptions. The issue's audio and palette scenarios are requirements
to investigate, not proof of their on-disk representations. Do not invent chunk
names or assign default dimensions, frame rates, or audio formats.

A packet-copy writer must preserve every supported stream and metadata field or
reject an unsupported variant explicitly. A fixture writer may emit only a
documented legal intra representation. The tracking issue describes production
writing as read-only; reconcile that restriction with the packet-copy requirement
after establishing the layout. No writer should be advertised before its output
can be read by the oracle.

## Observable acceptance scenarios

These are requirements for future NUnit tests, not executed tests.

| Given | When | Then |
| --- | --- | --- |
| A complete known v2 or v3 signature | Probing its header | The corresponding Lantern reader is selected; an altered first byte, unrelated FORM/RIFF type or insufficient prefix is not a positive match. |
| A legal movie with known reference output | Enumerating streams and packets | The stream metadata, packet boundaries, timestamps and frame count match the recovered reference behavior. |
| An animation with a later palette update | Decoding consecutive frames | RGB24 output matches the reference at every frame, including the first affected frame. |
| A movie with audio, if supported by that generation | Demuxing and decoding | PCM samples and sample counts agree with the reference and timestamps remain monotonic per stream. |
| A valid movie truncated inside its final frame | Walking its packets | Complete earlier packets are retained and truncation is reported without an out-of-bounds read or allocation from an unchecked size. |
| Documented legal packets and metadata | Writing and reading the same generation | Packet bytes, order and stream metadata round-trip, and the reference decoder accepts the resulting file. |
| A movie containing unsupported data | Reading or remuxing | Unsupported data is preserved or refused explicitly, not silently lost. |

## Provenance and verification

- [Reference decoder release](https://nihav.org/eofdec.html), version 0.1.5;
  GPL-3.0 per issue #1305, sourcing rung 2. Use its behavior as an oracle,
  not its implementation as code for this LGPL package.
- [July 2025 developer notes](https://codecs.multimedia.cx/2025/07/):
  DIB updates and 16-bit RLE.
- [September 2025 developer notes](https://codecs.multimedia.cx/2025/09/):
  both container generations are little-endian.
- No license-compatible Lantern demuxer was found in the searches of FFmpeg
  and Librempeg. No usable sample or source mirror was located. The release
  archive link was found but retrieval failed; this is not evidence that the
  archive is permanently unavailable.

Obtain [the release archive](https://nihav.org/na_eofdec-0.1.5.tar.bz2),
inspect FORMATS.md and derive a behavioral specification from the relevant
demuxers and decoders. Build the reference outside the managed package
(`cargo build --release` in its source directory). Run the following against
legal inputs once obtained:

```sh
na_eofdec -f lantern-iff input-v2.mov output-v2.avi
na_eofdec -f lantern-riff input-v3.mov output-v3.avi
```

Record source version, sample provenance and hashes, output frame dimensions,
timing, RGB24 frame hashes and PCM hashes where applicable. Use independently
constructed legal fixtures for malformed-input and packet-copy cases. Do not
substitute a self-round-trip for oracle validation.

No decoder, reader, writer or registration is introduced by this document.
No dependency is added. The missing-format entry remains until support exists.
