# Bink Video 1 (BIKb, BIKf, BIKg, BIKh, BIKi, BIKk)

## Contract

`BinkVideoDecoder` accepts video streams whose codec tag is `BIK` + `b`,`f`,`g`,`h`,`i` or `k`, at most
7680x4800 (refused before allocating otherwise), and reads the alpha flag (0x00100000) from the four
bytes of video flags in `CodecPrivateData`. Each packet is one picture. Output is `Yuv420P8` at the
picture's size with chroma `(w + 1) / 2` by `(h + 1) / 2`, BT.601 studio range — full range for revision
`k` — or `Rgba32` when the stream carries alpha. `Reset` forgets the previous picture.

`BinkVideoEncoder` writes revision `i` only: `Create` (lossy, the source encoder's defaults) or
`CreateLossless` (rate-distortion weight zero: every block exact). Input `Yuv420P8` is coded as is,
anything else converted under BT.601 studio range. One packet a picture; key frames at 0, 120, 240, ….

## Bitstream (decoder)

- Packet: from `i` on a 32-bit word (luma size; skipped), alpha plane first when flagged (preceded by its
  own 32-bit word from `i` on), then Y, then the chroma planes — U then V before `h`, V then U from `h`.
  Each plane ends on a 32-bit boundary; decoding stops after a plane that leaves no bits.
- Revision `k`: a plane may be a single fill (one bit set, eight bits value).
- A plane (revisions f..k): Huffman tree choices for nine bundles (block types, sub-block types, sixteen
  trees for colour high nibbles plus one for low nibbles, patterns, x and y motion, runs; the two DC
  bundles have none). A tree choice is four bits: 0 = identity; otherwise a list of up to eight explicit
  symbols or two bits of merge passes over 1-, 2-, 4- and 8-symbol groups. The sixteen fixed trees, scan,
  quantiser and pattern tables are copied exactly into `BinkTables.cs`.
- Per block row every bundle is refilled when its previous supply is used up: a count whose bit width
  depends on the plane width (`k` XORs block-type counts with 0xBB), then values — runs of block types
  (12..15 repeat the previous type 4, 8, 12 or 32 times), sign-magnitude motion values, colours (before
  `i` a biased sign-magnitude byte), pattern bytes as two nibbles, DCs as 11-bit start plus groups of
  eight deltas of a stated width.
- Block types 0..9: skip, 16x16 scaled (sub-type run, intra, fill, pattern or raw upscaled 2x), motion,
  run (one of sixteen 64-entry scan patterns, runs of literal or repeated colours), motion plus residue,
  intra DCT, fill, motion plus inter DCT, pattern (two colours, eight row bytes), raw.
- DCT: coefficients by Bink's bit-plane list walk, dequantised as `(coefficient × table) >> 11`, inverse
  transform with FFmpeg's integer arithmetic; samples are stored truncated to a byte, not clamped (the
  encoder never relies on that).
- Revision `b`: a different bitstream — ten fixed-width bundles, run lengths of table-given widths, a
  quantiser read per block, dequantiser tables computed from seed, scale, numerator and denominator
  tables, and decoding in place over the previous picture with a vertical motion bias of -15 on the
  first picture. Revision `b` checks only where a motion reference starts, so a block near an edge may
  read the margin outside the picture (and, past the right edge, the start of the next row). Planes use
  FFmpeg's row stride (width rounded to 32, grown until luma and chroma strides are multiples of 64), and the
  margin is cleared before every picture: FFmpeg carries only the visible picture between frames, so its
  margin holds a fresh buffer's zeros or a recycled buffer's leftovers.

## Encoder

Converted from mobipeg's `binkvideoenc.c`: every Huffman tree stated as the identity; block types skip,
fill, two-colour pattern, motion (±15 pixels, SAD search), intra DCT, motion plus inter DCT and raw,
chosen by distortion + λ × bits; DCT blocks kept only when the decoder's integer reconstruction stays
within 32 bits and inside 0..255, so the encoder's reference equals every decoder's picture. Planes are
padded to whole 8x8 blocks by repeating the last column and row; chroma bundle sizes follow the decoder's
`width >> 1`.

## Refused / not produced

- Decoder: revisions `a`, `c`, `d`, `e`, `j` (never released) and Bink 2 (`KB2*`, see `../Bink2`); block
  types or counts the decoder cannot place (refused with `InvalidDataException`, the picture before
  stays); motion vectors pointing outside the previous picture.
- Encoder: revisions other than `i`; the alpha plane; scaled, run and residue blocks; non-identity trees.
- Grayscale flag and display scaling are not acted on (as in FFmpeg).

## Verification

- Hand-assembled revision-`k` packets (plane fills, plane order, alpha) and random-packet robustness.
- Encoder round trips through this decoder (lossless exact at 1x1, 8x8, odd and even sizes).
- FFmpeg 9.0 `binkvideo` decodes the encoder's files (written by `BinkWriter`) to the same planes, sample
  for sample, lossy and lossless (`BinkVideoEncoderTests`).
- Opt-in (`BINK_SAMPLES`): the eleven public revision `f` and `i` files (2,936 pictures) decode to
  FFmpeg's pictures sample for sample. The two revision `b` files (RISE.BIK, DEFENDALL.BIK) match on every
  picture FFmpeg decodes identically in two runs; FFmpeg itself becomes run-dependent from picture 111 of
  RISE and picture 2 of DEFENDALL, because those pictures read the margin it does not preserve. No public `g`, `h` or `k` file, and none with alpha, is known; those paths
  follow FFmpeg's code and are unverified against real files.

## Sources

- FFmpeg `libavcodec/bink.c`, `binkdsp.c`, `binkdata.h` (LGPL-2.1-or-later, rung 1) — converted.
- mobipeg `libavcodec/binkvideoenc.c` (LGPL-2.1-or-later, rung 1) — converted.
- https://wiki.multimedia.cx/index.php/Bink_Video
