# Ascon SKS (Patrician II) — SK10 container

The verified profile uses a little-endian SK10 index and independent 8-bit, three-component Huffman JPEG 4:2:0 frames. Store the two chroma components in Cr, Cb order. The terminal index record contains an absolute end offset and the fixed word `0xCDCDCDCD`. NihAV Game Tool 0.6.0 decoded fresh files to the expected colors, geometry, rate and frame count.

## Byte layout

| File offset | Bytes | Field |
| ---: | ---: | --- |
| 0 | 4 | ASCII `SK10` |
| 4 | 4 | Width, unsigned, positive and a multiple of 4 |
| 8 | 4 | Height, unsigned, positive and a multiple of 4 |
| 12 | 4 | Integer frames per second, 1 through 30 |
| 16 | 4 | Frame count N, 1 through 10,000 |
| 20 | 12 | Opaque header bytes |
| 32 | 8 × N | One unsigned 32-bit absolute file offset and one unsigned 32-bit byte length per frame |
| 32 + 8 × N | 4 | Unsigned absolute end offset, at least the last frame offset plus its byte length |
| 36 + 8 × N | 4 | Terminal word `0xCDCDCDCD` |
| At each indexed offset | Indexed length | One JPEG packet, starting with `ff d8` |

Set the first fresh packet offset to `40 + 8 * N`. Write the packets contiguously in index order and set the end field to the resulting byte length. Set the 12 opaque bytes to zero in fresh files. A repacker can preserve those bytes and the original inter-packet data and post-packet suffix. Existing packets may start after the previous packet end. The oracle read offsets with odd byte alignment and consumed the indexed windows in order. It rejected overlapping entries and offsets relative to the payload start. Every start offset is less than `0x80000000`. Each JPEG packet length is greater than zero and less than `0x01000000`. Check table and offset arithmetic before allocating or seeking, and check each indexed end against the actual input.

The end field is validated independently of physical EOF by the oracle. A file with an end value 17 bytes beyond physical EOF produced the same pictures as the contiguous fixture. A file with 13 trailing bytes and the end field at the end of the last JPEG also produced the same pictures. Preserve an original end value in a layout-preserving repack. A compact repack can recompute it for the new layout. No frame references a predecessor. Emit one video stream, one tick per frame at a time base of `1/fps`, with sequential timestamps and all frames marked as keyframes.

## JPEG authoring

- Use 8-bit sequential Huffman JPEG with all needed quantization and Huffman tables in the packet. Baseline `SOF0`, a single interleaved full-band scan, standard component IDs `1,2,3`, and sampling factors `2×2,1×1,1×1` form the tested fresh profile. End each fresh frame at JPEG EOI. Keep its SOF dimensions equal to the container dimensions, including when a partial MCU is coded at an edge.
- Supply JPEG component slots in the order Y, Cr, Cb. To author from RGB, first derive the luma and chroma according to the reader color transform being targeted. Supply the intended Cr values to the second slot and Cb to the third, then downsample and encode normally for 4:2:0. A native packet repack preserves the scan and application markers verbatim.
- Standard and optimized Huffman codes and different quantization tables decoded successfully. The oracle also accepted the same scan with an 8-bit `SOF1` marker, and accepted default Huffman tables omitted from an otherwise standard baseline packet. A baseline packet with three bytes following EOI decoded identically. These are pass-through cases. Use complete baseline frames with explicit tables for fresh files.
- Progressive scans and positive restart intervals were rejected. In the oracle, grayscale produces non-neutral RGB and 4:2:2 or 4:4:4 packets with varying chroma produce wrong spatial colors. The oracle converts both chroma planes at a fixed 2×2 sample scale. These inputs are outside the verified interoperable authoring profile.

NihAV expands chroma by nearest sample and applies a full-range YUV matrix after exchanging the slots. Center Cb and Cr by subtracting 128. Its red increment is `trunc(1.13983 * Cr)`, green is `trunc(-0.39465 * Cb) + trunc(-0.5806 * Cr)`, and blue is `trunc(2.03211 * Cb)`. Add each increment to Y and clamp to 0 through 255. This is the oracle conversion. The current managed SKS wrapper applies the JPEG YCbCr matrix after the same swap. For the first pixel of the canonical fixture, NihAV yields `(63,143,216)` while standard JPEG YCbCr yields `(47,153,205)`. Validate the slot order in the coded planes, or normalize the output conversion explicitly before an RGB equality comparison. Original game playback is needed to choose a native RGB matrix and interpolation policy.

## Metadata and preservation

All 12 header bytes at offset 20 are carried opaquely. Changing them from zero to `01 02 03 04 05 06 07 08 09 0a 0b 0c` did not change NihAV's output. JFIF density, an EXIF orientation entry, an opaque APP2 payload and a COM marker were accepted in a partial-MCU packet. The oracle skips these markers and does not apply the EXIF rotation. Preserve unknown JPEG APP segments, comments, indexed bytes after EOI, inter-packet bytes and file suffixes in a layout-preserving rewrite. The container has no identified title, artist, audio, palette or subtitle fields.

## Independent verification

