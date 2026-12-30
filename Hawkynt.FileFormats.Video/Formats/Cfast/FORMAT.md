# Disney Animation Studio CFAST (.cft)

Container contract for [#1244](https://github.com/Hawkynt/PNGCrushCS/issues/1244).
This is a read-only container; the issue's explicit writing policy takes precedence
over its generic muxing checklist. CFAST picture decoding is separate from demuxing.

## Evidence and provenance

- [ArchiveTeam's CFAST layout](https://fileformats.archiveteam.org/wiki/CFAST_Disney_Animation_Studio)
  (CC0) describes the header, independently compressed bitplanes, palette and colour
  cycling records, including the LOCK signature.
- [Librempeg demuxer](https://github.com/librempeg/librempeg/blob/master/libavformat/cfast.c)
  and [decoder](https://github.com/librempeg/librempeg/blob/master/libavcodec/cfast.c)
  (actual file headers: GPL-3.0-or-later, incompatible for copying into LGPL).
  Sourcing rung 2: derive byte layout and expected behavior, no source conversion.
  The demuxer supports GUCF/STDY and supplies one video stream at 15 fps.
- [Public sample index](https://sembiance.com/fileFormatSamples/video/disneyCFAST/)
  lists CFT files including MICKEY.CFT, PLUTO.CFT and 2LEGRUN.CFT. The binary
  corpus and its redistribution terms have not been verified. Tests use original
  constructed bytes, not copyrighted animation samples.

## Wire layout

All multi-byte numbers are big endian. Offsets below are relative to the start
of their structure.

| File prefix | Meaning |
| --- | --- |
| 4 bytes | ASCII GUCF, STDY or LOCK |
| STDY/LOCK only: u16 + that many bytes | Copyright/description text; encoding unspecified |

The bitmap header follows immediately:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | Raster width (positive, representable as Int32) |
| 4 | 4 | Raster height (positive, representable as Int32) |
| 8 | 4 | Amiga screen width |
| 12 | 4 | Amiga screen height |
| 16 | 1 | Bitplane count, 1–5 |
| 17 | 6 | Two RGB triples for palette indices 0 and 1 |
| 23 | 1 | Length N of opaque extension |
| 24 | N | Extension bytes |
| 24 + N | 4 | Declared frame count |

The bytes from offset 16 through the end of the extension are codec private
data, in their original order. The file prefix and the first 16 bitmap-header
bytes are container private data (including original signature, description
and screen geometry). One video stream is exposed with canonical tag GUCF,
codec ID cfast, and original signature as handler; bit depth is the plane
count. Frame rate 15/1 and time base 1/15 are the reference player's default,
not a measured field in the header.

For each declared frame, in order:

* For each bitplane: u32 compressed byte length and exactly that many bytes.
* u8 count P, then P RGB triples (3 × P bytes).
* u8 count C, then C colour cycling records of 44 bytes each (indices,
  control fields, rate and a 32-byte index list).

The entire contiguous frame, including the length and count fields, is the
coded packet. The demuxer does not decompress RLE or interpret palette cycling.
A frame has ordinal PTS/DTS (starting at zero), duration 1 and is independently
coded. No stored seek index or additional media stream is documented.
The frame count delimits the packet walk; any remaining bytes are possible
exposure-sheet metadata of unspecified structure, not another frame. They
remain in the original file buffer and are not interpreted.

## Observable behavior

- Given a valid GUCF, STDY or LOCK header and complete frames, when detected
  and demuxed, then exactly the declared stream and frame packets are returned
  with byte-exact palette and cycling data, configuration and ordinal timing.
- Given a damaged signature, when probed, then CFAST does not claim it.
- Given incomplete header fields or out-of-range dimensions/planes, when
  opened, then an InvalidDataException is raised.
- Given a truncated plane, palette or cycle block, when enumerated, then all
  earlier complete frames are delivered and the incomplete frame raises
  InvalidDataException; lengths never cause allocation or out-of-bounds reads.
- Given a request to read an absent stream, then no packets are returned.
- Given CFAST as a mux destination, then the registry does not advertise a
  writer; generating new files, packet-copy remux to CFAST, SEC files,
  exposure-sheet interpretation, and frame/cel decoding are not supported here.

## Oracle validation

Compare GUCF and STDY with a Librempeg build using
`ffprobe -f cfast -show_streams -show_packets -show_data input.cft`.
For picture decoding use
`ffmpeg -f cfast -i input.cft -f framemd5 -pix_fmt rgb24 out.framemd5`
with a Librempeg build. The fresh authoring results below identify display and palette differences. LOCK is documented by ArchiveTeam and requires a native specimen.
The NUnit ExternalTool tests compare stream metadata, timestamps, key flags and
SHA-256 packet hashes with that command when LIBREMPEG_FFPROBE names a
Librempeg ffprobe executable. Set CFAST_SAMPLES to a local CFT corpus to enable
real-file comparisons. A viewer test verifies recognition and the absence of a
write target. Corpus-wide comparison and managed viewer playback remain to be verified.

## Picture authoring

Use a positive raster with indices within the selected 1–5 bitplanes. For each frame, emit the planes from the least significant palette-index bit to the most significant. In each plane, traverse the 16-pixel columns from left to right, then every row from top to bottom within a column. Each row contributes one big-endian word. Bit 15 is the leftmost pixel of that column. Zero-pad the last word when width is not divisible by 16.

Encode each column separately. A signed big-endian 16-bit control of 0 through 32767 copies the next `control+1` literal words. A control of −1 through −32768 takes one following word and emits it `1-control` times. Flush runs at column boundaries and emit exactly `height` words per column. A repeated pair saves two bytes against a two-word literal. Short isolated words can be grouped into literals. Prefix each complete plane by its compressed byte length. No predictor or prior frame is needed.

Keep the header screen size as metadata. GUCF carries no description. STDY carries a byte count and raw description bytes. Preserve the header palette and opaque extension. In native remuxes also carry the declared palette count, palette bytes, complete 44-byte cycle records and suffix after the last frame. Within a cycle record the low and high palette indices occupy offsets 0 and 1, the next six bytes are opaque, the BE u32 rate is at 8 and the 32-byte list at 12. The timing units, direction and relationship between range and list are unverified. For fresh files without cycling write a zero count. Extension bytes and the exposure-sheet suffix require additional evidence for semantic editing.

### Player compatibility

| Target | Fresh palette layout | Geometry verified |
| --- | --- | --- |
| Librempeg | Header entries 0 and 1 stay fixed. Frame triples start at 2. Use `2^planes-2` triples for a complete palette including the header. | GUCF and STDY, 64 × 24 with 1–5 planes, and GUCF 320 × 200 with four planes. |
| FLICK V.BC04 VGA | Frame triples start at 0. Write a complete per-frame palette including the first two colors. Each VGA component uses the top six bits of the stored byte. | GUCF and STDY, 320 × 200 with four planes. |

The Librempeg decoder writes mirrored pixels into its aligned canvas and signals a horizontal flip in side data. Applying the flip reconstructs aligned pictures. The 17 × 12 fixture demonstrates a decoder crop issue. After flipping it displays the last two source columns followed by 15 zero-index columns. Keep widths divisible by 16 for this compatibility target. A managed decoder can instead read forward and crop the final word to the logical width. The pinned Librempeg build also exchanges red and blue in its expanded palette. Its CLI `bgr24` output matches the stored RGB component order. Keep the written palette in RGB order.

In FLICK, the file with 14 frame triples overwrote indices 0 through 13 and left the last two black in the tested DOSBox session. A second fixture with 16 triples produced the expected four-plane indexed colors across the visible 320 × 200 frame, apart from the mouse cursor. The VGA capture expands each six-bit component `q` as `(q << 2) | (q >> 4)`. FLICK rejected a synthetic LOCK file with the same layout as the accepted STDY. Librempeg probes GUCF and STDY. A native LOCK specimen is needed to validate that profile.

### Reproducible CFAST fixtures

For the 64 × 24 two-frame files, let x and y be the zero-based pixel coordinates, f the frame index, and `r = y - y%4` when `y%4 < 2` or y otherwise. Set each index to `((x + 3*r) XOR (x/7 + 11*f)) & ((1<<planes)-1)`, using integer division. This supplies both literal and repeat records. Use screen size 320 × 200, header palette `00 10 5c f0 c8 44`, and frame component byte i equal to `4*((17*i + 11*f) mod 64)`, with i measured from the first frame triple. GUCF has no extension or cycles. STDY has description ASCII `Independent fixture`, extension `01 02 03 04 ab`, and one cycle record with low 0, high `min(3, (1<<planes)-1)`, six zeros, rate 250, and indices 0–31. Librempeg demuxes those cycling bytes, while its decoded output omits cycling.

The independently decoded consecutive raster hashes use `ffmpeg -v error -f cfast -i input.cft -pix_fmt bgr24 -f rawvideo output.raw` on Librempeg revision `c4d572ac239bff330edbf5677f2a46eaeb04fdfb`.

| Planes | Raw raster SHA-256, equal for the two signatures |
| ---: | --- |
| 1 | `0f0ecf54cdfe2d32b2d5d2dac3985dad69e76017abfcbc551830b381d0049353` |
| 2 | `98f14f9cababf5f65499eec7af355a0b59d9be2921b2a1e245b1ee43632aa040` |
| 3 | `61ccfe5e9d2f7061510dac825592126a3ef0925a3718d96a6f814e6565df365c` |
| 4 | `5f9aabecc5a7a9fa6abfa3a201a3bd9ed5860f31338b4769f917fed5bd4fd65f` |
| 5 | `c012225da9c081edf4fd5515c109be04dbe0d36950b0208de12c93e5913885d7` |

For the DOS VGA fixture use the same pixel function at 320 × 200 with four planes, no extension or cycles, a full 16-entry frame palette, and add 3 inside the component formula before reduction modulo 64. Use description ASCII `Full VGA palette` for STDY. Play with `FLICK -VGA -s1 -a -c NATIVE.CFT` in DOSBox. GUCF and STDY showed 63,934 matching pixels in each 64,000-pixel first picture, with the 66 differences confined to the cursor overlay. The GUCF and STDY file SHA-256 values are `22510ee6d50b8c704ef2c0425b4016dc9273133c40d1b8855e7d37e4e836ead8` and `d3a7c85d5650c38d8b0c55eda1b74d171e824cfa58e8008e87a90577bf665f79`. FLICK.EXE SHA-256 is `b306a31ff1936a87c41d827fa0c5def2b8695bfa1ae1a72ef5ff84b17069a284`. [DOS FLICK player archive](https://fileformats.archiveteam.org/wiki/CFAST_Disney_Animation_Studio#Software).
