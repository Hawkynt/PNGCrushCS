# FUIF, Free Universal Image Format (`.fuif`)

Issue #549. Read and write. FUIF is Cloudinary's research format (2019), one of the two
predecessors of JPEG XL; its "modular" mode became JPEG XL's. Development stopped and the
bitstream was never frozen; this package follows the last reference commit.

## Provenance

- **Rung 1, converted:** [cloudinary/fuif](https://github.com/cloudinary/fuif) (MIT), commit
  `49ff10b5`. See `THIRD-PARTY-NOTICE.Fuif.txt` for the file list.
- **Not reused:** the repository's JPEG XL code codes with ANS and a different MA-tree syntax, and
  its FLIF code is not FLIF's range coder, so neither carries over. FUIF's own MANIAC was
  converted instead.
- **Oracle:** the reference `fuif` built locally (`make`), used to encode the committed fixtures
  and to decode this writer's output.

## Layout

```
"FUIF" (or "FUAF" animated: frames stacked as a vertical strip)
varint channels + '0', varint bitdepth + '&', varint width - 1, varint height - 1
[FUAF: varint frames - 2, varint fps - 1, varint numerator (0, or one per frame), varint loops]
varint colour model (bits 4-5: 0 RGB, 1 CMYK, 2 CIE; low bits: profile), varint max reference properties
5 x varint: preview truncation offsets (LQIP, 1/16, 1/8, 1/4, 1/2), relative, from the next byte
varint transform count; per transform varint (parameter count << 4 | id), parameters
channel groups until every channel is decoded:
  varint (last - first) << 4 | predictor << 1 | compressed
  global range: varint 1 - min (or 0 then varint min if min > 0), varint max - min
  per channel of a multi-channel group: varint min offset, varint range
  per channel not all zero: varint quantization factor
  [predictor 0: varint zero chance in 128ths]
  range-coded: MANIAC tree, then residuals in raster order per channel (or uniform values if
  not compressed)
```

Varints are big-endian base 128 with the high bit marking continuation. Samples are 16-bit
signed, as in the reference's default build, so bit depths run 1 to 15.

Transforms (id): YCbCr 0, YCoCg 1, chroma subsampling 3, DCT 4, quantization 5, palette 6,
squeeze 7, 2-D matching 8, permutation 9, approximation 10. The reference encoder uses YCoCg,
palettes and squeeze for PNG/PNM input, plus quantization when lossy.

## Writer

Simpler than the reference, as the issue allows: YCoCg for colour, then each channel in its own
group with the predictor that minimises its absolute residuals and a single-leaf MANIAC tree.
There is no squeeze, so the files have no previews, and no tree learning, so they are larger
than the reference's. The reference decoder reads them back exactly (checked locally on the
fixtures' sources and on a 512x512 photograph). 8-bit grey, grey+alpha, RGB and RGBA only.

## Refused

The DCT transform (4), which the reference uses for JPEG input; ICtCp (2), XYB (11) and unknown
ids, which the reference cannot undo either; bit depths above 15 (the reference, built with its
default 16-bit samples, writes 16-bit files it cannot decode itself); channel layouts above 2^26 samples, palettes above 2^20 colours and trees
above 65536 nodes, before allocating. A file that ends before its last channel group is refused:
the reader does not render the low-resolution previews FUIF's truncation points allow.

## Unverified

- Animations: the reader undoes 2-D matching (which the reference applies to every animation)
  and shows the first frame; checked against one three-frame animation from the reference.
- CMYK colour models are converted naively to RGB.
