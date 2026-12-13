# MS ATC Screen (MSA1)

Behavioral reference: [FFmpeg mss3.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mss3.c) and [mss34dsp.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mss34dsp.c), Konstantin Shishkov, 2012, LGPL-2.1-or-later. No published normative specification was located. [MultimediaWiki](https://wiki.multimedia.cx/index.php/Microsoft_Screen_Codec) provides additional context.

## Packet contract

- The native picture consists of 8-bit Y, Cb, Cr planes in 4:2:0 order. Both picture dimensions are positive multiples of 16; this implementation caps each at 8192 to bound allocations. RGB conversion uses the existing raw-image conversion path; RGB round trips are not lossless due to chroma subsampling.
- The 27-byte header is big endian: flags at 0 (allowed mask 0x301, low bit means inter), rectangle x/y/width/height at 10/12/14/16, quality at 22 (1–100). The remaining bytes are ignored by the reference reader. The update rectangle must fit the picture and its width and height must be multiples of 16. Chroma starts at floor(x/2), floor(y/2).
- A header-only inter packet repeats the previous picture; a header-only key packet is invalid. All nonempty entropy payloads reset the probability models, fill predictors, block-type histories and DC predictors, regardless of key/inter status.
- Scan macroblocks in raster order, then Y, Cb, Cr within each macroblock, at sizes 16, 8, 8. Each plane has its own five block-type models, selected by its previous type (initially skip).
- Type 0: signed differential fill, modulo 256. Type 1: palette vector of 2–4 entries; indices 0–3 and escape 4 are modelled by left/top/top-left indices (base 5), with each escape an independently modelled byte. Type 2: 8x8 DCT with differential DC (left/top gradient prediction), zigzag AC run/size symbols, adaptive sign, quality-scaled JPEG quantizers and reference integer inverse transform. Type 3: Haar coefficients in quadrants, scale 17 - floor(7*quality/50), inverse sum/difference and clipping. Type 4: retain previous samples.
- Range starts at 0xffffffff, code is the first four payload bytes big endian. Normalize by shifting eight bits when range is below 0x01000000. Multi-symbol cumulative frequencies use 15 bits, with the final symbol receiving the remainder. Weights start at one, are incremented after every symbol and frequencies recomputed at increasing intervals, halving weights above 32768. Binary signs use a 13-bit scale and their own update schedule. Signed coefficients code the bit length (zero is special), sign (one positive) and remaining magnitude bits.
- Encoder subset: lossless in the native sample grid using fill, palette/escape and skip; no DCT/Haar encoding needed to represent arbitrary native samples. Write full keyframes on first frame and inter updates afterward; unchanged frames may be header-only. Use existing bitmap header and VFW tags for containers. No invented alternate wire format.
- Refuse invalid dimensions, flags, quality, rectangles, partial keyframes, keyframe skip blocks, invalid AC runs and entropy failures; do not expose partially decoded frames. After corrupt input require a new keyframe.

## Observable behavior

Given a native planar picture, when encoded and decoded, then every native sample is identical. Given an unchanged second picture, when encoded, then decoding preserves all samples. Given a fresh decoder and a complete keyframe, then it needs no earlier model state. Given invalid geometry or a malformed header, then reject it without indexing outside the canvas. Given an AVI carrying an encoded packet, FFmpeg should recover the same native samples; compare against the original sample corpus independently, not only against the paired writer.

External sample: https://samples.ffmpeg.org/V-codecs/MSA1.wmv. Oracle: FFmpeg msa1, native yuv420p. No oracle results are claimed until executed.
