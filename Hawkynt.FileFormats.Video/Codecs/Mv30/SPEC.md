# MidiVid 3.0 (MV30)

Source: [FFmpeg mv30.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mv30.c), copyright 2020 Paul B Mahol, LGPL-2.1-or-later; [MultimediaWiki MidiVid 3](https://wiki.multimedia.cx/index.php/Midivid#MidiVid_3). FFmpeg is the decoder oracle; no reference encoder exists.

## Packet syntax

The container supplies dimensions and the case-insensitive MV30 tag. Native output is full-range 8-bit planar Y, Cb, Cr (4:2:0). Macroblocks are 16x16, raster order; four luma blocks (top-left, top-right, bottom-left, bottom-right), Cb, Cr. Reconstruct the padded picture, crop to visible dimensions (chroma rounds up).

Header: intra quality byte, signed inter quality delta byte, little-endian 16-bit inter flag (zero means key), little-endian 16-bit mode partition byte length. Inter frames add a little-endian 16-bit vector pair count and a mask partition (one byte per four macroblocks; low nibble selects motion, high nibble selects motion without residual). FFmpeg sizes this mask using floor(width/16)*floor(height/16), rounded up to groups of four; refuse an inter packet if that cannot cover the padded grid. Each motion-selected macroblock takes one signed x/y full-pixel vector; reference coordinates must lie within the padded picture; chroma uses floor-divided coordinates. The mode partition packs two bits per block, low bits first, omitting all six for motion-only macroblocks. Inter vector values follow the mode partition, then row records; no byte realignment between entropy records.

Each macroblock row starts with a big-endian 16-bit coefficient count; inter rows add an ignored 8-bit field. DC prediction resets per row and is separate for Y, Cb and Cr, shared across intra and inter modes. Mode 0 means neutral 128 (intra) or copy prediction (inter); mode 1 consumes one DC delta; mode 2 consumes DC delta and coefficients at indices 1, 8, 9; mode 3 consumes DC delta and 63 coefficients in MV30's scan order. Intra mode 1 uses byte wrapping (reference decoder); other modes clip after adding 128 or reference sample. Transform is FFmpeg's fixed-point AAN inverse with arithmetic shifts and 32-bit wrapping. Quantisation uses the codec's two matrices, JPEG quality factor, then AAN scale and rounding; preserve the reference's signed 16-bit quant table representation.

Entropy is MSB-first: symbols 0..11 have codewords 00, 01, 100, 101, 110, 1110, 11110, 111110, 1111110, 11111110, 111111110, 111111111. Zero symbol followed by flag 0 and three bits gives 1..8 zeros; flag 1 and six bits gives 9..72. Nonzero symbol n takes n bits (sign first, then n-1 mantissa bits), magnitude 2^(n-1)+mantissa. Bound every read and reject coefficient/vector underflow, oversized runs and invalid motion. Unused partition padding is allowed. Empty packets repeat an existing picture; without a reference they produce no picture.

## Writing

Use the shared forward DCT and MV30 quantisation, quality 1..100 (default 75). Emit zero, DC, reduced or full intra blocks according to quantised coefficients. Write independent key pictures, or inter pictures with a mixture of intra macroblocks and motion-only macroblocks. For macroblock-aligned geometry, search the co-located and eight immediately neighbouring macroblocks in the previous source picture for exact matches of all three planes; an exact match copies the corresponding reconstructed macroblock with its integer vector. Nonmatching macroblocks are intra-coded. Choose the shorter packet (key on ties); an entirely identical picture can use the existing zero-vector repeat path when the mask fits, including edge geometry. The encoder does not search arbitrary fractional or full-pixel offsets or encode predicted DCT residues; those are not required to emit a valid stream. Edge extend source samples before transforming. Lossy; no universal error bound on arbitrary content. Refuse dimensions outside 1..8192, and encoder geometry exceeding packet mode/row-count fields instead of truncating. No private metadata defined.

## Behaviour and verification

- Given a neutral key picture, when decoded standalone, then all native samples equal 128.
- Given a key picture and motion-only packet, when decoded in sequence, then the prediction is copied; given no reference, reject the inter packet.
- Given a row with DC, reduced and full blocks, when decoded, then prediction and transform follow the integer rules above.
- Given a truncated partition or out-of-range motion, when decoded, then reject without changing the prior picture.
- Given native or convertible input, when encoded and muxed as AVI, then FFmpeg should decode the same native samples as this decoder. Compare sample-for-sample, not RGB conversion. Check quality changes, edge dimensions and seek to a key frame. Given swapped identical macroblocks and a changed macroblock, when an inter packet is shorter, then motion-only vectors and intra blocks coexist and the reconstructed samples match the moved and newly coded blocks.
- Real-file corpus: issue #1457 names https://samples.ffmpeg.org/V-codecs/mv30.avi; the public directory index lists the file (938 KiB); frame-exact comparison remains to be verified.
