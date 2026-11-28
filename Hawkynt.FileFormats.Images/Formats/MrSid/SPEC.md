# MrSID (`.sid`) — derived container, MG2 and MG3 coding description

LizardTech, now Extensis, never published MrSID. This document comes from reading the files. It covers the container
that `MrSidReader` reads: the fixed headers of generations 2, 3 and 4, the metadata database and the georeferencing.
For generation 2 it also describes the coding — Huffman blocks, quantisation, the decoder's dither, the wavelet and
the colour transform — recovered from the files and checked against decoded output that other people published
(see [MG2 coding](#mg2-coding)). That model is not yet bit-exact for every file, so MG2 pixels are still refused; [MG2: what is still open](#mg2-what-is-still-open) says exactly why. For MG3 there are lossless files with
their source rasters (see [MG3 and MG4: oracles](#mg3-and-mg4-oracles)). Against them the whole MG3 coding is
recovered — framing, plane index, block layout, wavelet, context model and MQ coder (see
[MG3 codestream](#mg3-codestream)) — and all 24 decode to their sources exactly, so single-band 8-bit MG3 pixels are
decoded.

## Provenance, and why MG2 pixels are refused

* **Rung 1.** There is no open implementation in any licence. GDAL's MrSID driver (MIT) is a wrapper around the vendor
  SDK. It contains no layout knowledge beyond the `msid` signature, a call to the SDK's
  `getMrSIDGeneration(header, gen, raster)`, and, in older versions, the rule that a file version below 2 is
  reported as MG2.
* **Rung 3.** The format has no specification. The Library of Congress descriptions (FDD 000031, FDD 000184) say so
  ("No public specification"; "Equivalent tools could only be built with full access to the proprietary
  specifications"). US 5,710,835 (Bradley et al., LANL, expired) describes the method MrSID grew from: tiled
  separable DWT with seam corrections between tiles, per-subband scalar quantisation, zero-run-length and Huffman
  coding of the quantiser indices in "Huffman blocks", each with its own table and an offset table for browsing.
  It gives no bitstream and no filter coefficients. What the generation 2 files show fits that description (see
  below), but fitting is not the same as being specified.
* **The vendor decoder cannot be used.** The free MrSID Decode SDK is the only decoder. Every product that reads
  MrSID (GDAL/QGIS builds, XnView, IrfanView, GeoViewer) links it, and §1.3(d) of its licence requires the same
  restrictions to pass down to every sublicensee. The licence, as published at
  `https://www.lizardtech.com/mrsidsdkeula` (where Extensis' download page redirects) and shipped with OSGeo4W's
  `gdal-mrsid` package:

  > 1.1 DSDK. … Licensee shall not modify, reverse engineer, disassemble or decompile or otherwise seek to discover
  > the source code or trade secrets of DSDK. Licensee shall not use DSDK to develop products or allow others to
  > develop products that encode files into the MrSID format.
  >
  > 1.2 Development License Grant. Extensis hereby grants to Licensee a nonexclusive license to install DSDK on a
  > reasonable number of CPUs in Licensee's own facilities only for its own internal use and development of Licensed
  > Products that use DSDK to view *.sid files.
  >
  > 1.4 Rights in DSDK. … DSDK, including features and related information, is unpublished software, trade secret,
  > confidential or proprietary information of Extensis or its licensors.

  Disassembly is excluded by 1.1. Black-box use is excluded as well. 1.2 grants installation only for developing
  products that view `.sid` files *through the DSDK*, and comparing a clean decoder against the DSDK in order to
  recover its algorithm is "seek[ing] to discover the … trade secrets of DSDK". The SDK was therefore not downloaded,
  installed or run. GeoViewer, Extensis' free viewer, has the same clause in its licence (§1.4: "You may not
  modify, reverse engineer, disassemble or decompile, or otherwise seek to discover the source code of the
  Software"). It is further limited to "internal business use only" (§1.2) and forbids publishing "any results of
  any benchmark tests run on the Software" (§1.4).
* **Oracles: decoded output published by others.** Nothing from Extensis was downloaded, installed or run. Two
  published sets of decoded output serve as oracles:
  * GDAL's autotest (`autotest/gdrivers/mrsid.py`, MIT) asserts SDK statistics for `mercator.sid`: full resolution
    (min 0, max 255, mean 103.319, std 55.153), the "approximate" statistics GDAL takes from overview 2
    (2, 243, 103.131, 43.978), and overview 3 to 1e-4 (11, 230, 103.42607897153351, 39.952592422557757). It
    publishes no `Checksum()` for either `.sid` file.
  * discmaster.textfiles.com shows every MrSID file on the CD-ROMs it indexes next to a full-size PNG that dexvert
    produced with `mrsiddecode` (then ImageMagick, only to drop alpha). About 1,130 such files are listed.
    `cd2cos07i01.sid` and `ABACUS.SID` from sembiance.com are among them, confirmed byte-identical. `Test.sid`,
    `oxford.sid`, `spurn.sid`, `U.SID` and `WEST.SID` are listed under the same names.
* **Other sources (rungs 1 and 3).** NIST's NBIS WSQ code (public domain) for the WSQ symbol alphabet and the 9/7
  filter taps; the WSQ standard (Bradley, Brislawn et al.) and US 5,710,835, which says the compressor "proceeds in a
  similar fashion as WSQ compression"; the `drand48` definition (POSIX) and the Microsoft C runtime's `rand` LCG
  constants for the dither. Everything else is rung 4/5: my own analysis of the files, cross-checked against the
  oracles above. For MG3: the 24 lossless OSGeo files and their PCI GeoTIFF sources as an exact oracle, and ITU-T
  T.800 (JPEG 2000, rung 3) for the zero-coding, sign and refinement context tables and the MQ coder with its
  state table, which the files turned out to use unchanged.
* **Why MG2 pixels are still refused.** The model below reproduces GDAL's statistics exactly. Against the published
  PNGs it is exact for at least 99.988% of samples on all 49 files tried. Every remaining mismatch is ±1, on a sample
  that lies within 4.6·10⁻⁴ of a rounding tie. The size and pattern of these errors point to the SDK computing in
  single precision, in an order not yet found; a test of what the deviation shares excludes fixed point and every
  float32 order tried. A decoder that is not bit-exact against a published oracle is not
  shipped.
* **Rung of the container description.** Rung 4/5: my own analysis of real files, cross-checked across files and
  against the captured values above. Where a field is settled by one file only, it is marked below.

## Files examined

| File | Source | Generation | Size | Bands | Levels | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| `mercator.sid` | GDAL autotest (fixture) | MG2, metadata | 515×515 | 1 | 4 | GeoTIFF keys, encoder settings, written 2003 |
| `mercator_new.sid` | GDAL autotest (fixture) | MG3 | 515×515 | 1 | 5 | WKT, georeference box |
| `ABACUS.SID`, `cd2cos07i01.sid`, `EXCHANGE.sid`, `oxford.sid`, `spurn.sid`, `Test.sid`, `U.SID`, `WEST.SID` | sembiance.com `mrSIDImage` | MG2 | 431×338 … 8400×6000 | 1 or 3 | 3–5 | no metadata; `oxford`, `U`, `WEST` have several lowest-level tiles |
| `meg_cr20.sid` | sembiance.com | MG3 | 640×480 | 3 | 4 | metadata before the codestream |
| `UAE_crop1_100to1.sid` | LizardTech's sample page | MG4 (`IMAGE::FORMAT` = `MrSID/MG4`) | 8065×7297 | 4 | 7 | GeoExpress 10.0.1; metadata after the codestream |
| `Tetons_200k.xyz.sid` | sembiance.com | MG4 LiDAR | — | — | — | point cloud; refused |
| `radiografia.sid`, `escanner.sid`, `aerial.sid`, `YE000057.SID`, `n2mask.sid`, `westb2.sid` and 70 more | discmaster.textfiles.com, each with its published PNG | MG2 | 352×480 … 5839×7658 | 1, 3 or 4 | 3–8 | the pixel oracle for [MG2 coding](#mg2-coding) |
| `lossless-mg3/*.sid` (24), `lossy-mg3/*.sid` (24), `lossy-mg2/*.sid` (6) | download.osgeo.org, with the PCI GeoTIFFs they were encoded from | MG3, MG2 | 512–618 px square | 1 | 5 | [MG3 and MG4: oracles](#mg3-and-mg4-oracles) |
| `995935_sw.sid` (sid3, sid4), `UAE_crop1_{10,20}to1.sid` | CT ECO, LizardTech, each with its source GeoTIFF | MG3, MG4 | 10000×10000, 8065×7297 | 3 or 4 | — | lossy; statistics only |

Only the two GDAL files are committed. The others are read by `MrSidTests.DecodesTheCorpus` when `MRSID_CORPUS`
points at them.

## Common

Every multi-byte field is big-endian. Bytes 0–3 are `msid`, and byte 4 selects the layout:

| Byte 4 | Layout |
| --- | --- |
| 1 | MG2. GDAL's pre-SDK-8 code maps every file version below 2 to MG2. |
| 3 | MG3 container. A minor version (byte 5) of 4 marks MG4. |
| 4 | MG4 LiDAR point cloud. GDAL's raster driver declines these (`raster == false`). |

## Generation 2

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | `msid` |
| 4 | 1 | 1 |
| 5 | 2 | 1 when an `FF D0` segment follows the offset table, else 0 (two files) |
| 7 | 4 | band count (1, 3) |
| 11 | 4 | wavelet levels; GDAL reports this many overviews for `mercator.sid` |
| 15 | 4 | width |
| 19 | 4 | height |
| 23 | 4 | header length = offset of the tile directory (`FF AC`) |
| 27 | 4 × 3·levels | subband offset table |
| … | 6 each | optional segments up to the header length: `FF xx` + 32-bit value |

* **Offset table.** One entry per detail subband, coarsest level first and, within a level, in the order HL
  (horizontal high-pass, vertical low-pass), LH, HH. Each entry points at that subband's block directory: `FF AC`,
  a 16-bit tag, then a 32-bit block count and the blocks (layout as for the tile directory below). The tag is the
  subband's dither offset: high byte `ox`, low byte `oy` (see [the dither](#the-dither)). Most files carry the same
  sequence, `5209 222E 207E 2877 166D 0401 503E 2266 0B39 517C 5465 4805 7008 257E 0902`, but not all of them. A
  count of 0 means the subband is absent; the finest HH usually is.
* **`FF D0` segment.** The 32-bit value is the offset of an `FF D1` metadata segment, `FF D1 00 01 00 00`, followed
  by records (below) up to an `FF D2` marker. The file ends with `FF A1`.
* **Tile directory** at the header length: the LL (lowest-resolution low-pass) subband's block directory. `FF AC`,
  the LL dither offset tag (0x001E in most files), a 32-bit block count, then per block `bands` 32-bit offsets followed by the block's
  first column, first row, last column and last row, inclusive and in coordinates of that subband. Detail subband
  directories have the same layout. A block covers at most 254 coefficients per side; `oxford.sid` (4942×5441,
  4 levels) has four LL blocks split at 253. Every non-zero band offset points at an `FF AA` Huffman block; an offset
  of 0 means that band is absent from the block (the colour-difference bands usually stop a few levels short of the
  finest).
* **`FF AA` Huffman blocks** (the patent's term): a canonical Huffman table in the JPEG DHT layout (16 code-length
  counts, then that many symbols), a 32-bit IEEE float bin width *Q* (the 0x40–0x42 byte noted before is its
  exponent), the subblock width and height (128 and 128 in every file), and one 32-bit file offset per subblock.
  The block is cut into 128×128 subblocks in raster order, edge subblocks being smaller. Each subblock offset points
  at `FF A3`, and the subblock's entropy-coded data starts right after it.
* **Byte stuffing.** As in JPEG, a data byte 0xFF is followed by 0x00, which the decoder drops. Any other byte after
  0xFF is a marker and ends the subblock.
* **Bits per sample.** There is no header field. `IMAGE::BITS_PER_SAMPLE` gives it when present; otherwise the reader
  reports 8.

## MG2 coding

What follows reproduces the published decodes as stated under [Verification](#mg2-verification). The decoder is
WSQ (FBI fingerprint standard) with three changes: a tiled block layout, a dither added in the luminance
coefficients, and a colour transform.

### Subband geometry

With `L` levels, level 1 is the finest. A level whose input is `w×h` splits it into a low-pass part of
`ceil(w/2)` columns and a high-pass part of `floor(w/2)` columns, and likewise for rows. The low-pass samples sit
at even positions. The LL subband therefore has `ceil(w/2^L) × ceil(h/2^L)` coefficients, and the level-`l` subbands
have these sizes, where `w_l, h_l` is the input size at that level:

| Subband | Columns | Rows |
| --- | --- | --- |
| HL (offset table entry `3·(L−l)`) | `floor(w_l/2)` | `ceil(h_l/2)` |
| LH (entry `3·(L−l)+1`) | `ceil(w_l/2)` | `floor(h_l/2)` |
| HH (entry `3·(L−l)+2`) | `floor(w_l/2)` | `floor(h_l/2)` |

Every count was confirmed by decoding: each subblock yields exactly its `w×h` coefficients and stops at the next
marker.

### Entropy coding

Codes are assigned canonically, as in JPEG, and read MSB first. The symbols are WSQ's (NBIS `huff_decode_data`):

| Symbol | Meaning |
| --- | --- |
| 1–100 | run of that many zero coefficients |
| 101 / 102 | next 8 bits: positive / negative coefficient |
| 103 / 104 | next 16 bits: positive / negative coefficient |
| 105 / 106 | next 8 / 16 bits: run of that many zeros |
| 107–254 | coefficient `symbol − 180` |

Coefficients fill the subblock in raster order. The LL band is coded the same way; small files code it as
nothing but symbol 103.

### Dequantisation

Band 0 (luminance, or the only band) is dithered, the other bands are not. With index `p`, bin width `Q` of its
Huffman block, and dither `n`:

    c = (p + 0.06·sign(p) + n) · Q      band 0
    c = (p + 0.06·sign(p)) · Q          other bands

An absent subband or band contributes zeros and no dither. The 0.06 comes from a fit: 0.055 and 0.065 each turn
about 150 times more pixels wrong on `radiografia.sid` (below).

### The dither

The decoder adds a fixed 128×128 table `T`, tiled over each subband with a per-subband offset:

    n(x, y) = T[(y + oy) mod 128][(x + ox) mod 128]      x, y: absolute coefficient position in the subband

* **The table.** `T[i]` (raster order, `i = 0..16383`) is `0.25 − 0.5·drand48()`, with the generator seeded by
  `srand48(0)`. That is the 48-bit LCG `X ← (0x5DEECE66D·X + 0xB) mod 2^48`, starting at `X = 0x330E`, and
  `drand48() = X / 2^48`. It was found by averaging each table cell over about 170 zero-coefficient positions in
  `Test.sid` and `ABACUS.SID` (cell values to ±0.001). Read row by row, the 128×128 array is the `srand48(0)` stream:
  the residual over all 16384 cells has a standard deviation of 0.0017 and a maximum of 0.0087, which is the
  measurement noise.
* **The offsets** are stored in the file. The 16-bit tag after each `FF AC` (the LL tile directory and each
  subband directory) is the offset of that subband: high byte `ox`, low byte `oy`. The encoder evidently drew them
  from the Microsoft C runtime LCG `S ← (214013·S + 2531011) mod 2^32`, output `(S >> 16) & 0x7FFF`, from `S = 0`,
  taking each draw `>> 8`, `ox` first, one pair per subband from LL down to the finest HH. That is why most files
  carry the same tags, (30, 0), (9, 82), (46, 34), … as `(oy, ox)`. It does not matter to a decoder: files that
  deviate carry their own tags and decode correctly with them. `aerial.sid` repeats the level-5 tags at level 6;
  `YE000057.SID` carries a sequence that matches no draw from that generator.

### Wavelet

The synthesis bank is the WSQ / CDF 9/7 biorthogonal pair with orthonormal scaling (low-pass DC gain √2 per
dimension, so the LL coefficient is `2^L` times the pixel mean). The taps are NBIS's `lofilt`/`hifilt`. Equivalently,
in JPEG 2000 lifting (α −1.586134342, β −0.052980118, γ 0.882911076, δ 0.443506852, K 1.230174105), the low-pass
coefficients are scaled by `K/√2` and the high-pass by `√2/K` before the four inverse lifting steps. Both ends use
whole-sample symmetric extension. At each level the columns are synthesised, then the rows. Doing rows first gives
the same result in exact arithmetic.

### Colour

Three-band files are YIQ with two-decimal coefficients. The encoder's forward matrix

    Y = 0.30 R + 0.60 G + 0.10 B
    I = 0.60 R − 0.28 G − 0.32 B
    Q = 0.21 R − 0.53 G + 0.32 B

was fitted by least squares from `ABACUS.SID` (each coefficient to within 5·10⁻⁵ of the value above). Decoding
applies its exact inverse:

    R = Y + 0.945216·I + 0.632716·Q
    G = Y − 0.289352·I − 0.601852·Q
    B = Y − 1.099537·I + 1.712963·Q

The standard NTSC matrices are 3.5% of pixels worse. Each sample is then rounded half up and clamped to 0..255.

The one four-band file (`Three MrSID Women.sid`, `IMAGE::COLOR_SCHEME` 2) is not covered. Its band 0 behaves as a
luminance band and band 3 is strongly anti-correlated with brightness, which points to CMYK with the first three bands
YIQ-transformed. Its published PNG, however, went through dexvert's ImageMagick step after `mrsiddecode`, and no
simple CMYK-to-RGB rule (`(255−C)(255−K)/255`, subtraction, or `RGB·(255−K)/255`) reproduces it (best mean error
17.6 levels). That PNG cannot serve as an oracle for the codec until the conversion is known.

### MG2 verification

The model was run in double precision. On `mercator.sid` it reproduces every GDAL statistic exactly: full resolution
(0, 255, 103.319, 55.153), overview 2 (2, 243, 103.131, 43.978), and overview 3 to the last printed digit (11, 230,
103.42607897153351, 39.95259242255776). Overview `k` is the synthesis stopped `k+1` levels early and divided by
`2^(k+1)`.

The published PNGs, from discmaster's `mrsiddecode` conversions (the double-precision model; the dither offsets
taken from the tags):

| File | Bands, levels, size | Pixels equal | Mismatches |
| --- | --- | --- | --- |
| `cd2cos07i01.sid` | 3, 4, 431×338 | 99.992% | 35 |
| `Test.sid` | 3, 4, 1400×1400 | 99.992% | 457 |
| `ABACUS.SID` | 3, 3, 1748×1472 | 99.996% | 344 |
| `n2mask.sid` | 3, 4, 352×480 | 99.997% | 14 |
| `westb2.sid` | 3, 4, 1250×862 | 99.994% | 185 |
| `escanner.sid` | 3, 4, 2754×3704 | 99.997% | 978 |
| `radiografia.sid` | 1, 4, 4452×3465 | 99.997% | 482 |
| `aerial.sid` | 3, 6, 1046×1033 | 99.997% | 108 |
| `YE000057.SID` | 1, 6, 4796×3467 | 99.993% | 1190 |
| 40 files drawn at random from the BNSC discs | 1 or 3, 4–5, up to 3939×3015 | 99.988–99.999% | 7 … 1718 per file |

Every mismatch in every file is ±1, and the model's value for that sample lies within 4.6·10⁻⁴ of a rounding tie.
No sample that is further from a tie disagrees.

### The rounding ties

The disagreement at ties was characterised on `radiografia.sid` (one band, so no colour step) by a probit fit. Each
pixel within 10⁻³ of a tie tells on which side of the tie the SDK's value fell.

* The SDK's deviation from exact arithmetic has a standard deviation of about 4.4·10⁻⁷ times the sample value (2.1·10⁻⁵
  at 32–64, 1.1·10⁻⁴ at 224+). That is the size of float32 arithmetic: about 7 ulps of the output.
* It also has a bias that depends on parity. Relative to the value it is +0.5·10⁻⁷ at (even row, even column), +3·10⁻⁷
  at even/odd and odd/even, and +4.3·10⁻⁷ at (odd, odd). That suggests the odd-phase synthesis taps differ slightly from
  the exact 9/7 values. Seven-decimal taps (0.7884856, 0.4180923, −0.0406894, −0.0645389 / 0.8526987, …) give a DC gain
  pattern close to this, and reduce the mismatches on `radiografia.sid` from 482 to 407, but not to zero. A probit fit of
  all nine taps does not settle on any recognisable rounding.
* Implementations tried, each on its own or combined with the tap sets above (exact, float32, 6-, 7-, 8- and 9-decimal),
  all leave 336–1160 mismatches on `radiografia.sid`:
  * convolution in double, in float32, and with float32 storage around double or extended sums, in four tap orders;
  * NIST NBIS `join_lets` (the WSQ reference synthesis, public domain) with the matching synthesis filters;
  * float32 lifting in three scaling forms, five step forms and four constant precisions (exact, 10, 7 and 6 digits),
    and in JPEG 2000 normalisation (`K`, `2/K`) with an exact ½ per level;
  * columns first or rows first;
  * five dequantisation forms (float or double, δ and dither added before or after the multiplication);
  * float32 versus double YIQ, and four final rounding rules.

  Pure float32 lifting gives deviations of the same size as the SDK's, about 4.4·10⁻⁷ relative. Float32 convolution
  gives about half that. Lifting therefore looks like the more likely family.

#### Which arithmetic the deviation shares

Counting mismatches cannot tell a candidate that gets half of the SDK's arithmetic right from one that gets none of it
right. A sharper test was used instead. For a candidate *X*, take its deviation from exact arithmetic,
`e = v_X − v_exact`, at every tie pixel (`|frac(v) − ½| < 2·10⁻³`). Then fit the SDK's side of each tie by logistic
regression on `(frac(v) − ½ + b·e) / v`, with one intercept per pixel parity. *b* ≈ 1 means *X* reproduces the SDK's
deviation; *b* ≈ 0 means *X* shares none of it.

Rounding errors depend chaotically on their inputs, so a single 1-D pass can only be tested on its own when its inputs
are already exact. That is true of the coarsest level's column and row passes, which read the dequantised coefficients
directly. Each pass's own error is propagated to the output in double. The test is sensitive: it picks out the
direction of float32 tap rounding at 19σ. Results on `radiografia.sid` (61,730 ties), repeated on `YE000057.SID`
(66,455 ties, 6 levels) where noted:

* **The deviation is relative, which rules out fixed point.** Its spread is 3.8·10⁻⁷, 3.8·10⁻⁷ and 4.2·10⁻⁷ of the
  value in the ranges 32–64, 64–128 and 128–256. Fixed-point arithmetic gives an error that does not grow with the
  value. That covers 16.16 data, Q15/Q13 taps, integer lifting with shifts, and integer dequantisation with a
  fixed-point bin width.
* **It is mostly not deterministic.** One fit tried first-order perturbations of every tap, per level and direction
  (72 parameters), plus gain, δ and dither scale per subband (39 more). It explains only part of the deviation: the
  spread falls from 3.6·10⁻⁷ (parity biases only) to 3.1·10⁻⁷ and the errors from 482 to 323. Fitted separately, the two files give
  different taps. On held-out ties, a bias per (row mod 4, column mod 4) helps, but per position mod 8 or 16 it does
  not.
* **It adds up per wavelet level, at the size of float32 lifting.** The spread is 3.6·10⁻⁷ with 4 levels and
  4.6·10⁻⁷ with 6, about 1.8·10⁻⁷ per level. A float32 lifting pass adds about 1.4·10⁻⁷ and a float32 convolution
  pass about 0.6·10⁻⁷.
* **No evaluation order tested shares any of it**, from the first pass on. For whole candidates, with the
  tap-rounding direction fitted separately:
  * float32 convolution, natural, folded-pair and split-phase orders: *b* −0.17 to −0.01 ± 0.07 (`YE000057.SID`:
    −0.03 to −0.01 ± 0.05);
  * the same with JPEG 2000 normalisation (Table F.4 taps, low-pass DC gain 2) instead of NBIS's: *b* −0.08 to
    +0.02 ± 0.07;
  * float32 lifting: *b* −0.03 ± 0.03;
  * every pass evaluated in double and stored as float32 (x87 at 53- or 64-bit precision control): *b* −0.28 to +0.01
    ± 0.12 (`YE000057.SID`: −0.25 to +0.25 ± 0.1).

  First-pass grid: 816 coefficients, none above 0.43. It crossed eight float32 dequantisation forms with 36
  synthesis forms:
  * dequantisation: operand orders of `(p + 0.06·s + n)·Q`, products taken separately, the table computed in float,
    or computed in double and stored;
  * lifting in eight step forms, including fused multiply-add, with the K scaling before, after or as a division;
  * the 2-D scaling combined per subband (LL·K²/2, HH·2/K², HL and LH unscaled), in the data or in the bin width;
  * convolution in natural, folded, reversed-folded, split, and fused multiply-add order.

  A matching first pass would give *b* ≈ 1. The coefficients scatter as noise, with a spread of 0.16 against
  standard errors of about 0.1. For tiny stage errors, such as double-evaluated passes, single-pass coefficients
  scatter more than their standard errors suggest, so only whole-candidate *b* is quoted for those.
* **Precision control and output conversion are excluded by size.** At 53- or 64-bit precision the deviation would
  be near 10⁻¹⁵; 24-bit precision control is float32. FISTP round-to-even, `(int)(v + 0.5f)` and similar rules only
  change samples within about 10⁻⁵ of a tie, while the SDK's deviation is 2·10⁻⁵ to 10⁻⁴ there. A dither added as an
  integer after rounding contradicts the dither table, which was fitted in the coefficient domain.

So the SDK's deviation is float32 rounding noise that accumulates level by level, but it is not the rounding of any
order tried, not even in the first pass. Two explanations remain open:
* a dequantisation form not on the list, which would make every later stage look independent;
* a different structure for the synthesis, such as strip-wise or line-buffered evaluation with other intermediate
  storage.

### MG2: what is still open

* **Bit-exactness at rounding ties.** The SDK's floating-point evaluation is unknown. Its deviation is float32
  noise that builds up per level and that none of the orders above share (see
  [Which arithmetic the deviation shares](#which-arithmetic-the-deviation-shares)). Without it, between 1 in 10,000
  and 1 in 100,000 samples differ by 1 from the published decodes, always at a tie. The GDAL statistics are not fine
  enough to see this.
* **Four-band MG2.** See [Colour](#colour). Also every MG2 sample deeper than 8 bits; none was found.

### MG3 and MG4: oracles

discmaster's ~1,130 MrSID files are all MG2 (byte 4 = 1 in every file sampled from every disc; the discs predate MG3).
No published decode of an MG3 or MG4 raster exists beyond GDAL's statistics for `mercator_new.sid` (MG3: full resolution
0, 255, 103.112, 52.477; overview 0, 255, 102.684, 51.614). There is a better oracle, though: files encoded from rasters
that are published alongside them. A lossless file must decode to its source exactly.

| Set | Where | Generation | Pairing | Use |
| --- | --- | --- | --- | --- |
| `lossless-mg3/*.sid`, 24 files, 512–618 px, 1 band, 135–307 KB | `download.osgeo.org/gdal/data/mrsid/` | MG3 (`03 00 1A 71`) | the PCI GeoTIFF samples at `download.osgeo.org/geotiff/samples/pci_eg/`, uncompressed; name, byte size (`IMAGE::INPUT_FILE_SIZE`) and size agree for all 24 | exact oracle, if the files are lossless as their directory says (235,945 bytes for the 265,225-byte `mercator.tif` fits lossless coding; nothing in the metadata says so) |
| `lossy-mg3/*.sid`, the same 24 at about 10:1 | same | MG3 | same sources | statistics only |
| `lossy-mg2/*.sid`, 6 files | same | MG2 | same sources | statistics only; the stored statistics equal the source's |
| CT ECO 2016 orthophoto tile `995935_sw`, 10000×10000 | `cteco.uconn.edu` (`tiles/{Tif,sid3,sid4}`) | MG3 (3 of 4 bands, `REORDERED-BANDS`) and MG4 (4 bands), both 20:1 | the 4-band GeoTIFF of the same tile, same extent | statistics only |
| `UAE_crop1_{10,20,100}to1.sid`, 8065×7297 | LizardTech's sample page | MG4 | the 23316×16298 source GeoTIFF it was cropped from, at pixel offset (5823, 4927) | statistics only |

`meter.tif`/`oblqmerc.tif` and `spaf27.tif`/`spif83.tif` have identical pixels, so their lossless files must decode
to the same image (and their codestreams are byte-identical). The lossless/lossy pairs established the plane index,
the block layout, the wavelet and the coder (see [MG3 codestream](#mg3-codestream)): all 24 lossless files decode to
their sources exactly.

## Generations 3 and 4

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | `msid` |
| 4 | 1 | 3 |
| 5 | 1 | minor version: 0 (MG3 files), 4 (the MG4 file) |
| 6 | 2 | differs per encoder (0x1A6F, 0x1A71, 0x0061); unknown |
| 8 | 2 | 0x0103 in all three |
| 0x1A | 4 | width |
| 0x1E | 4 | height |
| 0x22 | 1 | wavelet levels (4, 5, 7) |
| 0x24 | 1 | band count (3, 1, 4) |
| 0x25 | 1 | 0x20 in all three; unknown |
| 0x27 | 1 | 0x40 in all three; unknown |
| 0x28 | 1 | bits per sample (8 in all three) |
| 0x30 | 4 | differs (`FF 0A 08 0A`, `FF 01 01 01`, `FF 4A 08 0A`); unknown |
| 0x38 | 2 | 0x0004 in all three |
| 0x3A | | boxes, to the end of the file |

The same 515×515 picture has 4 levels in its MG2 file and 5 in its MG3 file, and the MG2 file's own
`IMAGE::COMPRESSION_NLEV` says 4. Byte 0x22 is read as the level count on that basis. Only the MG2 count is confirmed
by GDAL.

Boxes, with a 64-bit payload length as the last field of the box header:

| Header | Payload |
| --- | --- |
| `02 43 01` + length | metadata: 32-bit length − 4, `00 01 00 00`, records up to `FF FF FF FF` |
| `02 43 03` + length | georeference: 32-bit 49, one byte (1), then six 64-bit floats: centre X and Y of the top-left pixel, centre X and Y of the bottom-right pixel, pixel width, pixel height (negative) |
| `04 03` + length | codestream (MG3 `meg_cr20.sid`) |
| `44 03 00 01` + length | codestream (`mercator_new.sid`, the MG4 file) |

The MG3 files store metadata, then the georeference box (if any), then the codestream. The MG4 file stores the
codestream first. Every codestream payload begins `01 02 00 00 00 00 00 00`.

### MG3 codestream

Recovered from the 24 lossless and 24 lossy OSGeo files (rung 4: my own analysis), with the context tables and the MQ
coder taken from JPEG 2000 (ITU-T T.800 Annexes C and D, rung 3) once the files showed they are those. Everything in
this subsection up to "What is still open" is **checked on all 48 files**: the plane lengths walk every file's data
exactly to the start of its index, the index entry count equals the stored count, the block layout reproduces every
file's slot count and its present/absent slots, and decoding the 24 lossless files gives their source rasters exactly
(every sample of every file). `mercator_new.sid`, GDAL's MG3 fixture, follows the same rules.

**Payload header** (after `01 02 00 00 00 00 00 00`, all big-endian):

| Offset in payload | Size | Field |
| --- | --- | --- |
| 2 | 8 | number of index entries (= coded planes) |
| 10 | 8 | offset of the index, from payload start; the plane data runs from payload offset 18 to it |

(The earlier reading "16-bit value, 64-bit length *n*" was the same bytes split at the wrong place: the first field
is a 64-bit plane count, the second is `18 + data length`.) The 0x3A-byte fixed header is byte-identical between the
lossless and the lossy encode of an image; losslessness is not signalled anywhere.

**Index.** A byte string to the end of the payload, made of two token kinds that share one variable-length integer:
the first byte carries 5 value bits (bits 0–4) and bit 5 = another byte follows; every following byte carries 6 value
bits (bits 0–5) and bit 6 = another byte follows; groups are least significant first.

* *Skip* — first byte `0x00–0x3F` (bits 7 and 6 clear): advance the plane counter by the value.
* *Plane* — first byte `1Fmvvvvv` with bit 7 set: one coded plane at the current counter (then advance by 1). Bit 6
  `F` is the plane's mode flag (see below); the value is the plane's **byte length** (excluding its 2-byte header).
  Example: `A3 01` = 3 + 1·32 = 35; `F8 13` = flag 1, 24 + 19·32 = 632.

The OSGeo files never need a second continuation byte, so they read the same under the earlier "5 bits per byte"
reading; `mercator_new.sid` does (`3E 21` = 30 + 33·32 = 1086 skipped planes), and only the 6-bit reading makes its
111 planes, 13,519 data bytes and 154 slots come out right. A first byte `0x40–0x7F` has not been seen in a file this
reading covers (see what is still open).

The plane counter is a global plane number: slot *s* = SBC *s*/32, bit-plane 31 − (*s* mod 32). Each SBC (subband
block) thus owns 32 numbers and its coded planes run from its top bit-plane down; a skip covers the planes missing
between two coded ones (the "skip markers" of WO 02/45017). Lossy files are lossless files with trailing planes
removed per SBC: their plane tokens are byte-identical to the lossless ones they keep, and their data is the
lossless data with the same planes cut — WO 02/45017's rate control by whole planes.

**Plane data.** In index order, each plane is a 2-byte header followed by its `length` bytes. The header is the top
half of an IEEE-754 single (bfloat16): the plane's distortion reduction ("MSE field" of WO 02/45017). It is not
needed to decode. It equals Σ(error² before − error² after) with midpoint reconstruction, times a per-subband weight
(1 for the coarsest LL, about 2⁻⁶ for level-4 HH, about 2⁻¹⁰ for level-1 HL), to the 1 % the 8-bit mantissa allows.

**Subbands and blocks.** Level *k* splits LL(*k*−1) (LL0 = image) into low = ⌈n/2⌉ and high = ⌊n/2⌋ samples in
each direction (low on even samples): HL = (low rows, high cols), LH = (high rows, low cols), HH. Every subband is
cut into 64×64 blocks (SBCs), edge blocks smaller. A *row group* of level *k*, block row *r*, is a run of slots:
first one empty slot per LL(*k*) block column (the LL is not coded at that level), then the HL blocks of row *r*
left to right, then LH, then HH — each subband contributing only the blocks that exist in its own (smaller) grid.
Row groups are emitted in this order:

1. For every **full** block row of level 1 (64 LL1 rows present), its group; after the 2*j*-th full level-1 row, the
   level-2 group *j*−1 if that row is full, and so on recursively upwards (a full level-*k*+1 row follows the second
   of its two level-*k* rows).
2. Then one slot holding the coarsest LL, then the remaining (partial, or never emitted) rows from the coarsest
   level to the finest, each as a row group.

For 512×512 at 5 levels that is L1r0, L1r1, L2r0, L1r2, L1r3, L2r1, L3r0, LL5, L5r0, L4r0 (93 slots). For 578×594:
L1r0, L1r1, L2r0, L1r2, L1r3, L2r1, L3r0, LL5, L5r0, L4r0, L3r1, L2r2, L1r4 (161 slots). A slot with no plane is
either an LL placeholder or a block whose coefficients are all zero (only 1–2 sample corner blocks were seen in the
lossless files; the lossy ones drop whole blocks).

**Wavelet.** The reversible 5/3 (LeGall) lifting, with both steps rounded to nearest, ties to even:

    d[i] = x[2i+1] − ⟨(x[2i] + x[2i+2]) / 2⟩
    s[i] = x[2i]   + ⟨(d[i−1] + d[i]) / 4⟩

Ends use whole-sample symmetric extension (x[−1] = x[1], x[n] = x[n−2]; equivalently d[−1] = d[0] and, for odd
*n*, d[no] = d[no−1]). Each level transforms the **rows first** (horizontal split), then the columns; the decoder
undoes columns, then rows. No offset is subtracted: the coarsest LL holds pixel-scale values. Every bit of every raw
plane of the 48 files agrees with these coefficients. The ±1 against the usual JPEG 2000 5/3 (floor, offset +2 in the
update) that the first analysis saw "about once every 30 coefficients" is exactly the tie rule: in level-1 HH the
rounding at the column step went up precisely when ⌊s/2⌋ was odd. Columns first, or any floor/ceiling/half-up
variant, explains at most 90 % of the HH coefficients.

**Bit-plane coding.** A block's coded planes are decoded from its top plane down. Each plane is **one raster pass**
over the block (row by row, left to right), with JPEG 2000's context formation but none of its stripes or three
passes:

* a coefficient already significant (from a higher plane) gets a **refinement** bit, context 14 for its first
  refinement when none of its 8 neighbours is significant, 15 when one is, 16 for later refinements;
* any other coefficient gets a **significance** bit, its context from T.800 Table D.1 (the LL/LH table, the same with
  horizontal and vertical counts exchanged for HL, the HH table) over the 8 neighbours inside the block; neighbours
  outside the block count as insignificant;
* a newly significant coefficient then gets a **sign** bit in the context of T.800 Table D.3 and XORed with its
  prediction bit (H = sign of the sum of the left and right neighbours' signs, V likewise for up and down; predict
  H if non-zero, else V, else positive).

"Significant" is the state as the decoder knows it at that moment: set by higher planes, or earlier in this plane's
raster. On utm11-27 and mercator the XOR rule predicts every one of the 269,641 raw sign bits.

**Plane modes.** A flag-0 plane is MQ-coded (T.800 Annex C, standard initialisation, one codeword per plane, past its
end the decoder reads 1-bits). The 19 contexts start in JPEG 2000's states (context 0 in state 4, context 17 in state 3,
context 18 in state 46, all others 0, MPS 0) at the block's top plane and **carry over** from one flag-0 plane to the
next within the block; reset per plane, the second plane of most blocks fails within a few dozen decisions. Contexts 17
and 18 are never used. A flag-1 plane carries the same decisions as plain bits, most significant first, in the same
order; lower planes are always raw once one is. No `FF` in any flag-0 plane is followed by a byte above `8F`, as MQ
byte stuffing requires.

**Reconstruction.** Lossless: the decoded integers, inverted, are the pixels. Lossy: a block whose lowest decoded plane
is *p* > 0 leaves every significant coefficient's lower *p* bits open; this decoder fills them with the midpoint
2^(*p*−1). That choice is not recovered: for `mercator_new.sid` it gives mean 103.141 and standard deviation 52.681
against GDAL's (SDK) 103.112 and 52.477, and no offset from 0.3 to 0.56, in integer or floating-point synthesis,
brings both the mean and the 65×65 overview statistics (102.684, 51.614) into line.

### MG3: what is still open

* **More than one band.** The 3-band CT ECO 2016 MG3 tile (and the 3-, 4- and 5-band MG4 files) carry the same
  payload header, but their index does not parse under the rules above (73,014 plane tokens where 73,037 are stated),
  so there are token kinds not yet seen — first bytes `0x40–0x7F` are the obvious candidate. The band layout and any
  colour transform are unknown, and no multi-band file has an exact oracle.
* **A coarsest LL larger than one 64×64 block**, and images large enough to need it (more blocks per row group than
  any sample shows). The decoder refuses both rather than guess; it also refuses any file whose index does not end
  exactly on the last slot of the layout above.
* **The vendor's lossy reconstruction** (see above). Lossy files decode, but not provably as the SDK does.
* **MG4.** No lossless MG4 file and no published MG4 decode exists, so nothing could show its coding to be MG3's.

The grammar of the box headers is inferred from three files and is a hypothesis. The reader stops at any byte it does
not recognise as a box start, and refuses a file with no codestream box or with a box that runs past the end. The MG3
composite (mosaic) layout has not been seen.

The pixel geometry matches GDAL in both files that have it. Both georeference boxes give GDAL's geotransform once
half a pixel is taken off the stored centre: GDAL's tests for `mercator_new.sid`, and the `.aux.xml` GDAL wrote
beside `UAE_crop1_100to1.sid`.

## Metadata records

The same layout is used in all generations:

| Field | Size |
| --- | --- |
| length = key length + 16 | 4 |
| key | length − 16 |
| NUL | 1 |
| type | 4 |
| element count | 4 |
| dimension count | 4 |
| each dimension | 4 |
| elements | count × size; strings NUL-terminated |

The record length covers the key only, so a record of an unknown type cannot be skipped. The reader stops there and
sets `HasUnreadMetadata`.

| Type | Values | Settled by |
| --- | --- | --- |
| 1 | `uint8` | `IMAGE::NO_DATA_VALUE` (three zeros) |
| 2 | `uint16` | `IMAGE::BITS_PER_SAMPLE` = 8, GeoTIFF key codes (4267, 9001, 32640) |
| 3 | `uint32` | `IMAGE::WIDTH`, `IMAGE::HEIGHT` agree with the header |
| 5 | strings | `IMAGE::WKT`, `IMAGE::INPUT_NAME` |
| 6 | `float32` | `IMAGE::TARGET_COMPRESSION_RATIO` ≈ 15 (0x416FFFFF), `COMPRESSION_GAMMA` = 2.0 |
| 7 | `float64` | `IMAGE::INPUT_FILE_SIZE` = 921600 = 640·480·3 for an 8-bit RGB input |
| 10 | 4-byte integer, read as signed | `IMAGE::COMPRESSION_VERSION` = 1, 4, 1 (one file) |

Types 4, 8 and 9 have not been seen. The list starts with `IMAGE::SOM` and ends with `IMAGE::EOM` (both `uint16` 1).
GeoTIFF keys appear as `GEOTIFF_NUM::<code>::<name>` (value) and `GEOTIFF_CHAR::<name>` (value name).
`IMAGE::COLOR_SCHEME` is 0 in the RGB MG3 file, 3 in both grey files and 13 in the four-band MG4 file, whose
`IMAGE::MODIFICATIONS` reads `COMPRESSED CROPPED OPAQUE-ALPHA`. The code-to-colour-space mapping is not known, so
the reader reports 1 band as grey, 3 as RGB and any other count as "N bands".

When there is no georeference box, the georeferencing comes from `IMAGE::XY_ORIGIN` (the centre of the top-left
pixel) together with `IMAGE::X_RESOLUTION` and `IMAGE::Y_RESOLUTION`. Both resolutions are stored as positive
distances, and rows run south, which reproduces GDAL's geotransform for `mercator.sid`.

## Unknown

* MG2: the items under [MG2: what is still open](#mg2-what-is-still-open).
* MG3 beyond one 8-bit band and one coarsest-LL block, and the vendor's lossy reconstruction (see
  [MG3: what is still open](#mg3-what-is-still-open)); MG4's coding, for which no exact oracle exists.
* The unnamed fixed-header fields listed above, the meaning of `IMAGE::COLOR_SCHEME` codes, and metadata types 4, 8
  and 9.
* MG3/MG4 composite (mosaic) files, 16-bit and floating-point MG4 rasters, and lossless MG4 files. No sample of any of
  them was available.
* Writing. Even with the coding known, the only encoder is Extensis' commercial GeoExpress, and the DSDK licence
  forbids using the DSDK for developing encoders. There is nothing to verify a writer against.
