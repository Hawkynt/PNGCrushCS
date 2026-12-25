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
inspected statically with Ghidra (AGENTS.md rung 2, behaviour only; nothing copied
or transliterated). Native frame rendering remains unverified: it is a 16-bit
driver, which the 32-bit VfW host used as this project's oracle cannot load.
No source code from the vendor or other implementations is incorporated.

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

## Command table (from GDICOD97.DRV)

This extends the selected layouts above to the whole replay switch. The driver
replays each record by calling the Windows 3.1 GDI or USER function named
below. Every drawing command is issued twice, to two device contexts the driver keeps
(the picture and a copy without the recorded cursor, which commands 0x24, 0x25 and 0x47
save, restore and redraw with `BitBlt` raster operations SRCCOPY, SRCAND and SRCINVERT).
Arguments are 16-bit little-endian words `a0, a1, …` starting at record offset 10.
Objects (pens, brushes, fonts, regions, bitmaps, DIB memory blocks) live in a table
indexed by a 16-bit id: the create commands store a new object under id `a0` (deleting
what was there), the drawing commands select objects by id, and 0x22 deletes `a0`.
Coordinates and sizes are signed words in the order the GDI function takes them;
colours are `COLORREF` doublewords (two words, low first).

| id | Operation | Arguments (word index) |
|---|---|---|
| 0x00 | FillRgn | region a0, brush a1 |
| 0x01 | FrameRgn | region a0, brush a1, width a2, height a3 |
| 0x02 | InvertRgn | region a0 |
| 0x03 | PaintRgn | region a0, with brush a1 selected |
| 0x04 | Arc | eight coordinates a0–a7, pen a8 |
| 0x05 | LineTo | x a0, y a1, pen a2 |
| 0x06 | MoveTo | x a0, y a1 |
| 0x08 | Polyline | point count a0, pen a1, points from a2 |
| 0x09 | Chord | eight coordinates a0–a7, pen a8 |
| 0x0A | DrawFocusRect | rectangle a0–a3 |
| 0x0B | Ellipse | rectangle a0–a3, brush a4, pen a5 (order by analogy with 0x12) |
| 0x0C | FillRect | rectangle a0–a3, brush a4 |
| 0x0D | FrameRect | rectangle a0–a3, brush a4 |
| 0x0E | InvertRect | rectangle a0–a3 |
| 0x0F | Pie | eight coordinates a0–a7, brush a8, pen a9 (order by analogy with 0x12) |
| 0x10 | Polygon | point count a0, brush a1, pen a2, points from a3 |
| 0x11 | PolyPolygon | polygon count a0, brush a1, pen a2, per-polygon counts from a3, then points |
| 0x12 | Rectangle | rectangle a0–a3, brush a4, pen a5 |
| 0x13 | RoundRect | rectangle a0–a3, corner a4–a5, brush a6, pen a7 |
| 0x14 | BitBlt | x a0, y a1, width a2, height a3, source x a4, source y a5, raster operation a6–a7 (doubleword), source kind a8 (1 the picture itself, 2 none, otherwise the DIB block a9, drawn with StretchDIBits), brush a10 |
| 0x15 | ExtFloodFill | x a0, y a1, colour a2–a3, fill type a4, brush a5 |
| 0x16 | FloodFill | x a0, y a1, colour a2–a3, brush after them |
| 0x17 | PatBlt | x a0, y a1, width a2, height a3, raster operation a4–a5, brush a6 |
| 0x18 | SetPixel | x a0, y a1, colour a2–a3 |
| 0x19 | StretchBlt | stretch mode a0, then as 0x14 with destination and source sizes; source kind a11, DIB block a12, brush a13 |
| 0x1A | SetDIBitsToDevice | see "Inline DIB commands" |
| 0x1B | StretchDIBits | see "Inline DIB commands" |
| 0x1C | ExtTextOut | x a2, y a3, options a4, clip rectangle a5–a8 (none when all 0), string length a9, has-spacing a10, font a11, then the string and its spacing array |
| 0x1D | TextOut | x a2, y a3, string length a4, font a5, string from a6 |
| 0x1E | DrawText | rectangle, format, font, string |
| 0x1F | TabbedTextOut | position, tab stops, font, string |
| 0x20 | window frame (USER `FastWindowFrame`) | rectangle, frame size, brush |
| 0x21 | palette: SetSystemPaletteUse, CreatePalette, SelectPalette, RealizePalette | palette entries |
| 0x22 | delete object | id a0 |
| 0x24, 0x25 | restore the area under the cursor, clear the clip region | — |
| 0x33 | SetMapMode | mode a0 |
| 0x34 | SetWindowExt and SetViewportExt | a0–a1, a2–a3 |
| 0x35 | SetViewportOrg | x a0, y a1 |
| 0x36 | SetWindowOrg | x a0, y a1 |
| 0x37 | SetBkMode | mode a0 |
| 0x38 | SetBkColor | colour a0–a1 |
| 0x39 | SetROP2 | mode a0 |
| 0x3A | SetTextColor | colour a0–a1 |
| 0x3B | SetTextAlign | mode a0 |
| 0x3C | SetTextJustification | a0, a1 |
| 0x3D | SetBrushOrg | x a0, y a1 (the cursor-free copy gets x−1, y−1) |
| 0x3E | SetPolyFillMode | mode a0 |
| 0x3F | CreateBrushIndirect | id a0, LOGBRUSH a1–a4 |
| 0x40 | CreateFontIndirect | id a0, LOGFONT from a1 (five words, eight bytes, 32-byte face name) |
| 0x41 | CreatePatternBrush / CreateDIBPatternBrush | id a0, bitmap or DIB block a4 |
| 0x42 | CreatePenIndirect | id a0, LOGPEN a1–a5 |
| 0x43 | store a DIB memory block | id a0, the rest of the record (record length − 12 bytes) |
| 0x44 | create a region from the record and select it as the clip region when a1 ≠ 0 | id a2, region data |
| 0x46 | CreateDIBitmap | id a0, BITMAPINFOHEADER from a1, bits after it |
| 0x47 | draw the cursor (save the area under it, then mask and image blits) | — |
| 0x48 | start of the recording: palette and device set-up | — |
| 0x49 | end of the recording: everything deleted | — |
| 0x4A, 0x4B | delete and reset objects and the clip region | — |

