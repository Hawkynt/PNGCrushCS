# Microsoft Office Camcorder Video (CGDI) — record inspection

Issue [#1521](https://github.com/Hawkynt/PNGCrushCS/issues/1521).

## Evidence and scope

CGDI is a stream of drawing operations, not a compressed raster. The available
[format description](https://wiki.multimedia.cx/index.php/Microsoft_Camcorder_Video)
identifies a length-prefixed command envelope and some operation meanings.
[The April 2025 reverse-engineering report](https://codecs.multimedia.cx/2025/04/a-tale-of-three-formats/)
explains that reconstructing the image requires a substantial GDI implementation.
No compatible implementation or complete public specification was found.
The proprietary reference decoder is `GDICOD97.DRV`. It was recovered and
inspected statically. Native frame rendering remains unverified.

The [sample archive](https://samples.ffmpeg.org/V-codecs/CGDI/) lists Resistance.avi
and publishes MD5 b7ac0f7185f5ac815374966401ad787a. The downloaded file matches that
checksum; decoded pixels are not verified.

## Record envelope

The following is the documented envelope, interpreted as little-endian Windows
integers. The wiki does not state the byte order; little-endian framing was checked against
Resistance.avi: with ffprobe's packet offsets and sizes, all 484 nonempty video packets split into
exactly 17,495 complete records with no remainder.
A frame is treated as a concatenation of records without extra alignment:

| Offset | Size | Meaning |
| --- | ---: | --- |
| 0 | 4 | Unsigned record length, inclusive of the entire header |
| 4 | 2 | Unsigned drawing command identifier |
| 6 | 4 | Unsigned elapsed recording time in milliseconds |
| 10 | length - 10 | Command arguments, preserved verbatim |

The capture routine at `GDICAP97.DRV` address `1000:45c2` stores the difference
between `timeGetTime()` and the recording's saved base clock at byte 6. It
rounds up an odd argument size when calculating the record's inclusive length.
The original recorder thereby emits even-sized records, with any padding
included in the length. Timestamps are nondecreasing over all 17,495 commands
in Resistance.avi, from 2 to 85,669 ms. Within a packet the replay dispatch
uses command order without reading the elapsed time.

## Original driver and replay

Extract `ValuPack/MSCam/camcordr.exe` from the
[Office 97 Professional disc](https://archive.org/details/microsoft-office-97-professional_202502).
Its embedded Quantum cabinet can be extracted without running the installer.
The INF records version `96.0.34.14` for `gdicod97.drv` and `gdicap97.drv`.
Both are 16-bit Windows NE drivers. `gdicod97.drv` hashes to SHA-256
`4e1d8f28f840f67a24c721d25c9a006b714affc284bdc51ce3e972302bb05693` and MD5
`c9874806d163304474ae16530b8e057e`. The capture driver `gdicap97.drv` hashes to
SHA-256 `1cf45bbe131c85a0d1b57fdad6c81084cf920fb6238fb62fbaa27b0c8244518e`.

Headless Ghidra imports the NE driver as segmented x86. Its `DRIVERPROC` at
`1000:0810` dispatches `ICM_DRAW_BEGIN` (`0x400f`) into drawing-state setup.
`ICM_DRAW` (`0x4021`) then invokes the command replay at `1000:0fca` using the
destination DC. The ordinary `ICM_DECOMPRESS` message does not enter that loop.
A native comparison should use the draw interface and capture the resulting DC.
For encoding, the installation contains a separate `GDICAP97.DRV` capture
component. The decompressor's compression messages do not drive that recorder.

The replay loop advances by the little-endian 32-bit record length and dispatches
the 16-bit command at byte 4. Selected command layouts below follow the argument
reads in that loop. The original AVI contains 37 distinct opcodes. All listed
record sizes match every instance of the respective code in that sample.

| Code | Wire arguments starting at byte 10 | Record bytes | Records |
| ---: | --- | ---: | ---: |
| `0x05` | Signed `x`, `y`, then pen object ID. Select the pen, draw a line from the current point, then restore the selected object. | 16 | 1036 |
| `0x06` | Signed `x`, `y`. Set the current point. | 14 | 458 |
| `0x0a` | Signed left, top, right, bottom for `DrawFocusRect`. | 18 | 17 |
| `0x12` | Signed left, top, right, bottom, then brush ID and pen ID for `Rectangle`. | 22 | 27 |
| `0x13` | Signed left, top, right, bottom, ellipse width and height, then brush ID and pen ID for `RoundRect`. | 26 | 53 |
| `0x3e` | One word for the polygon fill mode. | 12 | 1 |
| `0x3f` | Object ID and packed 16-bit `LOGBRUSH` fields: style, 32-bit `COLORREF`, hatch. | 20 | 267 |
| `0x42` | Object ID and packed 16-bit `LOGPEN` fields: style, width `x`, width `y`, 32-bit `COLORREF`. | 22 | 69 |
| `0x49` | No arguments. Discard replay DC, clip and temporary bitmap state and return from replay. | 10 | 1 |

The object IDs and scalar arguments in this table occupy 16 bits unless a
different width is stated. In the AVI corpus, every `0x05` pen ID resolves to
a preceding `0x42`, and the two object references in every `0x12` and `0x13`
resolve to a preceding `0x3f` and `0x42` in the specified order. Object lifetime,
replacement and stock-object variants still need a native replay comparison.

### Inline DIB commands

Capture and replay agree on the following record offsets. `0x1a` calls
`SetDIBitsToDevice` and `0x1b` calls `StretchDIBits`. Neither command occurs in
Resistance.avi. These layouts have static evidence from both original drivers
and still require a renderer oracle.

| Field | `0x1a` offset | `0x1b` offset |
| --- | ---: | ---: |
| Destination `x`, `y`, width, height (four 16-bit words) | 10 | 10 |
| Source `x`, `y` (two 16-bit words) | 18 | 18 |
| First scan and scan count (two 16-bit words) | 22 | — |
| Source width and height (two 16-bit words) | — | 22 |
| Raster operation (32-bit) | — | 26 |
| Colour usage (16-bit, recorder writes 0 for RGB colours) | 26 | 30 |
| `BITMAPINFOHEADER` (40 bytes) | 28 | 32 |
| Palette (four bytes per `biClrUsed` entry) | 68 | 72 |
| DIB samples | `68 + 4*biClrUsed` | `72 + 4*biClrUsed` |

The capture driver stores palette bytes inline and fills in the default palette
entry count when necessary. The replay driver uses the stored `biClrUsed` to
locate the samples. For RGB24 with an empty palette, the bitmap rows can follow
the 40-byte DIB header directly. A writer must verify unscaled and stretched
rectangles, signed orientation, indexed palettes and bitmap compression with
files accepted by the original draw driver.

The inspection reader exposes record slices without allocating from the declared
length or interpreting arguments. Unknown commands are inspectable, not executable.
No trailing bytes, short headers or lengths below ten are accepted.
An empty packet yields no records; this is a parser contract, not a claim that
the vendor treats an empty frame as a repeat.

## Observable behaviour

- Given two complete records, when inspected, then their identifiers and exact
  header/argument bytes are returned in order and the reader reaches the end.
- Given a length smaller than the header, larger than the remaining packet, or a
  truncated header, when reading, then InvalidDataException is raised without
  advancing past the malformed record.
- Given an unknown command identifier, when inspecting, then the original bytes
  are retained, not skipped or executed.
- Given an AVI with CGDI in biCompression, when demuxed, then the generic AVI
  path preserves the tag, BITMAPINFOHEADER and packet bytes. No special-case
  mapping is required. Asking the registry for pixels must still refuse CGDI.
- Given a raw image, there is no registered CGDI encoder. Serializing guessed
  drawing commands would not establish compatibility.

## Real-file framing gate

The opt-in NUnit test `CgdiRealSampleTests.EveryPacketHasCompleteCommandRecords`
takes `CGDI_SAMPLES` as a directory containing the original Resistance.avi.
Use the [FFmpeg archive](https://samples.ffmpeg.org/V-codecs/CGDI/) or
[its MPlayer mirror](https://samples.mplayerhq.hu/V-codecs/CGDI/).
The test checks the published MD5 before demuxing, requires a CGDI video
stream, reads every nonempty packet and reports the observed command counts.
A malformed envelope fails with the packet number and byte offset. The
test requires at least one record and does not silently skip failed packets.
This checks framing only, not rendering or the vendor's handling of empty
packets. It is explicitly opt-in because the source AVI is not redistributed.

The original Microsoft support article
[KB161093](https://legacyupdate.net/kb/article/161093/off97-error-opening-camcorder-.avi-file-in-media-player)
identifies the driver. Historical [MPlayer codec notes](https://wiki.multimedia.cx/index.php/User:Compn)
list BGR32, BGR24 and BGR15 as attempted output formats but report an image
loading failure; these are leads, not confirmed output capabilities.
[Compatibility notes](https://wiki.multimedia.cx/index.php/Category_talk:Video_FourCCs)
suggest using Windows 95/98 if a modern VfW harness fails. The oracle must
first be demonstrated to work on a legally obtained original installation.
Capture the stream format, packet order, frame sizes and top-down tightly
packed BGR24 output from the draw target, recording the driver version and
output hashes.
Do not infer command layouts solely from GDI function signatures: the
serialized argument order and graphics state may differ.

## Unresolved

The remaining arguments, bitmap compression, object lifetime,
device context, clipping, raster operations, font selection, text rasterization,
mapping modes, keyframe/reset behaviour, repeat frames, valid dimensions and
output pixel depths require further binary investigation. MOV sample-description
semantics are not established. The inspection reader is not a video decoder or
encoder and must not enter the codec registry or its support counts.

Before registering a decoder, recover the argument schemas and state transitions
from GDICOD97.DRV and capture frame-by-frame BGR24 oracle vectors for the corpus.
Before registering an encoder, establish a command sequence accepted by that
decoder and verify its reconstructed pixels independently. Viewer playback,
saving and conversion remain unsupported.
