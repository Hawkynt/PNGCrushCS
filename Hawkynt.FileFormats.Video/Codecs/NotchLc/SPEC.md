# NotchLC (`nclc`, `nlc1`)

Notch's GPU-decodable media-server codec: 12-bit 4:4:4 YUV with alpha as block textures, packed with
LZF, LZ4 or not at all. Tag `nclc` in QuickTime, `nlc1` in AVI.

## Sources

* Rung 1: FFmpeg `libavcodec/notchlc.c` (Paul B Mahol, LGPL-2.1-or-later), converted to C#. LZF:
  FFmpeg `lzf.c` through the shared `Codecs/Lzf/LzfDecompressor`.
* No vendor specification. The table order of written frames follows the uncompressed vendor sample
  `rgb-format2.mov` (local comparison only, not committed).

## Packet

`"1CLN"` (FFmpeg's `MKBETAG('N','L','C','1')` read little-endian), le32 uncompressed size, le32
compressed size (not read), le32 format: 0 LZF, 1 LZ4, 2 none; anything else is refused. Packets of 40
bytes or fewer are refused.

* LZF: FFmpeg's loop; the output must reach the uncompressed size.
* LZ4: standard block sequences; a distance of zero is an error, a reference before the start reads
  zeros (FFmpeg's history window starts zeroed); the output must be exactly the uncompressed size
  (FFmpeg truncates an overrun at its buffer size and then compares; an overrun is refused here).
* None: the payload is the frame.

## Frame (all le32; offsets in 4-byte units unless noted, each checked against the frame size)

`width, height, uv_offset_table, y_control, a_control, uv_data, y_data_size (bytes), a_data,
a_count, data_end (bytes)`, then the luma row-offset table (one le32 per 4 rows). `y_data = data_end -
y_data_size`; the picture is opaque iff `y_data - a_data == a_control`.

* Luma: per 4x4 block a control word: min (12 bits), max (12 bits), four 2-bit row widths `n-1`; each
  row's four samples are `n`-bit codes in the row's LSB-first bitstream (which starts at `y_data +
  row_offset`), `min + ((max-min)*code + d - 1) / d` with `d = 2^n - 1`, unsigned, clipped to 12 bits.
* Alpha (unless opaque): per 16x16 block a mode word (2 bits per 4x4 cell: 0 transparent, 1 opaque,
  2 interpolated, 3 refused) and an offset; interpolated cells read 8 bytes: two 8-bit endpoints
  widened `(v << 4) | (v >> 4)` and sixteen 3-bit selectors, `(a0*(7-s) + a1*s + 6) / 7`.
* Chroma: per 16x16 block an offset into `uv_data`: le16 `is8x8` mask, le16 escape; both zero: one
  endpoint pair and sixteen 2-bit selectors for 4x4 cells; otherwise per 8x8 quarter either one pair for
  2x2 cells (`is8x8` bit) or, when escaping, four pairs for single samples. Endpoints widened as alpha;
  `(c0*(3-s) + c1*s + 2) / 3`.

### Deliberate divergence: the uncompressed form

FFmpeg does not unpack format 2: it reads the frame tables from the packet at offset 16 but seeks to
every offset from the start of the packet, sixteen bytes before the payload. Read relative to the
payload instead, the tables of the vendor sample `rgb-format2.mov` tile its frame exactly (row offsets
40..104, chroma offsets 104..168, luma control 168..1192, chroma data 1192..3304, luma data 3304..5352);
read FFmpeg's way they do not. This decoder measures from the payload. FFmpeg's pictures for that sample
are therefore not reproduced.

## Output

An opaque picture: `Yuv444P12` with the coded samples. Otherwise `Rgba32` (alpha narrowed to 8 bits),
with the 12-bit planes kept for this package's tests.

## Encoder

Format 1 (LZ4, a greedy single-probe packer). Table order as the vendor sample: header, luma row
offsets, chroma offsets, luma control, alpha control, chroma data, alpha data, luma data. Luma: each
block's min and max, each row at the fewest bits (1-4) that reproduce it best, nearest codes. Chroma:
always the escape form (per 4x4 cell the farthest pair of samples as endpoints, nearest selectors).
Alpha only when some sample is not opaque: cells all 0 or all 4095 as modes 0/1, the rest interpolated
between their narrowed extremes. Lossy; a luma block whose range is 15 levels or less is exact.

## Refused

* tag, format above 2, short packets; LZF/LZ4 output of the wrong size, LZ4 distance 0;
* any table offset at or past the frame size, `data_end` past it, luma data before alpha data;
* a frame too short for the luma control words of its picture (checked before allocating), or for the
  alpha control words; alpha offsets past `data_end`; alpha mode 3;
* pictures above 16384 a side or 16 megasamples.

## Verified

FFmpeg's decoder had its chroma and alpha endpoint handling corrected after release n9.1 (commits
dc70496d4f, 01fc714fc4 and 213c4205b0, November 2026, with new FATE tests); this decoder follows
the corrected one, and the checks below ran against a build of FFmpeg's git master of 2026-12-19.

* `alpha-blocks.mov`, `alpha-macroblocks.mov`, `alpha-ramp.mov`, `alpha-ramp-500x300.mov`,
  `chroma-alpha.mov` (the files behind those FATE tests) and the vendor film `gt_1920x734.mov`
  (10 pictures): identical to FFmpeg at `yuva444p12le`.
* `rgb-stale-alpha-fields.mov`: refused here, as FFmpeg refuses every picture of it.
* Encoder output (LZ4, opaque and with alpha) and a literal-only LZF repacking: FFmpeg decodes it
  identically to this decoder. FFmpeg n9.1 and older disagree, by the endpoint bugs; the tests skip
  there.

## Unverified

* Format 2 (uncompressed): the only sample, `rgb-format2.mov`, decodes differently from FFmpeg
  because this decoder measures its offsets from the payload, not the packet start. Only the table
  tiling argues for that reading; Notch's own decoder was not available.
* The meaning of the `a_count` and compressed-size fields.
