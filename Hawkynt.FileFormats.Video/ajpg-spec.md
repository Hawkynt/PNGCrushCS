# AJPG camera Motion JPEG (#1423)

## Sources and scope

- Rung 1: Jack Dunford's [FFmpeg decoder proposal, 24 April 2026](https://www.mail-archive.com/ffmpeg-devel@ffmpeg.org/msg188776.html), LGPL-2.1-or-later, for the four-plane legacy SOF layout and the Annex K table fallback (notice beside the codec). The [MultimediaWiki page](https://wiki.multimedia.cx/index.php/AJPG) is description only.
- Rung 2: static analysis of the vendor decoder `aoxdxipl.ax` ("Aox Video Decompressor", 135 680 bytes, MD5 c0c417f10a895f3dbed435e9b69d5240) for the camera header, table rules, end of scan and colour filter layout. Only behaviour was taken from it, written down here first; no code or identifiers.
- Oracle: the same DLL run as a black box through a Video for Windows `ICDecompress` host under Wine, decoding packets to BGR24. The binary is not committed.
- Corpus: [samples.ffmpeg.org/V-codecs/AJPG](https://samples.ffmpeg.org/V-codecs/AJPG/) (`640ajpg.avi`, `jackoff1.avi`) and one further 640x480 camera clip. Used locally only.

## Packet layout

A camera packet is a 12-byte little-endian picture header followed by a JPEG stream without EOI:

| Offset | Size | Meaning |
|---|---|---|
| 0 | 2 | header length, 12 (the vendor also accepts 8; anything else is error -4) |
| 2 | 2 | mode: 3 at 640x480, 1 at 320x240 in the corpus |
| 4 | 2 | width |
| 6 | 2 | height |
| 8 | 4 | camera fields (0 or 8 in the corpus); not used by the decoder |

The JPEG: SOI, APP1 `EPJPGBYR` (15 bytes; byte 14 is 1 at VGA, 0 at QVGA), DQT, a legacy SOF0 declaring the full picture with four 8-bit components sampled 2x2, APP2 `JPGBYR` (per-frame counters, ignored), SOS naming tables 0, entropy data, then fill bytes and unrelated trailing bytes. There is no DHT and no EOI.

## Decoding rules (from the vendor decoder)

- A leading prefix before SOI is skipped. Without SOI the packet is refused.
- The scan ends at the first marker other than RSTn that follows `FF` fill, or at the packet end; trailing bytes after it are ignored. EOI is not required.
- APP1 and APP2 are not read. The colour filter layout is fixed: the four planes, woven in raster parity order, form a BGGR mosaic (the vendor starts its RGGB walk one row and one column in).
- Without DHT every block uses Huffman table 0, the T.81 Annex K luminance DC and AC tables. Components 1 and 2 (the two greens) use quantisation table 0; component 3 uses component 0's table. SOS table selectors are not consulted.
- An ordinary JPEG (with DHT and no four-plane Bayer layout) decodes as Motion JPEG.
- Refused by name: precision other than 8, sampling other than the documented layouts, missing entropy data, frames above 64 Mi pixels.

The vendor renders its picture horizontally mirrored and one pixel off (its pixel (x, y) is our (x + 1, y + 1) after mirroring), interpolates green with a median of four and uses an MMX AAN IDCT. This decoder keeps the unmirrored picture and the shared bilinear demosaic, so it is not bit-exact.

## Writer

Writes key frames only: RGB input is sampled to BGGR, split into four parity planes, coded as baseline 8-bit DCT at quality 85 with Annex K tables and no DHT, wrapped as a camera packet: 12-byte header (mode 3 at 640x480, else 1), APP1 `EPJPGBYR` with the VGA byte, DQT, legacy SOF0, SOS, EOI. The vendor's MCU loop covers whole 16x16 blocks only, so width and height must be multiples of 16; anything else is refused.

## Verification

- Real files against the vendor decoder, every non-empty frame, interior pixels aligned as above: `640ajpg.avi` 130 frames, mean absolute difference 0.95, 99th percentile 5, 99.9th 18, maximum 44 (edges of saturated detail); `jackoff1.avi` 218 frames, mean 0.89, 99th percentile 3, maximum 30. These runs need the vendor DLL and samples and are not part of CI.
- Writer: synthetic frames from our encoder decoded by the vendor; the vendor's native samples match the input within 2 (red, green) and 6 (blue) levels and our own decoder within 1 level. A 32x16 vendor output is committed as a captured vector in the tests with the packet that produced it.
- The FFmpeg proposal is checked opt-in (`AJPG_FFMPEG_ORACLE=1`); it outputs the stored mosaic as `bayer_rggb8` without reinterpretation.

## Remaining

Bit-exact vendor rendition (mirror, offset, median green, MMX IDCT) is not reproduced. Camera header fields at offset 8 and the APP2 counters are not understood and are written as zero. The 8-byte header variant is accepted on the vendor's word but not seen in a file.
