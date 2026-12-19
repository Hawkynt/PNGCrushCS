# LEAD MCMW 2.0 (LCW2)

## Stream layout

An LCW2 stream is intra-only. Each packet is one JPEG 2000 Part 1 (ITU-T T.800) tile-part:
SOT, SOD, the packet data of the single tile, and EOC. There is no SOC and no main header in
the packet. The codec rebuilds the main header from a 60-byte parameter block that follows
the 40-byte BITMAPINFOHEADER in the stream format (`strf` in AVI, the VfW private data in
Matroska), so the stream format is 100 bytes.

The block is fifteen little-endian 32-bit fields:

| Field | Sample value | Meaning |
|---|---|---|
| 0 | 60 | block size; anything else is refused |
| 1, 2, 3 | 1, 0, 1 | not read by the codec's frame functions |
| 4 | 9774 | largest packet of the stream |
| 5 | 1680 | DIB row stride in bytes |
| 6 | 24 | bits per pixel: 24 colour, 8 grey (12 and 16 grey exist, refused here) |
| 7 | 112222 | component sampling factors as decimal digits: 111111 4:4:4, 112222 4:2:0, 114444 quarter in each direction; 0 for grey |
| 8 | 2 | quality: 1 → base step 0.000488, 2 or 3 → 0.000976, 4 or 5 → 0.001952; other values select the library default quantization and are refused |
| 9, 10 | 560, 320 | width and height |
| 11 | 5 | decomposition levels as written; the codec always uses five |
| 12, 13 | 0, 0 | not read |
| 14 | 2 | processing path: 2 is the SIMD path the encoder filter selects; the scalar path rounds differently (at most 4 levels) |

The implied main header is: SIZ with the frame size, no image or tile offset, one tile
covering the frame, components unsigned 8-bit (luma, then the two colour differences with the
field-7 factors, or one grey component); COD with LRCP, one layer, no multiple-component
transform, five levels, 64×64 code-blocks, no code-block style flags and the 9/7 irreversible
filter; QCD with two guard bits and scalar-derived quantization whose base step is the field-8
step expressed as exponent and eleven-bit mantissa (quality 2: exponent 11, mantissa 2046).

The tile-part is checked before decoding: SOT at offset 0 with Lsot 10, tile 0, Psot either
0 or the packet length less the two EOC bytes, TPsot 0, TNsot 0 or 1, SOD at offset 12, EOC at
the end.

## Picture

Coded rows are in DIB order, bottom row first. The colour components are a luma and two colour
differences of the DIB bytes in storage order (blue, green, red), with the weights the codec
applies as if the first byte were red:

    Y  = 0.299·B + 0.587·G + 0.114·R          (each sample less 128)
    C1 = (R − Y) · 0.5643340945
    C2 = (B − Y) · 0.7132667899

Decoding inverts this with R = Y + 1.772·C1, G = Y − 0.3441362679·C1 − 0.7141362429·C2,
B = Y + 1.402·C2, then adds 128 and clamps. The colour differences are replicated over each
factor-by-factor block (no interpolation). The encoder takes the colour differences at the
top-left sample of each block in coded order (no averaging), as the vendor encoder does.

The writer produces 4:2:0 colour (BGR24 input via any packed RGB format) or 8-bit grey at
quality 2, with the 100-byte stream format above (field 5 padded to four bytes, field 4 the
uncompressed frame size, field 14 = 2).

## Refusals

Stream formats shorter than 100 bytes or with field 0 ≠ 60; empty or larger than 16384 per axis
or 16,777,216 pixels (checked before any allocation); geometry disagreeing with the stream
header; sampling codes other than the three listed; 12/16-bit grey; quality values without a
derived step; packets that are not a single complete tile-part as described. An empty packet
yields no picture.

## Evidence

- `mcmw.avi` from https://samples.ffmpeg.org/V-codecs/LCW2/ (MD5
  3253c76407c657c9c7ba20222eca0056, 560×320, evaluation-encoder caption in the picture). Not
  committed.
- Rung 2 (proprietary, black box and static reading only, no code taken): LEAD's `LCMW2.dll`
  (MD5 52de48cbfa587a0aa5bd6ded31eb4d07), whose exported frame functions were called under Wine
  to encode and decode synthetic pictures for every geometry and mode listed above. The field
  meanings, the luma/colour weights, the point sampling and the quality steps above were
  measured from that DLL's behaviour and checked by reading the corresponding constants. The
  `LCODCCMW2E.dll` DirectShow filter was not run.
- Rung 3: ITU-T T.800 for everything inside the tile-part. The repository's own JPEG 2000
  codec (Hawkynt.FileFormats.Images) decodes and codes it; no third-party code is used.
- OpenJPEG, given the synthesized main header plus a vendor packet, decodes the vendor's
  pictures, confirming the header reconstruction independently.

Measured against the vendor decoder:

- All 95 pictures of `mcmw.avi`: mean absolute difference 0.93, at most 4 levels; 31% of samples
  equal. The difference is systematic (red and blue about one level higher here) and comes from the
  vendor's fixed-point reconstruction; the same order of difference separates OpenJPEG from the
  vendor.
- Synthetic vendor packets, 4x4 to 560x320, all three sampling codes and grey: at most 3 levels
  (grey at most 1) on every sample the vendor writes. For odd sizes the vendor decoder leaves the
  last row and column that do not fill a whole chroma block black; this decoder reconstructs them
  from the coded data.
- The vendor decoder accepts this encoder's packets (64x48, 560x320, 33x17, 16x16 colour; 64x48,
  31x9 grey). Its output from them is as close to the source as from its own packets of the same
  picture (colour mean error 12.7 versus 12.6 on a noisy test card, grey 2.9 versus 2.9). The
  packets are not byte-identical to the vendor's and run 1 to 8 percent larger.

Writing this codec exposed a fault in the repository's 9/7 transform, which scaled one-sample
lines; T.800 passes them through. Pictures where a level reduces an axis to one sample now
decode as the vendor and OpenJPEG do.

## Unverified

12- and 16-bit grey streams, quality 0 and 6 (library default quantization), the scalar
processing path's exact rounding, and streams written by other LEAD products under the same tag.
