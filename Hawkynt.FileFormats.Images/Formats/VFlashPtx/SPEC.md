# V.Flash PTX

Issue #780. Textures of the VTech V.Flash console (`.ptx`): a short header and 16-bit texels.
Read and write.

## Provenance

- Rung 1: FFmpeg `libavcodec/ptx.c` (LGPL-2.1-or-later), converted for the header fields the decoder
  uses (data offset, width, height, bits per pixel) and the texel layout. See
  THIRD-PARTY-NOTICE.VFlashPtx.txt.
- Rung 4: MultimediaWiki "V.Flash PTX" for the duplicated size at 0x20/0x22.
- Real files: the 42 PTX files of a V.Flash game disc, decoded with `ffmpeg` n9.1 to rgb24.
  Our decode matches all of them pixel for pixel. The SHA-256 values are committed in
  `VFlashPtxTests`; the test runs when `VFLASH_PTX_CORPUS` names the folder. The files are not
  committed.

## Layout (little-endian)

| Offset | Size | Field |
| --- | --- | --- |
| 0x00 | u16 | data offset (header length); 0x2C in every file seen |
| 0x02 | u16 | 0 |
| 0x04 | u16 | 0 |
| 0x06 | u16 | 0x01E0 in every file seen; kept as is |
| 0x08 | u16 | width |
| 0x0A | u16 | height |
| 0x0C | u16 | bits per pixel, always 16 |
| 0x0E | 18 bytes | zero |
| 0x20 | u16 | width again |
| 0x22 | u16 | height again |
| 0x24 | u16 | unknown, kept |
| 0x26 | u16 | 0x0400 in every file seen (equal to the width there, so ambiguous); kept |
| 0x28 | u32 | unknown, looks like an address; kept |
| offset | | width × height u16 texels, rows top first |

A texel holds red in bits 0–4, green in 5–9 and blue in 10–14. Each 5-bit value is widened to 8
bits by bit replication, as FFmpeg does.

**Bit 15 marks a transparent texel. This is a hypothesis:** FFmpeg ignores the bit. In the game
files it is set on exactly the background texels of every sprite sheet and on nothing else. The
reader gives such texels alpha 0. The writer sets the bit for alpha below 128.

The reader follows the data offset: a longer header is kept as `HeaderPadding` and written back. A
shorter header (at least 14 bytes, as far as FFmpeg reads) is accepted too.

## Detection

`.ptx` is also Pentax raw (`CameraRaw`), which keeps the extension. A PTX file is claimed by content
only when the full 44-byte header is plausible:

- offset 44 to 256;
- words 2 and 4 zero;
- 16 bits per pixel;
- non-zero sides, repeated at 0x20/0x22;
- bytes 0x0E–0x1F zero.

A file with a short header or set reserved words still reads, but is not detected. The legacy PVR
v1 header also starts with a u32 of 44; PvrLegacy rejects PTX by its implausible height word.

## Refused

- Bits per pixel other than 16 (FFmpeg refuses them too; no sample exists).
- Data offsets beyond the file, and texel data shorter than width × height × 2.

## Unverified

- The meaning of 0x06, 0x24, 0x26 and 0x28.
- Files with other header lengths: none were seen.
