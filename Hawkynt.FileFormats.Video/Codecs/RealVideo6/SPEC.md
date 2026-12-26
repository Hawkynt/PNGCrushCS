# RealVideo 6 (RV60, RealMedia HD)

The decoder is a conversion of FFmpeg's `libavcodec/rv60dec.c`, `rv60dsp.c`, `rv60data.h` and `rv60vlcs.h` (Mike Melanson, Konstantin Shishkov 2007; Peter Ross 2023; LGPL-2.1-or-later), see `THIRD-PARTY-NOTICE.FFmpeg-RV60.txt`. The code-length tables in `Rv60Tables.cs` are generated from `rv60vlcs.h` and are not to be edited by hand. No RealNetworks specification is public. The description below is of FFmpeg's decoder.

## Stream

* RealMedia `VIDO` description with FourCC `RV60`. The 14 bytes after its fixed fields are not read by the decoder. Files are usually RealMedia HD (`.RMP` header, `.rmhd`), see `Formats/RealMedia`.
* One RealMedia packet per picture. The RealMedia slice table in front of each picture is removed by the container. The RV60 bytes that remain are contiguous.

## Picture

* Header, MSB-first: `11`, a reserved bit, 2-bit type (0 I, 1 P, 2 B; 3 is refused), 6-bit quantiser, 2-bit table rule, 24-bit timestamp, 11-bit width/4 − 1, 11-bit height/4 (0 is refused), then for P and B a bit for a second forward reference, two 0/1/2 codes, a 2-bit quantiser-offset kind, a deblocking bit, a "no chroma deblocking" bit when deblocking is on, and an optional extension skipped by length.
* Slice table: 5 bits of size width − 1, one sign bit per row of 64x64 units, the first size, then signed differences; byte alignment. Each row of 64x64 units is a separate, byte-aligned slice. Rows are decoded one after another here, which FFmpeg's threaded decode gives the same result as (checked on both FATE files).
* Each 64x64 unit: quantiser offset by kind, then a quadtree down to 8x8 coding units. A split bit is read only where the unit lies wholly inside the 16-aligned picture. Coding unit types: intra, inter with vectors, skip, inter (merge with residual). Eight partition shapes. Intra modes: 0 planar, 1 DC, 2 to 34 angular, signalled as one of three most probable modes or as a 5-bit remainder; 64x64 units have only planar or DC.
* Vectors are in quarter samples, predicted from left, above and above-right neighbours (median of three, mean of two), coded as interleaved signed Exp-Golomb. Luma uses a six-tap filter, chroma a bilinear one whose (3,3) phase is FFmpeg's (3,2).
* Residual: 4x4, 8x8 and 16x16 integer transforms. Coded-block patterns and coefficients use canonical codes from the length tables, chosen by quantiser through `QuantiserToSet`; levels above the descriptor's range escape to a 32-symbol code with up to 8 extra bits. Dequantisation is `(level * step + 8) >> 4` truncated to 16 bits.
* Deblocking at 4x4 granularity on transform and prediction edges with strength from coded blocks, unit types and vectors.

## Output order and references

Two references are kept. A P or I picture swaps them, so the newer becomes "last", and is output once the next non-B picture arrives (or at flush). A B picture is output at once. A picture whose references are missing is dropped, as FFmpeg drops it. A change of size forgets the references.

## Refusals

* Header damage, a quantiser leaving 0 to 31, a slice table or slice outside the picture's bytes: `InvalidDataException`. FFmpeg ignores errors inside a slice and shows what it has; this decoder refuses the picture.
* A picture larger than 8192x4352 samples after alignment: `NotSupportedException`. A picture with fewer than one bit per 64x64 unit: `InvalidDataException`. Both are checked before any plane is allocated.

## Encoder

`Rv60VideoEncoder` writes a subset only: 16x16 coding units, intra with planar, DC, horizontal or vertical prediction, or (in P pictures) skip, merge with residual, or one whole-sample vector against the previous picture; 16x16 transform; fixed quantiser 18, table rule 0, deblocking on; groups of one I and eleven P pictures. It writes no B pictures, no second forward reference, no 8x8, 32x32 or 64x64 units, no partitions, no sub-sample vectors and no quantiser offsets. Reconstruction uses the decoder's own `Rv60Picture`, so the encoder's references equal what any decoder holds.

## Verification

* `test72x72.rmhd` (35 pictures: 1 I, 12 P, 22 B) and `test512x512.rmhd` (4 pictures: 1 I, 1 P, 2 B) from FFmpeg's FATE suite match FFmpeg's `framemd5` output picture for picture. The files are not committed; the expected MD5s are.
* Encoded streams muxed as RealMedia are decoded by FFmpeg byte-identically to this decoder.
* Not checked against RealNetworks' own decoder; no RealNetworks-produced file beyond the two FATE files was available.
