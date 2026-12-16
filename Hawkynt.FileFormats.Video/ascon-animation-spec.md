# Ascon AN15 animation (issue #1195)

## Evidence and scope

The [MultimediaWiki format description](https://wiki.multimedia.cx/index.php/Ascorn_animation) and the [reverse engineer's notes](https://codecs.multimedia.cx/2025/01/this-month-in-na_game_tool/) describe the container used in Gloriana / Elisabeth I. The independent converter is [NihAV na_game_tool](https://nihav.org/game_tool.html) (format `ascon`, first supported in 0.3.0). The issue identifies its licence as GPL-3.0; do not copy its implementation into LGPL code. No compatible implementation or independently usable sample was found. The 0.6.0 and 0.3.0 source archive downloads were unsuccessful. This document distinguishes published fields from unresolved framing; no oracle result is claimed.

## Container fields

All numeric fields below are little endian. Offsets are relative to the start of their named chunk, including the four-character tag.

| Chunk | Offset | Field |
| --- | ---: | --- |
| AN15 | 0 | Tag AN15 |
| AN15 | 4 | 32-bit size, 64 in the issue's signature |
| AN15 | 12 | 32-bit header size |
| AN15 | 16 | Four-byte version (V0.9) |
| AN15 | 20, 24 | 32-bit video and audio chunk counts |
| AN15 | 32, 36 | 32-bit video and audio index offsets |
| AN15 | 60 | 32-bit frame rate in hundredths of a frame per second |
| BILD | 12 | 32-bit header length (from offset 8) |
| BILD | 16, 18 | 16-bit picture width and height |
| BILD | 20 | 16-bit compression mode |
| BILD | 22, 26, 30 | 32-bit luma and two chroma lengths |
| BILD | 53 | Luma precision for extended headers (5 or 6, zero means 5) |
| SAMP | 12 | 32-bit header length (from offset 8, normally 15) |
| SAMP | 16 | 24-bit sample rate |
| SAMP | 19, 20 | Channel count, sample precision |
| PALT | 16 | 768 bytes of VGA palette followed by a YUV lookup table |
| BPTR / SPTR | 12 | 32-bit entry count followed by 32-bit frame offsets |
| ENDE | 0 | End marker |

The sources give the AN15 size as 64 but enumerate fields through byte 67; the precise outer size convention and any unlisted padding require confirmation. BPTR/SPTR have unusual values (4 and 12) before their count; their offset arrays cannot be traversed as ordinary size-prefixed payloads without additional evidence. Keep these questions open rather than asserting a wire layout unsupported by samples.

## Frame coding

Mode 2 stores packed planar YUV, mode 3 encodes changes and unchanged runs, mode 4 additionally transmits motion references for 8×8 blocks, and mode 16 uses RGB pixel back-references. The palette and lookup table can affect subsequent pictures. The 5/6-bit luma distinction, exact bit order, chroma geometry, signed delta mapping, motion addressing, RGB reference wrap and palette conversion need oracle confirmation before claiming decoded pixels. SAMP carries unpacked PCM. No general-purpose encoder is promised: the issue permits only a simple legal fixture writer.

## Observable behaviour

- Given AN15 and size 64, when probing the first eight bytes, then recognize the signature; a flipped tag or size is not recognized.
- Given a V0.9 header containing the documented fields through byte 67, when inspecting it, then expose the frame counts, index offsets and exact frame rate without parsing frame data.
- Given fewer than 68 bytes, a different version or a zero frame rate, when inspecting the header, then reject it explicitly; no allocation depends on a declared frame count.
- Given a BILD header with a complete declared header length of at least 34 bytes measured from byte 8, when inspecting it, then expose dimensions, mode, plane sizes and luma precision (5 by default, 6 when explicitly stated). Reject an incomplete header, a zero dimension or an unsupported luma precision by name. Do not interpret the sizes as packet boundaries.
- Given a SAMP header with at least 15 bytes from byte 8, when inspecting it, then expose the 24-bit sample rate, channels and bits per sample. Reject zero geometry and an incomplete header. Do not infer the PCM payload length from the ambiguous outer size.
- Given a PALT chunk already bounded by the caller, when inspecting it, then expose its 256 RGB palette triplets (768 bytes) and remaining lookup-table bytes verbatim as memory slices. Reject a wrong tag or fewer than 784 bytes. Do not infer the outer chunk extent, LUT length, VGA scaling or YUV bit ordering from this parser.
- Given BPTR/SPTR at a declared index offset, when reading the entry table, then return the documented absolute offsets and validate their target tags and bounds. Reject impossible counts before allocating or walking any entry; reject pointers outside the file or to the wrong chunk. Do not use the index to infer undocumented packet sizes.
- Given a complete real sample, demux every BILD, SAMP and PALT in file order; report exact per-stream timestamps, retain picture mode and palette association, and check indexed access against the physical chunks.
- Given a truncated final chunk, report a controlled truncation error after delivering the preceding complete packets.
- Given a legal raw/intra fixture, compare its decoded RGB and PCM with `na_game_tool -f ascon input output.avi`; only then claim a verified fixture writer.

The first seven behaviours cover the documented header, palette and index subset. The last three remain acceptance gates for complete support; synthetic header tests are not evidence of valid complete files.
