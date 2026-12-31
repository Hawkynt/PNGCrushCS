# Advanced Professional Video (APV)

Samsung's intra-only, tile-based professional codec, published as
[RFC 9924](https://www.rfc-editor.org/rfc/rfc9924.html) (Informational, February 2026) and
implemented by [OpenAPV](https://github.com/AcademySoftwareFoundation/openapv) under the Academy
Software Foundation. Codec tag `apv1` (MP4 sample entry), codec id `apv`.

## Sources and sourcing rung

| Part | Source | Rung |
| --- | --- | --- |
| Bitstream syntax, decoding process, tables | RFC 9924, 4 to 9 | 3 (normative text, every clause cross-checked) |
| Scaling, inverse transform, reconstruction, tile walk | FFmpeg `libavcodec/apv_dsp.c`, `apv_decode.c`, `cbs_apv_syntax_template.c` (LGPL-2.1-or-later) | 1, converted |
| h(v) codes, block coefficient syntax, forward transform, quantiser | OpenAPV `src/oapv_vlc.c`, `src/oapv_tq.c`, `src/oapv.c` (BSD-3-Clause) | 1, converted |
| MP4 `apv1` / `apvC` binding | OpenAPV `readme/apv_isobmff.md`, checked against FFmpeg `libavformat/apv.c`, `mov.c` | 1 |

Attribution: `THIRD-PARTY-NOTICE.Apv.txt` beside this file.

## Layout

An **access unit** (a packet here) is `aPv1` followed by PBUs, each a `u32 pbu_size` and a four-byte
header (`pbu_type`, `u16 group_id`, reserved byte). The raw `.apv` file (RFC 9924, Annex A) and an
MP4 sample put a `u32 au_size` in front of each access unit; the containers remove it, so the codec
sees the same packet from either.

| pbu_type | Meaning | Handling here |
| --- | --- | --- |
| 1 | primary frame | decoded; exactly one per access unit, else refused |
| 2 | non-primary frame (another view) | read past; decodable through the internal `DecodeAll` |
| 25, 26, 27 | preview, depth, alpha frame | read past; decodable through `DecodeAll` |
| 65 | access unit information | ignored (RFC 9924, 5.3.3 allows it) |
| 66 | metadata | read past by the decoder; parsed whole by `ApvMetadata` (T.35, MDCV, CLL, filler, user-defined, undefined kept as bytes) |
| 67 | filler | ignored |
| other | reserved | ignored |
| any, reserved byte set | later version | ignored, as 5.3.3 requires |

A **frame** is `frame_header()` — `frame_info()` (profile, level, band, 24-bit width and height,
chroma format, bit depth, capture time distance), an optional colour description (H.273 code points),
optional per-component 8x8 quantisation matrices (raster order), `tile_info()` (tile width and height
in 16x16 macroblocks, optional tile sizes) — then each tile as `u32 tile_size` + `tile()`, then
0xFF filler. A **tile** is a fixed-size header (`tile_header_size`, `tile_index`, a `u32` data size
and a `u8` QP per component, reserved byte) and each component's entropy-coded data, then
optional dummy bytes.

Each tile component is coded independently: PrevDC 0, DC Rice parameter 5, first-AC parameter 0 at
its start. Each 8x8 block codes the DC difference with k = clip(0, 5, |previous diff| >> 1), then
run/level pairs in zig-zag order, the run with k = clip(0, 2, previous run >> 2), the level minus one
with k = clip(0, 4, previous level >> 2), starting each block from the first AC level of the block
before. The codes are an adaptive Rice / exp-Golomb hybrid (Figure 26). Reconstruction: coefficient ×
q_matrix × levelScale[qP % 6] << qP / 6, rounded off BitDepth − 2 bits and clipped to 16 bits; the
HEVC-style 8x8 integer transform, columns first, renormalised by 7 bits, then rows; 20 − BitDepth
bits rounded off and re-centred.

## Decoder

`ApvVideoDecoder`: every chroma format (4:0:0, 4:2:2, 4:4:4, 4:4:4:4) at every bit depth 10 to 16,
any tile layout, quantisation matrices, per-tile-component QP, tile sizes in the frame header or not,
tile dummy bytes, odd sizes (cropped). Output: `Gray10` / `Gray16` (bit-replicated), `Yuv422P10/12/14/16`,
`Yuv444P10/12/14/16` exactly as decoded (11, 13 and 15 bits bit-replicated into the 16-bit format),
4:4:4:4 as `Rgba64` through the header's matrix and range with alpha bit-replicated. The colour
description becomes `RawImage.ColorInfo`.

Refused by name: no primary frame, a second primary frame, reserved `chroma_format_idc`, bit depth
outside 10 to 16, set reserved bits in `frame_info()` / frame header / tile header (this is how
OpenAPV's non-RFC **444-16C12 and 4444-16C12 companding profiles** signal themselves; they are not
decoded), zero sizes or weights, `tile_size` / `tile_size_in_fh` mismatch, a wrong `tile_index` or
`tile_header_size`, component sizes that overflow the tile, a QP above 51 + QpBdOffset, a zero run
past the block end, a DC or AC coefficient outside 16 bits, a codeword running past its tile
component, non-0xFF bytes after the last tile.

Allocation: before a picture is allocated, the tile count must fit the payload (4 + tile-header bytes
a tile), the tiles must hold at least two bits per 8x8 block, and the picture must stay under 2^29
samples. Tile-size arrays are bounded by the header's remaining bits.

Arithmetic: the dequantisation product is formed in wrapping 32-bit unsigned arithmetic exactly as
FFmpeg forms it; only streams no conformant encoder writes reach the wrap.

## Encoder

`ApvVideoEncoder` / `ApvEncoderSettings`: the seven RFC 9924 profiles (422-10, 422-12, 444-10,
444-12, 4444-10, 4444-12, 400-10), one primary frame per access unit, constant QP (default qP 24)
with an optional chroma QP offset, configurable tile size (default 16x16 macroblocks, widened to stay
within 20x20 tiles), optional quantisation matrix, tile sizes in the frame header on by default.
Forward transform, quantiser and dead zones are OpenAPV's; no rate control, no RDOQ. profile_idc
from format; level_idc the lowest covering the luma sample rate (Table 4, frame rate from the stream
or 60); band_idc 3; the coded data rate is not controlled. Input in the stream's planar format is
coded sample for sample; other input is converted through BT.709 limited range (4:4:4:4 from
`Rgba64`, alpha taken from it).

**Colour description.** A picture coded sample for sample keeps what its `ColorInfo` states, as H.273
code points; one that states nothing gets no description. A converted picture is described as what the
conversion made of it: matrix BT.709 in the limited range (4:0:0: full range), with the primaries and
the transfer of the source where it states them, else BT.709, because the conversion changes neither.

**Metadata.** `ApvEncoderSettings.Metadata` is a list of payloads written with every access unit, in
the order given, in one metadata PBU behind the primary frame and with its `group_id` (1), as OpenAPV
places it. `ApvMetadataPayload` builds mastering display (0.16 chromaticities, 24.8 maximum and 18.14
minimum luminance, rounded to the nearest step), content light level, T.35 and user-defined payloads;
any other type is written as its bytes. `ApvMetadata.Read` lists the payloads of an access unit's
primary frame. Copying packets to another container keeps every PBU.

**MP4.** The sample entry (`apv1` + `apvC`) is produced by `DescribeStream()`, with the colour
description once a picture has been coded; the MP4 writer builds one from the first access unit when a
stream (e.g. remuxed from `.apv`) brings none. Fragmented MP4 (DASH, HLS) frames its samples the same
way; DASH states `codecs="apv1.apvf<profile>.apvl<level>.apvb<band>"`, as the binding defines it.

Refused by name: chroma format / depth pairs with no profile (4:0:0 at 12 bits, any 14/16-bit),
odd 4:2:2 widths, QPs out of range, sizes beyond 24 bits, more than 65535 tiles, invalid matrices, more
than 128 metadata payloads (neither FFmpeg nor OpenAPV reads more), a payload whose size its type does
not allow (mastering display 24, light level 4, user-defined at least 16, T.35 at least 1, or 2 behind
country code 0xFF) and filler that is not 0xFF.
Not written: non-primary / preview / depth / alpha PBUs, access unit information.

## Verification

* FFmpeg n9.1 `apv` decoder and OpenAPV 1.1.3 `oapv_app_dec` (built from source) agree on every
  sample of: the 13 OpenAPV conformance streams (tile_A..E, qp_A..F, syn_A/B; 422-10 and 422-12,
  up to 7680x4320, 20x20 tiles, tile sizes in the frame header, tile dummy data, QP 0 and 51, a DC
  difference above 16 bits), both FATE `apv/` samples, and OpenAPV-encoded streams for all seven
  profiles (odd 136x72 size, QP offsets, custom matrices, metadata, colour description, 3x3 partial
  tiles with and without frame-header tile sizes). This decoder matches them on every frame of every
  one: committed as framemd5 fixtures (`ApvVideoDecoderTests`), the large conformance streams through
  `ApvConformanceOracleTests` with `APV_SAMPLES` set.
* Encoder: FFmpeg decodes the MP4 and raw `.apv` output for every profile to exactly the planes this
  decoder reconstructs (`EncoderOracleTests.ApvWriterIsDecodedByFFmpegToTheSamePlanes`), and so does
  OpenAPV's `oapv_app_dec` (`ApvConformanceOracleTests`, with `OAPV_APP_DEC` set). At QP 0 the encoder
  shows the same worst reconstruction error as OpenAPV's own encoder on the same test pictures.
* Metadata and colour: FFmpeg's bitstream reader (`trace_headers`) parses every metadata field to the
  value written, and its decoder reports the colour description, from `.apv`, MP4, DASH and HLS
  (`ApvMetadataTests`); `oapv_app_dec` reads the streams with metadata too. FFmpeg n9.1 attaches no
  metadata to the decoded picture when it stands behind the frame, as in OpenAPV's own files; in front
  of it, its `.apv` demuxer refuses the file.

## Unverified

* Bit depths 11, 13, 14, 15 and 16: decoded by the same process, but FFmpeg refuses odd depths and no
  sample of 14 or 16 bits was available; no profile uses them.
* 4:4:4:4 colour conversion to `Rgba64` is a display step and not compared against any oracle (the
  planes are).
* OpenAPV's UNCONST profiles (profile_idc 43..109, tiles below the level minimum) decode by the same
  process but no sample was compared.
