# Lightning Strike Video packet specification

Issue [#1498](https://github.com/Hawkynt/PNGCrushCS/issues/1498) tracks `LSVC`,
`LSVM` and `LSVX`. The [public codec notes](https://wiki.multimedia.cx/index.php/Lightning_Strike_Video_Codec)
describe an H.263++ picture layer plus wavelet-coded pictures. The checks below
use the original 32-bit `lsvxdec.dll` and three files from the
[Lightning Strike sample archive](https://samples.ffmpeg.org/V-codecs/LSV/).
The DLL has SHA-256 `eb1b6a193a9362a37e731d4f8d35370e162aa55cc47cb753222145133283427e`.

## Checked packet framing

Container video packets begin with five bytes. Byte 1 is the complete packet
type. In the first 256 packets of each file the tested types and boundaries are:

| Type | Meaning and payload | `lsvm.avi` | `lsvx2.avi` | `lsvx.asf` |
| --- | --- | ---: | ---: | ---: |
| `0x01` | First picture. `lsvx2.0\0` occupies bytes 5–12. Picture starts at byte 13. | 1 | 1 | 1 |
| `0x05` | Repeat the previous picture. Packet size is five bytes. | 14 | 2 | 5 |
| `0x08` | Picture starts at byte 5. | 0 | 0 | 6 |
| `0x09` | Picture starts at byte 5. | 241 | 253 | 244 |

All 747 picture starts above carry the 22-bit MSB-first H.263 picture start
code `0x20`. The first five bytes of the initial picture are `78 01 00 00 00`
in `lsvm.avi` and `lsvx.asf`, and `78 01 38 00 00` in `lsvx2.avi`. The public
notes identify bytes 2 and 3 of a `0x78` type-1 header as a start line and fill
colour. In the first picture of `lsvx2.avi`, rows 0–55 and 184–239 were all
black and rows 56–183 contained the decoded image, consistent with the header's
56-line offset and zero fill. Other fill colours and type-1 headers without the
`0x78` marker need their own vectors. Repeat prefixes include both `78 05 00 00 00` and
`ff 05 ff ff ff`. The 21 repeat packets all reused byte-identical pixels from
their immediate predecessor.

## Wavelet header and native entry points

The public syntax assigns picture format 7 to the wavelet extension. It places
a 24-bit big-endian size after the byte-aligned extended picture header.
That size equals the following inner wavelet extent in the archived type-1
and type-8 wavelet pictures. The inner header starts at byte 29 in the tested
type-1 pictures and at byte 21 in the tested type-8 pictures.
Headless Ghidra analysis through REA checked the inner wavelet header at image
VA `0x10012600`. The first four bytes are a little-endian extent including
that header. The routine subtracts five bytes for its one-plane form and seven
for its three-plane form. The remaining header bytes carry one byte per plane
for the depth settings. In the three-plane decode path at `0x10012680`, the
first plane uses full width and height, and the next two use half width and
height and one fewer level. The public notes also describe band parameters and
entropy contexts. Their exact reconstruction and treatment of picture bounds
still need independent pixel comparisons.

The PE image base is `0x10000000`. `DriverProc` at RVA `0x1a80` is the Video for
Windows entry point. Its decompression path was exercised with `ICOpenFunction`,
`ICM_DECOMPRESS_QUERY`, `ICM_DECOMPRESS_BEGIN` and `ICM_DECOMPRESS`. In a
compression-mode handle, `ICM_COMPRESS_GET_FORMAT`, `ICM_COMPRESS_QUERY` and
`ICM_COMPRESS_GET_SIZE` returned `-1` for the tested stream geometry. The DLL
separately exports `EncodeFrame` at RVA `0x108a0`, which calls the internal
wavelet writer at VA `0x10011980`. `DecodeFrame` at RVA `0x108d0` enters the
corresponding reader. `SetVector` at RVA `0x104c0` initializes quantizer settings.

## Native wavelet encoder vector

The original C++ exports encoded a 320 × 240, 8-bit planar YUV 4:2:0 frame with
four luma transform levels and quality 75. In a zeroed encoder context set the
level byte at `0x187`, then little-endian 32-bit width, height and quality at
`0x188`, `0x18c` and `0x190`. Call `SetVector(context)` and then
`EncodeFrame(y, u, v, destination, workspace, context)`. Each input plane
has a pitch equal to its width. The scratch harness used 16-byte alignment,
a separate 1 MiB destination and 4 MiB of workspace. For coordinates `(x,y)`
within each plane, the source
values were `Y = 64 + ((x+y) % 128)`, `U = 112 + floor(x/8)` and
`V = 144 - floor(y/8)`.

The returned wavelet payload was 4,445 bytes with header `5d 11 00 00 00 00 00`
and SHA-256 `2ccf9da8f565286a2ea50c6a30667065036e4bc505cb0e28d2d09a7a91a8d45c`.
The three `cod` markers start at offsets 4162, 4356 and 4442. The direct
decoder consumed all 4,445 bytes. Its maximum absolute errors against the
source were 19 in Y and 1 in U and V.

The first LSVX ASF type-1 packet provided an outer header for the same
320 × 240 geometry. Preserve bytes 0–25 of that packet, write the 24-bit
big-endian value 4445 at bytes 26–28, and append the new wavelet payload. The
resulting 4,474-byte packet has SHA-256
`a5b61df0055fe9a098692099f1326c5effd21af8443ef56ecc85ea4886d71729`.
Sending it to `ICM_DECOMPRESS` with the original ASF stream format succeeded
and produced a BGR24 DIB with SHA-256
`0494c0faf867740ee6eac9860ce378c518f890979dc50db9789a21ba0cd00292`.
This verifies an original-tool packet writer for the tested wavelet case.
The independent managed encoder, inter pictures, optional settings and further
version dialects remain open.

## Native decoder vectors

Run the archived DLL in a 32-bit VfW harness. Feed packets in container order
with the corresponding stream format and keyframe flags. Request positive-height
320 × 240 BGR24 DIBs with a 960-byte stride. Each image is 230,400 bytes in
bottom-up row order. Save every frame, including repeats, without conversion.
The archived DLL produced the following SHA-256 hashes under isolated Wine.

| Input | First frame | First 256 concatenated frames |
| --- | --- | --- |
| `lsvm.avi` | `89ad33ab4a202275c988cb99c7b505bd35d9b4f8e10aabde70a50775a93c4e2a` | `ad5d99b5e62dd21da44d944a36525e044ea683e2ec0ec6c5cf320385aa55ccc3` |
| `lsvx2.avi` | `caac65b74212d52f1350518eedf12c8e0690380825d7fd470127f9b1a6235c22` | `f7c0b82ebf99c5ecefa0da1125ab94b88356cc6417f7aa6e020435d7a7cdf12d` |
| `lsvx.asf` | `2a589ae1f2fa2a6328223ff195a29c9244bec633dca49139f6f231e1d79c0eb2` | `c2103aa15a54643070dd876fba82aa431fa5e0d7b65eeb484b897995e774f9b5` |

The sample SHA-256 values, in the same order, are
`59c099a02851768e266a00745bc3ce5eb13aea6fa5b67708a5b80f6da1c613b2`,
`c8caea2435137d0cd379ca197faaafe252b4bfd3e1631031a83f77ba3e74c0f3` and
`5bc6577b71dc2d43854f6648c1fe7e098a471bd4ac12bd360f393a3395d1dded`.

Given a type `0x05` packet after a decoded picture, the decoder should expose
the previous picture at the new timestamp. Given an initial or ordinary picture
from the three vectors, the decoder should match the native pixels with the
same output layout. Given newly encoded complete packets, the original tool
must reconstruct the intended pictures. These vectors cover one geometry and
two FourCCs. They do not establish the `LSVC` dialect, other settings or full
wavelet or H.263++ reconstruction.