NihAV Game Tool 0.6.0 was used as the separate SKS decoder. The source archive SHA-256 is `39a6174a20104c2d2065f37b304253aaf3393aa724b1c153ab374b5711cb3845`. The tested executable SHA-256 is `03f75e4364c27a8dc77edf990f492b32822df559f6ff8f4d2aa03f62258e44bc`. The decisive source sections are `src/input/decoders/sks.rs` for the index and slot order, and `src/input/util/jpeg.rs` and `src/input/util/yuv.rs` for the oracle output conversion. NihAV is GPL-3.0 source used as a rung-2 oracle. JPEG can use the existing encoder and its supported standard coding as a rung-1 building block. [NihAV Game Tool release](https://nihav.org/game_tool.html) [SK10 field background](https://wiki.multimedia.cx/index.php/Ascorn_SKS) [Author's component-order observation](https://codecs.multimedia.cx/2025/12/these-weeks-in-na_game_tool/).

| Fixture | Dimensions, frame rate, count | SKS SHA-256 | Oracle RGB24 SHA-256 |
| --- | --- | --- | --- |
| Canonical contiguous | 32 × 16, 25, 3 | `2750240aba21b22716ca9f016362e1c36fe9ca720b4068fb580db3a233b63941` | `5699301d648ff1509b14812fff4b625fe9c66173c9acdd1d7747255b82b6fd02` |
| Gapped, nonzero reserved bytes, end beyond physical EOF | 32 × 16, 30, 3 | `76728963a57a3616569c72e3aa2bcdb47d7bbf48e0921c0368ed0deab0d5cf90` | `5699301d648ff1509b14812fff4b625fe9c66173c9acdd1d7747255b82b6fd02` |
| End field before physical EOF | 32 × 16, 25, 3 | `5a97a14a4ed30df574ef83e4b1cd7c00c2f38b216a606f248c4cc0947c2a5309` | `5699301d648ff1509b14812fff4b625fe9c66173c9acdd1d7747255b82b6fd02` |
| Repeated frame at minimum rate | 4 × 4, 1, 2 | `49184fdbf98d42d8e9b0adf6269b9dde1f66c2bcc8079b1e629e87bc15e883c9` | `a8b712328cad05b597b6f97243fdf63cf7b49cb818d3e1f49c6c0cea57fe24d2` |
| Partial MCU with JPEG metadata | 12 × 20, 7, 1 | `91411d39803d2aa375d6da72cda1d4a5274d3cd2be594d74871212bd058360bc` | `e074747200469d9feb4623c677c772a7360822a71cc70c26dcc52017d71e0da0` |
| Frame-count ceiling | 4 × 4, 30, 10,000 | `60d915eedc286a8310fcc2081041a150321a0d62ca4b139d0c41a8cf1639eeca` | `2c8f132d580ad9a21943cd9c0f9b7366eb7447fec977672fec067a925343df70` |

For the 32 × 16 canonical fixture, use the left color for columns 0 through 15 and the right color for columns 16 through 31 on every row. Each tuple is `(Y, Cr, Cb)` in the stored component order. Pillow 13.0.0 with libjpeg-turbo 3.2.0 generated the JPEG packets by taking these triples as direct component data in `YCbCr` mode and saving with 4:2:0 subsampling. The first, second and third packets are 645, 293 and 638 bytes, at absolute offsets 64, 709 and 1002. Set the end field to 1640.

| Frame | Left | Right | Quality | Huffman optimization |
| ---: | --- | --- | ---: | --- |
| 0 | 127, 71, 172 | 154, 184, 78 | 100 | Off |
| 1 | 141, 172, 80 | 117, 76, 176 | 80 | On |
| 2 | 113, 151, 154 | 84, 102, 107 | 54 | Off |

Compute expected pixels from FFmpeg-decoded JPEG planes using the matrix above. The CLI oracle command is `na_game_tool -ifmt sks input.sks -ofmt avi decoded.avi`. Inspect the count and check for decoder error text as well as the exit status. A deliberately truncated final packet produced the earlier frames and reported unexpected EOF despite returning exit status zero.

The rejected cases were a zero trailer marker, an end field before the last packet end, a big-endian header, payload-relative and overlapping offsets, an offset of `0x80000000`, a size of `0x01000000`, 0 or 10,001 frames, 0 or 31 FPS, a width outside the 4-pixel granularity, a container/JPEG geometry mismatch, a truncated JPEG packet, progressive scans and positive restart intervals. Positive 4:2:0 projection matched every byte of the 32 × 32 chroma-quadrant input against the independent planar comparison. Matching 4:4:4 and 4:2:2 inputs differed in 2,304 and 1,536 RGB bytes respectively.

Set `NA_GAME_TOOL` and `SKS_SAMPLE_DIR` to exercise the optional encoder and original sample tests. The current RGB comparison requires aligning the two color conversions.

## Implementation handoff

The current `SksWriter` emits zero in the terminal slot for fresh files. It also treats the original end field as a required match for the new physical file size. For the verified profile use `0xCDCDCDCD`, support preserving the absolute original end in a lossless structural round trip, and apply the index, frame geometry and rate constraints above. The existing decoder test must account for the differing color conversions. The current header writer can remain the multiplexing layer, with authoring of reversed-chroma 4:2:0 JPEG frames at the codec layer.

Original Ascon application playback, the precise semantics of the 12 header bytes and the original end value, native RGB conversion, and further JPEG modes remain open. The Patrician III depot manifest identifies `Videos/schatz.sks` as a small original sample candidate. Only manifest metadata was inspected. [Steam depot 33571](https://steamdb.info/depot/33571/).