Every command id in Resistance.avi is in this table (0x05, 0x06, 0x0A, 0x10, 0x12–0x14,
0x17, 0x19, 0x1C, 0x1D, 0x21, 0x22, 0x24, 0x33, 0x35–0x44, 0x46–0x4B). Ids 0x07, 0x23 and
0x26–0x32 are not handled by the driver. The replay switch does not read the elapsed
time at offset 6; it tests bit 11 of the word at offset 2 (the high word of the record
length) to reset a driver flag. The brush-then-pen order of 0x10, 0x12 and 0x13 matches
the corpus: every such reference resolves to a preceding 0x3F and 0x42.

What this does not give: the pixels. The driver delegates every operation to the
GDI of the machine it runs on, including text drawn with the recording machine's
fonts (ExtTextOut, TextOut, DrawText, TabbedTextOut with LOGFONTs naming fonts such
as those of Windows 95), stock objects and the system palette. A decoder therefore
needs a GDI rasterizer with Windows 3.1/95 semantics and the fonts, and its output
cannot be checked: no 16-bit VfW host is approved for this project and the 32-bit host
cannot load the driver.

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

The exact layouts of the variable-length commands (0x11, 0x1E, 0x1F, 0x21, 0x44),
bitmap compression, object lifetime, clipping, raster operations, font selection,
text rasterization, keyframe/reset behaviour, repeat frames, valid dimensions and
output pixel depths require further binary investigation or a native replay
comparison; text rasterization depends on the recording machine's fonts. MOV sample-description
semantics are not established. The inspection reader is not a video decoder or
encoder and must not enter the codec registry or its support counts.

The argument schemas are now recovered (above). Before registering a decoder, a GDI
rasterizer for these operations is needed (Wine's LGPL DIB engine, `dlls/win32u/dibdrv`,
is a rung-1 candidate), together with the recording machine's fonts for text, and
frame-by-frame BGR24 oracle vectors for the corpus from GDICOD97.DRV run in a 16-bit
VfW host.
Before registering an encoder, establish a command sequence accepted by that
decoder and verify its reconstructed pixels independently. Viewer playback,
saving and conversion remain unsupported.
