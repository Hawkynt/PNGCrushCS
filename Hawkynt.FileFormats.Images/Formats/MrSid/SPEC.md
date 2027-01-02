# MrSID (`.sid`) — derived container, MG2, MG3 and MG4 coding description

LizardTech, now Extensis, never published MrSID. This document comes from reading the files. It covers the container
that `MrSidReader` reads: the fixed headers of generations 2, 3 and 4, the metadata database and the georeferencing.
For generation 2 it also describes the coding — Huffman blocks, quantisation, the decoder's dither, the wavelet and
the colour transform — recovered from the files and checked against decoded output that other people published
(see [MG2 coding](#mg2-coding)). MG2 decodes exact except for ±1 at rounding ties on ≤0.0095% of samples (on all 82
files with a published decode; ≤0.0087% on the 49 of the first verification), so one- and three-band 8-bit MG2 pixels are
decoded with that deviation stated, and so are four-band (CMYK) ones, converted to RGB (see [Colour](#colour)); [The rounding ties](#the-rounding-ties) and
[MG2: what is still open](#mg2-what-is-still-open) say where it comes from. For MG3 there are lossless files with
their source rasters (see [MG3 and MG4: oracles](#mg3-and-mg4-oracles)). Against them the whole MG3 coding is
recovered — framing, plane index, block layout, wavelet, context model and MQ coder (see
[MG3 codestream](#mg3-codestream)) — and all 24 decode to their sources exactly, so single-band 8-bit MG3 pixels are
decoded. Multi-band MG3 and MG4 files use the same coding with the bands interleaved block by block; an MG4 tile with
its source verifies that bit for bit. Three-band files add a reversible colour transform on the wavelet coefficients,
the integer lifting factorisation of LizardTech's US 7,454,084 applied to the YIQ matrix; it reproduces every kept bit
of a three-band MG3 tile whose source is exact (see [MG3 and MG4: bands](#mg3-and-mg4-bands)), so three-band 8-bit MG3
pixels are decoded too. MG4 pixels are decoded for the three band layouts seen: R, G, B, near infrared and alpha
without transform; colour plus alpha; and colour, near infrared and alpha (see [MG4 pixels](#mg4-pixels)). Two
Indiana tiles of the last layout match their sources in every kept bit, through the colour transform, and the first
layout is decoded at 16 bits too: two 16-bit tiles from New Jersey match their 16-bit sources in every kept bit. Lossy files fill their cut bit-planes as
the vendor's decoder does: (2^*p* − 1)/2, rounded down and up alternately along each block. That rule was recovered
from North Carolina's GDAL conversions of its MG3 tiles, which it reproduces to the last JPEG coefficient, and it gives
GDAL's 2005–2007 checksum and statistics of `mercator_new.sid` exactly (see [MG3 codestream](#mg3-codestream),
"Reconstruction"). MG4 files fill their cut planes the same way: two lossy four-band MG4 tiles of the City of Brampton
decode to exactly the samples its ArcGIS Image Server renders from those very files, every one of 75,135,060 per
tile.
The sources searched for oracles, and what each held, are listed under [Oracle search](#oracle-search).

## Provenance, and the MG2 deviation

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
  restrictions to pass down to every sublicensee. The licence is published at
  `https://www.lizardtech.com/mrsidsdkeula` (where Extensis' download page redirects) and shipped with OSGeo4W's
  `gdal-mrsid` package. It (§1.1, §1.2, §1.4) allows the SDK only inside products that view `.sid` files through it, and not for
  checking another decoder. The SDK was not installed or run for the investigation. GeoViewer, Extensis' free viewer,
  is limited to "internal business use only" (§1.2) and forbids publishing "any results of any benchmark tests run on
  the Software" (§1.4).
* **Oracles: decoded output published by others.** The following published evidence serves as an oracle:
  * GDAL's autotest (`autotest/gdrivers/mrsid.py`, MIT) asserts SDK statistics for `mercator.sid`: full resolution
    (min 0, max 255, mean 103.319, std 55.153), the "approximate" statistics GDAL takes from overview 2
    (2, 243, 103.131, 43.978), and overview 3 to 1e-4 (11, 230, 103.42607897153351, 39.952592422557757). Its
    current version asserts no `Checksum()` for either `.sid` file, but its history does: from the first revision
    (CVS 1.1, February 2005) until commit 14e4956 ("cleanup .aux.xmls, avoid checksums", November 2007) it asserted
    `GDALChecksumImage` values of 54132 for `mercator.sid`, 12816 for its overview 3, and 26456 for `mercator_new.sid`
    (see [GDAL checksums](#gdal-checksums)).
  * discmaster.textfiles.com shows every MrSID file on the CD-ROMs it indexes next to a full-size PNG that dexvert
    produced with `mrsiddecode` (then ImageMagick, only to drop alpha). About 1,130 such files are listed.
    `cd2cos07i01.sid` and `ABACUS.SID` from sembiance.com are among them, confirmed byte-identical. `Test.sid`,
    `oxford.sid`, `spurn.sid`, `U.SID` and `WEST.SID` are listed under the same names.
  * North Carolina's orthophoto program publishes its 1995–2009 tiles as MrSID beside JPEG-compressed COGs that GDAL
    made from those very files (`s3://dit-cgia-gis-data/orthoimagery-program/tiles/<year>/{sids,cogs}/`). For the MG3
    years they are the only decode of a lossy MG3 file by the vendor's software found, and they settled its
    reconstruction rule (see Reconstruction).
* **Other sources (rungs 1 and 3).** NIST's NBIS WSQ code (public domain) for the WSQ symbol alphabet and the 9/7
  filter taps; the WSQ standard (Bradley, Brislawn et al.) and US 5,710,835, which says the compressor "proceeds in a
  similar fashion as WSQ compression"; the `drand48` definition (POSIX) and the Microsoft C runtime's `rand` LCG
  constants for the dither. Everything else is rung 4/5: my own analysis of the files, cross-checked against the
  oracles above. For MG3: the 24 lossless OSGeo files and their PCI GeoTIFF sources as an exact oracle, and ITU-T
  T.800 (JPEG 2000, rung 3) for the zero-coding, sign and refinement context tables and the MQ coder with its
  state table, which the files turned out to use unchanged. For the three-band colour transform, LizardTech's own
  patents (rung 3): US 7,454,084 B2 (Faber and Dougherty, "Method of generating matrix factors for a finite-dimensional
  linear transform"), which describes the factorisation used, and its parent US 7,218,789 B2 / WO 02/45005, whose
  claim 17 names "a RGB-to-YIQ color transform"; the patent gives the method and a worked YCbCr example, not MrSID's
  constants, which were then derived and checked against the CT ECO 2016 tile.
* **Why MG2 pixels are decoded although not bit-exact.** The model below reproduces GDAL's statistics exactly.
  Against the published PNGs it is exact for at least 99.9905% of samples on all 82 files (99.9913% on the 49 of the
  first verification). Every remaining mismatch is ±1, at a rounding tie. Its synthesis taps are the 9/7 taps rounded
  to seven significant digits and held as float32 ([The synthesis taps](#the-synthesis-taps)): that removes a bias of
  the SDK's output against exact taps and a third of the mismatches. What remains is noise of the size of single
  precision, in an evaluation order not yet found; a test of what the deviation shares excludes fixed point, directed
  rounding and every float32 order tried. The deviation is far below what the eye or any statistic GDAL publishes can
  see, it is bounded and characterised, and the alternative is no MG2 pixels at all, so `MrSidMg2Decoder` ships the
  double-precision model with the deviation documented rather than refusing.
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
| `070701.sid` (2008, Orange), `0505.sid` (2007, Dare), `c2005_0607_005.sid` (2005, Wake) | NC OneMap, `s3://dit-cgia-gis-data/orthoimagery-program/tiles/<year>/sids/`, each with the COG GDAL made from it (`…/cogs/`) | MG3 | 10000², 5000² | 3 | 8, 7 | lossy, 30:1 and 20:1; the vendor-decode oracle for the reconstruction |
| `IN2021_00701998_06.sid` (2021), `in2026_28222356_03.sid` (2026) | Indiana IGIO, `s3://gisimageryingov/imagerymrsid/statewide/<year>/`, each with the uncompressed four-band TIFF it was encoded from (`imageryraw/…`) | MG4 | 5000×5000 | 5 | 11 | lossy, 20:1; colour, near infrared, alpha; every kept bit exact against the TIFF |
| `A15B12.sid` 2015 and 2020, MG4 and MG3 | New Jersey OGIS, `s3://njogis-imagery/{2015/sid,2015/MG3,2020/MG4,2020/MG3}/`, each with the 16-bit four-band COG of the same tile (`2015/cog`, `2020/cog`) | MG4 (16-bit), MG3 (8-bit) | 5000×5000 | 5 or 3 | 11, 7 | lossy; MG4 kept bits exact against the COG |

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
dimension, so the LL coefficient is `2^L` times the pixel mean): NBIS's `lofilt`/`hifilt`, or equivalently JPEG 2000
lifting (α −1.586134342, β −0.052980118, γ 0.882911076, δ 0.443506852, K 1.230174105) with the low-pass coefficients
scaled by `K/√2` and the high-pass by `√2/K`. The decoder applies it as a convolution of the interleaved line (low-pass
coefficients at even positions, high-pass at odd), with the taps rounded to seven significant digits and held as
float32:

| Output | Offsets −4 … 4 (the low-pass taps on even positions, the high-pass on odd) |
| --- | --- |
| even | — 0.02384947 −0.04068942 −0.3774029 **0.7884856** −0.3774029 −0.04068942 0.02384947 — |
| odd | 0.03782846 −0.06453888 −0.1106244 0.4180923 **0.8526987** 0.4180923 −0.1106244 −0.06453888 0.03782846 |

A line of one sample is that sample times `K/√2`. Both ends use whole-sample symmetric extension. At each level the
columns are synthesised, then the rows; doing rows first gives the same result in exact arithmetic. The sums are taken
in double precision. Why these taps and not the exact ones: [The synthesis taps](#the-synthesis-taps).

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

#### Four bands: CMYK

The one four-band file seen, `Three MrSID Women.sid` (3423×2687, `IMAGE::COLOR_SCHEME` 2), is CMYK. Its bands
are synthesised exactly as above (the dither in band 0 only). Bands 0–2 then go through the same YIQ inverse, but what
comes out per colour is not a light value: it is

    v = 255 − (ink + K)/2,

so the sum of that colour's ink and the black is `S = 2·(255 − v)`. Band 3 is the least of the three inks,
`min(C, M, Y)`. Neither gives K alone; together they do:

    K   = clamp(min(S_C, S_M, S_Y) − clamp(band 3, 0, 255), 0, 255)
    ink = S − K                       (for each of C, M, Y)

K and the three inks are then rounded half up and clamped to 8 bits, which fits `mrsiddecode` writing an 8-bit CMYK
TIFF. The order matters. Band 3 must be clamped before the subtraction, and the inks taken from the clamped K. Without
the first clamp agreement falls to 99.51%; with the inks also taken from the unclamped K, to 87.7%.

`RawImage` has no CMYK format, so the decoder converts to RGB the way ImageMagick does and the JPEG XR reader here
does:

    R = round((255 − C)·(255 − K)/255)    (likewise G from M, B from Y)

That is also the conversion the published PNG went through. dexvert runs `mrsiddecode -inputFile … -outputFile
out.tiff` and chains `convert[removeAlpha]` (`src/program/image/mrsiddecode.js`). Its `convert`
(`src/program/image/convert.js`) runs `convert out.tiff -strip -define filename:literal=true -define
png:exclude-chunks=time,iCCP -alpha off out.png`. It has no colour-space option and applies no profile. ImageMagick
reads the four-sample TIFF as CMYK, and writing PNG converts it to sRGB in `TransformsRGBImage`
(`MagickCore/colorspace.c`) with `ConvertCMYKToRGB` (`MagickCore/colorspace-private.h`): `red = QuantumRange −
(QuantumScale·cyan·(QuantumRange − black) + black)`, which on 8-bit values scaled to 16 bits is the formula above.
Since 255 is odd, `(255 − C)·(255 − K)/255` is never exactly half an integer, so this last rounding has no ties.

Measured against the published PNG (27,592,803 samples), with the exact synthesis taps the model was found with:

| Band model | Samples equal | Mean \|error\| |
| --- | --- | --- |
| bands 0–2 as RGB, band 3 ignored | 0.58% | 79.2 |
| YIQ inverse on bands 0–2, band 3 ignored | 1.08% | 59.1 |
| YIQ inverse on bands 1–3 (band 0 as the fourth) | 0.52% | 104.0 |
| YIQ inverse on bands 0–2 as the inks, band 3 as K, ImageMagick's CMYK step | 0.55% | 75.8 |
| the same with the YIQ output as light (`255 − ink`): `v·(255 − band 3)/255` | 4.06% | 17.6 |
| the model above, band order swapped (YIQ on bands 1–3, band 0 the least ink) | 0.47% | 109.9 |
| the model above, bands 0–2 without the YIQ inverse | 0.37% | 72.4 |
| the model above, band 3 not clamped before the subtraction | 99.5105% | 0.016 |
| the model above, K and inks not rounded to 8 bits | 82.24% | 0.18 |
| **the model above** | **99.9826%** | 0.0002 |

Under the model, 4,807 samples (0.0174%) differ, every one by 1. Pixels are 99.958% exact. Each differing sample lies
within 9.0·10⁻⁴ of a rounding tie in K (48%) or in an ink (52%), where the SDK's float evaluation falls on the other
side. This is the same deviation as for one and three bands (see [The rounding ties](#the-rounding-ties)). None lies
near a tie in the final RGB rounding. With the seven-digit taps the decoder ships (see
[The synthesis taps](#the-synthesis-taps)), 2,915 samples (0.0106%) differ, again every one by 1: 99.9894% are exact.

The model was found from the data. With band 3 near 0, the PNG is `2·v − 255` per colour (standard deviation 0.7, about what rounding gives).
That fixes the factor 2 and the offset. Fitting `PNG = s·(2·v − 255) + s·p` per pixel across the three colours leaves
a residual of 0.2, with `p ≈ 255·(1 − s)`: each pixel has a single K, `p` and `s` both measure it, and each colour's ink
is `S − K`.
Regressing band 3 on the recovered K and inks gave `band 3 ≈ 0.985·min(C, M, Y)` (rms 2.4), against rms 14 for any
linear mix. No LizardTech software was run or read; the only sources were dexvert's scripts (open
source) and ImageMagick's (ImageMagick licence).

### MG2 verification

The model was run in double precision. On `mercator.sid` it reproduces every GDAL statistic exactly: full resolution
(0, 255, 103.319, 55.153), overview 2 (2, 243, 103.131, 43.978), and overview 3 to the last printed digit (11, 230,
103.42607897153351, 39.95259242255776). Overview `k` is the synthesis stopped `k+1` levels early and divided by
`2^(k+1)`.

The published PNGs, from discmaster's `mrsiddecode` conversions, against the model with the seven-digit taps and,
for comparison, the first model with exact taps in lifting form (the dither offsets taken from the tags):

| File | Bands, levels, size | Pixels equal | Mismatches | Exact taps |
| --- | --- | --- | --- | --- |
| `cd2cos07i01.sid` | 3, 4, 431×338 | 99.993% | 29 | 35 |
| `Test.sid` | 3, 4, 1400×1400 | 99.994% | 351 | 457 |
| `ABACUS.SID` | 3, 3, 1748×1472 | 99.997% | 268 | 344 |
| `n2mask.sid` | 3, 4, 352×480 | 99.998% | 11 | 14 |
| `westb2.sid` | 3, 4, 1250×862 | 99.996% | 138 | 185 |
| `escanner.sid` | 3, 4, 2754×3704 | 99.998% | 686 | 978 |
| `radiografia.sid` | 1, 4, 4452×3465 | 99.998% | 345 | 482 |
| `aerial.sid` | 3, 6, 1046×1033 | 99.998% | 69 | 108 |
| `YE000057.SID` | 1, 6, 4796×3467 | 99.995% | 770 | 1190 |
| 40 files drawn at random from the BNSC discs | 1 or 3, 4–5, up to 3939×3015 | 99.9913–99.9995% | 3 … 1239 per file | 7 … 1718 |
| the 49 above together | 403,837,840 samples | 99.9968% | 12,783 | 16,973 |
| 33 further files: the 15 Antietam Battlefield sheets, the USGS seabed grids (`gmx_grd8bit.sid` twice, under two names), Kodak's Grips 99 and the Cadiz, Malaga, castellers, grafitti, burlington, phasid, BOOK, a10tm and antietam images | 1 or 3, 4–8, up to 16889×11702 | 99.9905–99.9982% | 524 … 39,616 per file; 389,693 of 5,846,848,274 samples (99.9933%) | 690 … 58,698; 610,798 |

Every file improves on the exact taps, by between 3% and 67% of its mismatches (median 29%); all 82 together go from
627,771 to 402,476. Every mismatch in every file is ±1, at a sample whose model value lies near a rounding tie: within
3.7·10⁻⁴ on the fifteen one-band files (4.6·10⁻⁴ with exact taps); with exact taps it was within 4.6·10⁻⁴ on the
first 49 files and 8.2·10⁻⁴ on the 33 further ones. No sample that is further from a tie disagrees. The further files
are larger and mostly have more levels (the Antietam sheets have 8), which fits a deviation that adds up per level
(below). Two files with a PNG are not counted. `Three MrSID Women.sid` has four bands and its own figures under
[Colour](#colour): 99.9894%, `MrSidTests.Mg2_FourBandFileDecodesLikeItsPublishedDecode`. The other is `mapfctry.sid`,
whose published PNG is empty.

#### GDAL checksums

GDAL's `GDALChecksumImage` (`alg/gdalchecksum.cpp`, MIT) adds every sample modulo the primes 7, 11, 13, …, 43 in turn,
the prime index running on across rows, and keeps the sum to 16 bits after every sample. The tests carry it as
`MrSidTests.GdalChecksum`. GDAL's autotest asserted three values from 2005 to November 2007 (rung 2: published output
of the SDK of that time, SDK 5 or 6, read from the history of `autotest/gdrivers/mrsid.py`):

| File | GDAL (SDK) | This decoder |
| --- | --- | --- |
| `mercator.sid`, overview 3 (33×33) | 12816 | **12816** |
| `mercator.sid`, full resolution | 54132 | 54174 (54165 with exact taps) |
| `mercator_new.sid` (MG3, lossy), full resolution | 26456 | **26456** |

The overview is a second, exact confirmation of the MG2 model on a file GDAL ships. The full picture differs as the
published PNGs do: at ties. 1,041 samples lie within 2·10⁻³ of a tie, so a 16-bit checksum cannot point out which of
them the SDK rounds the other way, but any model of the SDK's arithmetic must give 54132, which makes it a check on
the candidates under [The rounding ties](#the-rounding-ties) that does not need the PNGs. Flipping the nearest 0–80
ties in order of distance never gives 54132. The checksum is a weak filter. Across the 3,648 candidate runs in
[What was excluded](#what-was-excluded) it took 92 values between 54109 and 54262, and 14 runs hit 54132 by chance,
among them eight with the FPU rounding down, which get 8 times as many samples wrong as double precision does.
A single change of one sample across a multiple of a prime moves it by up to 42: the candidates with the seven-digit
taps fall mostly into two groups, at 54130–54135 and at 54172–54176 (three runs at 54141–54145), and which group a candidate falls in does not follow
its agreement with the PNGs. The checksums were dropped in 2007 while the statistics, asserted to three
decimals, stayed; that a later SDK changed the full-resolution checksums cannot be excluded, but it decoded overview 3
exactly as this decoder does. `MrSidTests.Mg2_DecodeAgreesWithGdalChecksums` holds both MG2 values, and
`ToRawImage_DecodesLossyMg3` the MG3 one, which this decoder reproduces since the reconstruction rule was recovered
(25828 with the midpoint fill it used before).

The C# decoder (`MrSidMg2Decoder`) was first a conversion of the Python model the exact-tap figures were measured
with, byte-identical to it on all 82 files (compared by SHA-256). With the seven-digit taps it is byte-identical on
the fifteen one-band files to the separate test bench the taps were found with, and it still reproduces GDAL's
statistics for `mercator.sid` at full size and at overviews 2 and 3. `MrSidTests.Mg2_FilesDecodeLikeTheirPublishedDecodes` repeats
the comparison against the PNGs when `MRSID_MG2_ORACLE` names a directory of them.

### The rounding ties

The disagreement at ties was characterised on `radiografia.sid` (one band, so no colour step) by a probit fit. Each
pixel within 10⁻³ of a tie tells on which side of the tie the SDK's value fell.

* The SDK's deviation from exact arithmetic has a standard deviation of about 4.4·10⁻⁷ times the sample value (2.1·10⁻⁵
  at 32–64, 1.1·10⁻⁴ at 224+). That is the size of float32 arithmetic: about 7 ulps of the output.
* It also has a bias that depends on parity. Relative to the value it is +0.5·10⁻⁷ at (even row, even column), +3·10⁻⁷
  at even/odd and odd/even, and +4.3·10⁻⁷ at (odd, odd). That suggests the odd-phase synthesis taps differ slightly from
  the exact 9/7 values. Seven-decimal taps (0.7884856, 0.4180923, −0.0406894, −0.0645389 / 0.8526987, …) give a DC gain
  pattern close to this, and reduce the mismatches on `radiografia.sid` from 482 to 407, but not to zero. A probit fit of
  all nine taps does not settle on any recognisable rounding. Seven *significant* digits, held as float32, do: they
  remove the bias and leave 345 (see [The synthesis taps](#the-synthesis-taps)).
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

#### The synthesis taps

With the exact 9/7 taps, the SDK's deviation has a bias that depends on the parity of the sample (the second bullet
above). On fourteen one-band files (42 M samples), the SDK rounds up at half the ties where the exact value lies about
2·10⁻⁷ of the value below the tie at (even row, even column), 4·10⁻⁷ below at the mixed parities and 5–6·10⁻⁷ below at
(odd, odd). Lifting constants cannot produce this. In lifting, the even and odd phases differ in DC gain only through
α, β and γ, and no rounding of the constants to 6–9 digits (with K to 6–10 digits, as K or as ζ = √2/K) gives the
pattern. Rounding the convolution taps does: rounded to seven significant digits, the even-phase DC gain drops by
3.0·10⁻⁸ and the odd-phase one rises by 8.3·10⁻⁸ per level and dimension. Measured on twelve of the fourteen (all
but `radiografia.sid` and `YE000057.SID`; 1,002 mismatches with exact taps), in double precision unless stated:

| Taps | Mismatches | Fitted bias |
| --- | --- | --- |
| exact (lifting, or convolution with NBIS's taps) | 1,002 | 3.3·10⁻⁷ |
| 6 decimals | 7,737 | |
| 7 decimals | 812 | |
| 8 decimals | 1,027 | |
| 8 significant digits | 1,054 | |
| 6–9 significant digits of the JPEG 2000-normalised taps (low-pass DC gain 2), with LL halved and HH doubled per level | 703 at best (7 digits, float32 storage) | |
| 7 significant digits | 716 | 1.0·10⁻⁷ |
| 7 significant digits, held as float32 | **677** | 0.5·10⁻⁷ |

The bias falls to 0.5·10⁻⁷ for every parity. On the larger one-band files the improvement holds:
`radiografia.sid` 482 → 345, `YE000057.SID` 1,190 → 770, `antietam.sid` 4,430 → 2,717, and every one of the 82 files
improves (see [Verification](#mg2-verification)). A search that moved each tap one float32 step (or one unit in the
seventh digit) at a time, up to four steps either way, with sums in double and float32 storage, went from 680 to no
better than 667, which is noise: the taps are not merely near some other value. Holding them as float32 is a measured
step of its own, 716 → 677 here and 1,147 → 1,115 on `radiografia.sid` and `YE000057.SID` together.

What is left is noise with a spread of 4.25·10⁻⁷ of the value, the same as before, and no float32 evaluation of the
convolution shares it (below).

#### What was excluded

Each candidate was run on `mercator.sid` for the GDAL checksum and on the twelve one-band files above for the
mismatches. The double-precision lifting model gives 54165 and 1,002. A candidate that is the SDK's arithmetic gives
54132 and 0.

| Family | Variants | Mismatches | Checksums |
| --- | --- | --- | --- |
| float32 lifting (SSE: every operation rounded) | 448: 8 dequantisation forms × 7 step forms (`x + c(a+b)`, `x + (ca + cb)`, `(x + ca) + cb`, FMA `c(a+b) + x`, two FMAs, two stores, product stored first) × 2 scalings (per pass, or per subband `LL·K²/2`, `HH·2/K²`) × columns or rows first × exact or Daubechies–Sweldens 10-digit constants | 1,324–1,628 | 54134–54188 |
| the same with each statement evaluated in double and stored as float32 (x87 at 53 bits), without the FMA forms | 320 | 1,282–1,403 | 54138–54176 |
| float32 lifting in C on the hardware, round to nearest: float; double-evaluated with float storage; x87 extended at 24, 53 and 64 bits with float or double storage | 480: 5 step forms × 2 orders × 3 dequantisation forms × 2 scalings, for each | 1,002–1,611 | 54137–54180 |
| the same with the FPU rounding down, up or toward zero (as when the control word is left at chop for fast conversions) | 1,440 | 1,415–8,611 with float32 storage, up to 10,149 with double | 54119–54220; 54132 eight times, all at 8,231 mismatches |
| level outputs stored as float32, otherwise double | 2 | 978 | 54168 |
| final rounding: half to even, `(int)(v + 0.5f)`, `v` rounded to float32 first | 12 | 959–1,449 | 54139–54165 |
| convolution with exact taps: double; float32; double sums with float32 storage; natural or folded summation × columns or rows first × 2 dequantisations | 24 | 976–1,019 | 54163–54175 |
| convolution with the seven-digit taps, float32: 7 summation orders (natural, reversed, folded pairs from the centre or from the ends, low and high phases summed apart either way round, apart and folded) × columns or rows first × 3 dequantisation forms | 42 | 694–780 | 54130–54176 (54132 four times) |
| the same, sums in double and stored as float32 | 42 | 675–692 | 54133–54176 |
| non-separable 2-D convolution with the products of the seven-digit taps, float32, three orders | 3 | 740–802 | 54171–54176 |
| the same in double with float32 storage | 1 | 690 | 54135 |

Only the change of taps moves the mismatches substantially. Every float32 evaluation of the seven-digit convolution and
of lifting, tested with the logistic fit of the next section (*b*) against the double-precision convolution with
float32 taps, on the twelve files (11,098 ties), has *b* between −0.1 and +0.1:
none shares the SDK's remaining deviation. The double-precision convolution with float32 storage of each pass shares
0.2 of it and storage of each level 0.5, but their own deviations are so small (1.1·10⁻⁷ and 0.6·10⁻⁷ of the value)
that those coefficients are not resolved. The SDK's remaining noise is larger than a float32 convolution's (2.5–3.5·10⁻⁷
of the value, against 4.25·10⁻⁷) and smaller than float32 lifting's (about 10⁻⁶). The decoder ships the plain
double-precision convolution with float32 taps. It is the simplest of the three best candidates (665–680 mismatches),
which do not differ by more than noise.

#### Which arithmetic the deviation shares

This was measured with the exact taps, before the seven-digit ones were found.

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

MG3's 5/3 rounds half to even, which suggested explicit rounding helpers in that code base. For MG2 that is ruled out
(`radiografia.sid`, 15.4 M samples): rounding half to even after every 9/7 lifting step gives 9.45 M mismatches, after
every 1-D pass (lifting or convolution) 3.60 M, in double and in float32 alike; half to even at the final conversion
only gives the same 482 as half up in double (757 in float32). The SDK's deviation is far below one integer step, so
no per-step integer rounding can be part of it.

### MG2: what is still open

* **Bit-exactness at rounding ties.** The SDK's synthesis taps are found (see
  [The synthesis taps](#the-synthesis-taps)), its floating-point evaluation is not. What remains is float32-sized
  noise that builds up per level and that none of the orders above share (see [What was excluded](#what-was-excluded)
  and [Which arithmetic the deviation shares](#which-arithmetic-the-deviation-shares)). Without it, between 1 in
  10,500 and 1 in 200,000 samples differ by 1 from the published decodes, always at a tie. The GDAL statistics are not
  fine enough to see this; GDAL's old full-resolution checksum of `mercator.sid` is (54132 against this decoder's
  54174, see [GDAL checksums](#gdal-checksums)), and is the first check to run a future candidate against, the PNGs
  the second. The decoder ships with this deviation: MG2 decodes exact except for ±1 at rounding ties on ≤0.0095% of
  samples.
* **Four-band MG2 beyond the one file.** Only one CMYK file was available. `IMAGE::COLOR_SCHEME` 2 is not checked,
  so any four-band MG2 file decodes as CMYK. MG2 samples deeper than 8 bits have not been found and are refused by
  name.

### MG3 and MG4: oracles

discmaster's ~1,130 MrSID files are all MG2 (byte 4 = 1 in every file sampled from every disc; the discs predate MG3).
The published decodes of MG3 or MG4 rasters are GDAL's statistics and old checksum for `mercator_new.sid` (MG3: full
resolution 0, 255, 103.112, 52.477, checksum 26456; overview 0, 255, 102.684, 51.614), the 9-sample approximate
histograms in the `995935_sw.sid.aux.xml` that ships with the CT ECO 2016 MG4 tile, and North Carolina's COGs, which
GDAL made from its 1995–2009 tiles (see Reconstruction). There is a better oracle, though: files encoded from
rasters that are published alongside them. A lossless file must decode to its source exactly; every kept bit of a lossy
file must equal the source transform's.

| Set | Where | Generation | Pairing | Use |
| --- | --- | --- | --- | --- |
| `lossless-mg3/*.sid`, 24 files, 512–618 px, 1 band, 135–307 KB | `download.osgeo.org/gdal/data/mrsid/` | MG3 (`03 00 1A 71`) | the PCI GeoTIFF samples at `download.osgeo.org/geotiff/samples/pci_eg/`, uncompressed; name, byte size (`IMAGE::INPUT_FILE_SIZE`) and size agree for all 24 | exact oracle, if the files are lossless as their directory says (235,945 bytes for the 265,225-byte `mercator.tif` fits lossless coding; nothing in the metadata says so) |
| `lossy-mg3/*.sid`, the same 24 at about 10:1 | same | MG3 | same sources | statistics only |
| `lossy-mg2/*.sid`, 6 files | same | MG2 | same sources | statistics only; the stored statistics equal the source's |
| CT ECO 2016 orthophoto tile `995935_sw`, 10000×10000 | `cteco.uconn.edu` (`tiles/{Tif,sid3,sid4}`) | MG3 (3 colour bands, `REORDERED-BANDS`) and MG4 (R, G, B, NIR, alpha), both 20:1 | the 4-band GeoTIFF of the same tile, same extent | exact for the kept bits of the MG4 file (all 25,894 coded blocks agree); exact for the kept bits of the MG3 file too, through its colour transform (all 23,273 coded blocks agree) |
| CT ECO 2012 orthophoto tile `040655`, 5000×5000 | `cteco.uconn.edu` | MG3, 3 colour bands | the 4-band GeoTIFF of the same tile | close: with the colour transform the decode's LL3 agrees with the TIFF's for 99.86–99.95% of samples (see [MG4 pixels](#mg4-pixels)); the "rms ≈ 1 at LL3" found earlier came from colour models tried before the transform was recovered |
| City of Brampton orthophoto tiles, 5004×5005, 2022–2025 | its ArcGIS Image Server, `Download` capability | MG4 (fall 2024: colour transform + alpha), MG3 (the other seasons) | the server's own `exportImage` rendering of the same files, through the vendor's SDK | exact vendor decode: all 75,135,060 samples of each of three tiles (see Reconstruction) |
| `UAE_crop1_{10,20,100}to1.sid`, 8065×7297 | LizardTech's sample page | MG4 (3 colour bands + alpha) | the 23316×16298 source GeoTIFF it was cropped from, at pixel offset (5823, 4927) | close, like CT 2012: the 10:1 decode's LL2–LL4 agree with the source's for 99.2–99.95% of samples |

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
codestream first. The modern codestream begins with `01 02` and an
eight-byte plane count.

### MG3 codestream

Recovered from the 24 lossless and 24 lossy OSGeo files (rung 4: my own analysis), with the context tables and the MQ
coder taken from JPEG 2000 (ITU-T T.800 Annexes C and D, rung 3) once the files showed they are those. Everything in
this subsection up to "What is still open" is **checked on all 48 files**: the plane lengths walk every file's data
exactly to the start of its index, the index entry count equals the stored count, the block layout reproduces every
file's slot count and its present/absent slots, and decoding the 24 lossless files gives their source rasters exactly
(every sample of every file). `mercator_new.sid`, GDAL's MG3 fixture, follows the same rules.

**Payload header** (offsets from the initial `01 02`, all big-endian):

| Offset in payload | Size | Field |
| --- | --- | --- |
| 2 | 8 | number of index entries (= coded planes) |
| 10 | 8 | offset of the index, from payload start; the plane data runs from payload offset 18 to it |

(The earlier reading "16-bit value, 64-bit length *n*" was the same bytes split at the wrong place: the first field
is a 64-bit plane count, the second is `18 + data length`.) The 0x3A-byte fixed header is byte-identical between the
lossless and the lossy encode of an image; losslessness is not signalled anywhere.

**Index.** A byte string to the end of the payload, made of two token kinds that share one variable-length integer:
the first byte carries 5 value bits (bits 0–4) and bit 5 = another byte follows; every following byte carries 7 value
bits (bits 0–6) and bit 7 = another byte follows; groups are least significant first.

* *Skip* — first byte `0x00–0x3F` (bits 7 and 6 clear): advance the plane counter by the value.
* *Plane* — first byte `1Fmvvvvv` with bit 7 set: one coded plane at the current counter (then advance by 1). Bit 6
  `F` is the plane's mode flag (see below); the value is the plane's **byte length** (excluding its 2-byte header).
  Example: `A3 01` = 3 + 1·32 = 35; `F8 13` = flag 1, 24 + 19·32 = 632.

The single-band files never set bit 6 or 7 of a continuation byte, so they read the same under a 5-, 6- or 7-bit
reading of it (`mercator_new.sid`: `3E 21` = 30 + 33·32 = 1086 skipped planes). The multi-band files settle it. The
3-band `040655.sid` index opens `39 78 89 …`: under the 7-bit reading that is a skip of 25 + 120·32 = 3865 planes
(120 empty slots = 40 LL placeholders × 3 bands, then 25 planes into the next slot) followed by a plane token `89`;
a 6-bit reading takes `78`'s bit 6 for "more" and swallows the plane token. Read with 7 bits, all five multi-band files
(see [Bands](#mg3-and-mg4-bands)) list exactly the stated number of planes, their lengths walk the data exactly to the
index, and the plane counter ends on 32 × band count × the slot count of the layout below; read with 6 bits, every one
falls short (73,014 planes where 73,037 are stated, and so on). All 49 single-band files read identically either way.
A first byte `0x40–0x7F` occurs in none of the 54 files.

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
A row group is emitted in two parts: the *low part* (the LL placeholders and the HL blocks, which sit on the low rows)
and the *high part* (LH, then HH). Parts are emitted in this order:

1. A part whose 64 rows are all present (64(*r*+1) ≤ the low, respectively high, row count of level *k*) is due
   after level-1 row group *T* = 2^(*k*−1)·(*r*+1) − 1 + *d*, with *d* = ⌊2^*k* / 128⌋ for a low part and
   ⌊2^*k* / 64⌋ for a high part. Every part due at or before the last full level-1 row group is emitted in the
   pipeline, ordered by (*T*, level, row, low before high). Level-1 parts have *T* = *r*, so a level-1 group is
   whole and comes first in its step.
2. Then one slot holding the coarsest LL, then every part not yet emitted, from the coarsest level to the finest,
   row by row, low part before high part.

For levels 1–5 *d* = 0, which is the rule as first found on the OSGeo files: a level-*k*+1 row group follows the second
of its two level-*k* rows. For 512×512 at 5 levels that is L1r0, L1r1, L2r0, L1r2, L1r3, L2r1, L3r0, LL5, L5r0, L4r0
(93 slots). For 578×594: L1r0, L1r1, L2r0, L1r2, L1r3, L2r1, L3r0, LL5, L5r0, L4r0, L3r1, L2r2, L1r4 (161 slots).
The delays only show above level 5, in pictures of 4096 rows or more: level 6 high parts come one level-1 group late,
level 7 low parts one and high parts two. They are what a line-buffered 5/3 encoder produces: a low row needs two more
input rows per level (s[*i*] needs x[2*i*+2]), and a high row d[*i*] leaves the line buffer only once s[*i*+1] no longer
needs it, two input rows after that. Accumulated through the levels this is 2^*k* − 2 image rows of latency for a low
part and 2^(*k*+1) − 2 for a high part; with the level-1 groups emitted 62 to 125 image rows after their nominal end
(the range every observation allows), it gives exactly the *d* above. That latency model is the rung-4 explanation;
the rule itself was read from the files: in `040655.sid` (5000 rows, 7 levels) the level-6 HL blocks of row 0 are
followed by the 40 placeholders of level-1 row 32, and the level-6 LH/HH row-0 blocks only come after that group's HH
blocks (they are the only lossless blocks in a run of lossy level-1 ones, and a regression against the source puts
them at level-6 LH/HH (0,0), (0,1)); the same holds in `UAE_crop1_*.sid` (7297 rows) and, together with the level-7
delays, in the 10000-row CT 2016 tiles. With this rule none of the five multi-band files has a coded plane in a
placeholder slot, every raw plane of their blocks consumes exactly its bytes (2,443 raw planes checked), and the
MG4 tile's coefficients equal its source's at every level (see [Bands](#mg3-and-mg4-bands)). It reproduces the
earlier order on all 49 single-band files.

A slot with no plane is either an LL placeholder or a block whose coefficients are all zero (only 1–2 sample corner
blocks were seen in the lossless files; the lossy ones drop whole blocks).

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
is *p* > 0 leaves every significant coefficient's lower *p* bits open. The SDK fills them with the middle of the
integer interval they leave open, (2^*p* − 1)/2, a half-integer, rounded down at even and up at odd positions of the
block's raster order:

    |c| = kept magnitude + 2^(p−1) − 1 + (i mod 2)      i = y·w + x within the block (w its width)

and integers from there on: the colour transform and the 5/3 synthesis are the lossless ones, unchanged. A coefficient
that never became significant stays 0, and so does everything in a lossless block. In a block of even width
*i* mod 2 is the parity of the column; only blocks of odd width, at the right edge of a subband of odd width, tell
the two apart, and the published figures below need the raster index (with the column, `mercator_new.sid` gives
checksum 27732 and 103.132 / 52.500; North Carolina's tiles keep about 6% of their JPEG blocks off).

It was recovered from a decode by the vendor's software and confirmed exactly on three independent ones (rung 2),
the last of them MG4:

* **North Carolina's COGs.** NC OneMap publishes its 1995–2009 orthophoto tiles as MrSID beside cloud-optimised
  GeoTIFFs that GDAL made from those files: each COG's GDAL metadata carries the `.sid`'s own `IMAGE__*` records
  (`IMAGE__INPUT_NAME`, `IMAGE__ENCODING_APPLICATION`, `VERSION` MG3), and no other raster of those years is
  published. The COGs are JPEG-in-TIFF, quality 85 (the IJG tables scaled), YCbCr 4:2:0, 512×512 tiles, so they are
  not the decode itself, but JPEG is deterministic: re-encoding a candidate decode with the COG's own quantisation
  tables (libjpeg via Pillow) must give the COG's quantised coefficients exactly if, and only if, the candidate is the
  vendor's decode (re-encoding the COG's own pixels gives back 100% of its luminance coefficients, so the encoder
  path agrees). Three MG3 tiles, three bands, colour transform, 30:1 to 20:1:

  | Tile (year, county) | Size, levels | Encoder | Interior JPEG tiles | Quantised coefficients equal |
  | --- | --- | --- | --- | --- |
  | `070701` (2008, Orange) | 10000², 8 | GeoExpress 7.0 | 361 of 361 | 141,950,976 of 141,950,976 |
  | `0505` (2007, Dare) | 10000², 8 | GeoExpress 7.0 | 49 (every third row and column) | 19,267,584 of 19,267,584 |
  | `c2005_0607_005` (2005, Wake) | 5000², 7 | not recorded | 81 of 81 | 31,850,496 of 31,850,496 |

  With the midpoint 2^(*p*−1) this decoder used before, 92.2% of `070701`'s luminance coefficients (0.6% of its
  blocks) and 96.1% of `c2005_0607_005`'s (42.8%) come out the same; with 2^(*p*−1) − 1 for all, 92.1%.
* **GDAL's autotest of 2005–2007**, an older SDK: `mercator_new.sid` (one band, 515×515, 5 levels) decodes to
  checksum **26456**, exactly the value asserted then, and to mean 103.1124 and standard deviation 52.4770 against the
  asserted 103.112 and 52.477, minimum 0 and maximum 255. Its 65×65 overview, the integer synthesis stopped three
  levels early and clamped, gives 0, 255, 102.684, 51.614, GDAL's approximate statistics to the last digit.
* **The City of Brampton's Image Server** (ArcGIS Server 11.5,
  `maps1.brampton.ca/image/rest/services/Imagery/BRAM<year><season>_SID_MOSAIC/ImageServer`), a decode by the
  vendor's SDK inside someone else's map server, and the first of an MG4 file. Each service is a mosaic dataset
  of 0.1 m orthophoto tiles, 5004×5005, served from the `.sid` files themselves: its `Download` capability lists
  each raster's files (`/download?rasterIds=611` gives `.\2024\Fall\ORTH176000483802024AQM.sid`, 3,765,054 bytes,
  and its `.sid.aux.xml`) and `/file` returns them, so the file rendered is the file downloaded. The server's own
  raster origin (`/611/info`: 599999.8, 4838500.2, 0.1 m, EPSG:26917) equals the georeference box's, half a pixel
  off the stored centre. Rendered with `exportImage` in that grid (`bboxSR`/`imageSR` 26917, size = the window in
  pixels, `interpolation=RSP_NearestNeighbor`, `mosaicRule` locked to the raster id, PNG), in two halves of 5004×2503
  and 5004×2502:

  | Tile (season) | Generation, layout | Levels | Ratio | Samples equal (R, G, B) | Midpoint 2^(*p*−1) | Parity of the column |
  | --- | --- | --- | --- | --- | --- | --- |
  | `ORTH176000483802024AQM` (fall 2024) | MG4, 4 bands, `FF 4A 08 0A`: colour transform, alpha | 7 | 26.6:1 | 75,135,060 of 75,135,060 | 44.1–46.1% (top half) | 93.1–94.0% |
  | `ORTH175935484002024AQM` (fall 2024) | the same | 7 | 26.6:1 | 75,135,060 of 75,135,060 | — | — |
  | `ORTH176000483802025AQM` (fall 2025) | MG3, 3 bands, `FF 0A 08 0A` | 11 | 26.7:1 | 75,135,060 of 75,135,060 | — | — |

  at zero offset in both directions, and the alpha band renders 255 as decoded. GeoExpress 10.0.1 wrote all three
  (`IMAGE::INPUT_FILE_SIZE` 100,324,866, so the ratios). Under the midpoint fill errors reach ±6 and ±7; with the
  parity taken from the column, ±5 and ±6 (over the whole tile, 93.1–94.0% equal), as North Carolina's odd-width
  blocks had shown for MG3. The other Brampton services (spring 2023–2025, fall 2022 and 2023) hold MG3 tiles of the
  same size, header `1A 71`, 7 levels. This settles the rule for MG4: its lossy files are reconstructed exactly as MG3's are, through
  the colour transform (`MrSidTests.Mg4_LossyFilesDecodeLikeTheVendor`, with `MRSID_MG4_VENDOR_ORACLE`, holds the
  hashes of the renderings).

How it was found. The NC COGs compared with this decoder's midpoint decode differed by rms 2.2 per sample, far more
than JPEG alone. Their float 5/3 analysis against the kept bits, set beside the same analysis of the decoder's own
output put through the same JPEG round trip (so JPEG's attenuation cancels), put the mean fill at (2^*p* − 1)/2 for
every *p* from 1 to 5 and every level (measured 0.25, 0.37, 0.44, 0.46–0.49 and 0.49 of 2^*p*, against 0.25, 0.375,
0.4375, 0.469 and 0.484), but left a low-frequency
difference of rms 0.5 at LL4 that no fixed fill reduced. Folding the residual of the level-3 HL coefficients (cut at
*p* = 1) over positions mod 128 showed it: the fill was 0 in every even column and 1 in every odd one (cell means
−0.005 and 0.983; rows made no difference). That rule, applied to all subbands, reproduced two JPEG tiles exactly and
94% of all blocks; taking the parity of the block's raster index rather than of the column made it every block, and
gave GDAL's checksum and statistics.

What was tried before, all excluded by the NC tiles: a fixed fraction δ·2^*p* (δ = 0 … 0.75), per level and per
subband; 2^(*p*−1) and 2^(*p*−1) − 1 for every coefficient, and either one by sign; round-half-even of the
half-integer (0 for *p* = 1, 2^(*p*−1) above); the half-integer kept and synthesised in floating point with the
colour transform's factors unrounded (rms 0.8 off at LL6, against 0.2 for the integer rules: the SDK's lossy decode
is integer); a 9,700-candidate grid against GDAL's checksum and statistics that held no position-dependent rule. One
of its candidates hit 26456 by chance (δ 0.375, 0.5, 0.375, 0.25 for levels 2–5, standard deviation 52.153).

LizardTech's patents do not state the rule. WO 02/45017 ("MSE Adjustments") estimates the gain of keeping bit *k* by
assuming that "the estimated value of the coefficient without this bit is the center of the longer interval": the
encoder's distortion model, which the planes' MSE fields above follow, and the same midpoint this rule rounds two ways.
LizardTech's MrSID technology white paper shows truncation as zero-fill (314 stored as "31_", read 310) "only to provide
some intuition".

### MG3 and MG4: bands

Five multi-band files were examined: `040655.sid` (CT ECO 2012 orthophoto tile, MG3, 3 bands, 5000², 7 levels,
GeoExpress 6.1), `995935_sw.sid` (CT ECO 2016 tile, both an MG3 file with 3 bands and an MG4 file with 5 bands,
10000², 12 levels, GeoExpress 9.5), and `UAE_crop1_10to1.sid` / `UAE_crop1_20to1.sid` (LizardTech's samples, MG4,
4 bands, 8065×7297, 7 levels). All are lossy. Their sources: the 4-sample (RGB + near infrared) GeoTIFFs of the two CT
tiles, and the 3-band GeoTIFF the UAE crops were cut from at (5823, 4927).

* **Interleave.** The bands share one index, one plane counter and one data stream. Each slot of the single-band
  layout is repeated once per band: SBC number = slot × band count + band. The first coded SBC of `040655.sid` is
  SBC 120 = 3 × 40 (slot 40, band 0, after 40 placeholders): it holds the level-1 HL block (0, 0). Every block of
  every band codes exactly as a single-band block (same contexts, same MQ carry-over, same raw planes), and its
  context state starts afresh.
* **MG4 without a colour transform (CT 2016, 5 bands).** Bands 0–3 are the source's R, G, B and near-infrared
  samples in order; band 4 is an opaque alpha band (every coefficient zero but the coarsest LL, which is 255). This
  file has an exact oracle: every kept bit and sign of all 25,894 coded blocks of bands 0–3 (6,564 + 6,550 + 6,781 +
  5,999, every level from 1 to 12 and the LL) equals the 5/3 transform of the corresponding source band. The
  `995935_sw.sid.aux.xml` beside it holds a published decode: approximate histograms of 9 samples per band, i.e. the
  3×3 coarsest LL, which the SDK returns as the smallest overview. The decoded LL12 of all five bands gives those
  histograms exactly (band 1: 112, 127, 129, 132, 137, 151, 169, 178, 179; band 5: 255 ×9).
* **MG3 with 3 bands, and MG4 with 3 + alpha (UAE).** Band 0 is a luminance and bands 1 and 2 chrominances; the UAE
  file's band 3 is alpha (LL 255). The colour transform is described in [the next subsection](#the-colour-transform).
* **MG4 with 3 colour bands, near infrared and alpha (Indiana, 5 bands).** Indiana's 2021-and-later orthophoto tiles
  (GeoExpress 10.0, 5000², 11 levels, 20:1) sit beside the uncompressed four-sample TIFFs (R, G, B, near infrared;
  ExtraSamples 0) whose byte size each file's `IMAGE::INPUT_FILE_SIZE` names. Bands 0–2 are the colour transform of
  the source's R, G and B coefficients, band 3 is the near infrared untransformed, band 4 alpha. Every kept bit and
  sign of every coded block equals the transform of the source, in both tiles checked:

  | Tile | `IMAGE::MODIFICATIONS` | Coded blocks, bands 0–4 | Kept coefficients checked | Disagreements |
  | --- | --- | --- | --- | --- |
  | `IN2021_00701998_06` (2021, SPE/06in, planar TIFF) | `COMPRESSED OPAQUE-ALPHA` | 2,983 + 550 + 151 + 1,770 + 1 | 11,634,208 + 2,024,200 + 469,186 + 6,821,520 + 9 | 0 |
  | `in2026_28222356_03` (2026, SPW/03in, chunky TIFF) | `COMPRESSED INTERPRETED-ALPHA` | 4,887 + 1,240 + 522 + 1,445 + 138 | 19,206,192 + 4,750,480 + 1,927,812 + 5,534,480 + (band 4 lossless) | 0 |

  That is the first kept-bit check of the colour transform on an MG4 file: the transform of the MG3 files, with the
  same 14-bit factors, unchanged. The 2021 file's alpha is opaque (its one coded block is the coarsest LL, 255). The
  2026 file's alpha is not: its encoder made the pixels whose four source samples are all 255 transparent (22 pixels;
  no other set of white or black samples gives the same mask), the "interpreted" alpha, coded losslessly in 138
  blocks; decoded, band 4 is 0 at exactly those pixels and 255 elsewhere. The `.sid.aux.xml` beside the 2021 file is
  a decode by the vendor's SDK through GDAL: the 9-sample histograms (the 3×3 coarsest LL) of all five bands and the
  approximate statistics of the 79×79 overview (LL6: minimum, maximum, mean and standard deviation, e.g. band 1 26,
  214, 136.99839769268, 25.414979124767; band 5 255 throughout) are reproduced to the last digit. Every block from
  level 7 up is lossless in that file, so it confirms the band layout and the colour transform, not the reconstruction.
* **The CT 2012 and UAE sources.** Before the colour transform was known, the MG3 `040655.sid` and the UAE crops
  seemed to differ from their GeoTIFFs by a smooth error of rms 1–1.4 levels at LL3 that no colour model then tried
  removed (the crop offset is right: ±1 pixel raises it to rms 4.6). With the transform of
  [the next subsection](#the-colour-transform), that error is gone: the decodes agree with both sources at the coarse
  levels to a few hundredths of a level (figures under [MG4 pixels](#mg4-pixels)). Only the kept-bit check that settled
  CT 2016 has not been run on them.
* **`meg_cr20.sid`** (MG3, 3 bands, encoder bytes `1A 6F`) has a different payload header: its 64-bit plane count (327)
  is followed by a 32-bit index offset (43,915), not a 64-bit one, and its index does not walk with the reading above
  (323 plane tokens, 10,629 plane numbers where the layout has 11,232). That older codestream is not covered; the
  decoder rejects it as not fitting.
* **Header bytes 0x32–0x33** are `08 0A` in every colour-transformed file (both 3-band MG3 files, the UAE MG4
  files, the 5-band Indiana MG4 files), `05 01` in the 5-band MG4 files without transform and `01 01` in the
  single-band files; byte 0x31 is 0x0A in the 3-band MG3 files and 0x4A / 0x45 in the MG4 ones. Bytes 0x30–0x33 of
  the Indiana files are `FF 4A 08 0A`, exactly those of the 4-band UAE files, so only the band count (byte 0x24: 5
  against 4) tells colour + near infrared + alpha from colour + alpha. That the bytes encode the colour space is a
  hypothesis.

### The colour transform

Three-band files code a luminance and two chrominances made from the **integer 5/3 coefficients** of R, G and B, one
coefficient triplet at a time, in the coarsest LL and in every subband alike. The transform is the exactly invertible
integer approximation of a linear map that LizardTech patented (US 7,454,084 B2, "Method of generating matrix factors
for a finite-dimensional linear transform", Faber and Dougherty, priority 2000-12-01; claim 17 of its parent
US 7,218,789 B2 names "a RGB-to-YIQ color transform"), applied to the YIQ matrix of [MG2](#colour):

1. A is the MG2 forward matrix (0.30, 0.60, 0.10; 0.60, −0.28, −0.32; 0.21, −0.53, 0.32). Its determinant is
   −0.2592, so, as the patent does for YCbCr, both chrominance rows are divided by β = √0.2592 = 0.36·√2 ≈ 0.509117
   ("pull out a scaling matrix S = diag(1, β, β)"). This is the "doubled chrominance" the coefficients fitted to
   before: I and Q are scaled by 1/β ≈ 1.964. The I row is negated to make the determinant +1; the output is negated
   back (an exact step).
2. The patent's Δ, a determinant-1 integer matrix taking the grey vector to e₁ so that grey stays exact, here takes
   (R, G, B) to (B, R − B, G − B).
3. S⁻¹AΔ⁻¹ is factored as ΠU₁LU by the patent's method 300 (LU decomposition with partial pivoting, then its
   formulas (3.3) and (3.1)):
   U = [1, −0.7, 0.2181385; 0, 1, 0.3818615; 0, 0, 1], L = [1, 0, 0; 1, 1, 0; 0, −1.1785113, 1],
   U₁ = [1, −1, −1.1985281; 0, 1, 0; 0, 0, 1], Π the cyclic permutation.
4. Each triangular factor is applied as the patent prescribes, one rounding per row: y_i = x_i + ⟨Σ a_ij·x_j⟩, upper
   factors top row first, the lower one bottom row first. The five non-integer factors are held in 14-bit fixed
   point: u₀₁ = −11469, u₀₂ = 3574, u₁₂ = 6256, l = −19309, t = −19637 (units of 2⁻¹⁴, each the factor above rounded
   to nearest), and ⟨v⟩ = ⌊v + ½⌋, i.e. (n + 2¹³) >> 14 on the integer numerator.

Written out, with r = R − B and g = G − B:

    y₀ = B + ⟨u₀₁·r + u₀₂·g⟩      y₁ = r + ⟨u₁₂·g⟩      z = g + ⟨l·y₁⟩
    Y  = y₀ + y₁                   C₁ = −z               C₂ = ⟨t·z⟩ − y₁

and the decoder undoes it step by step: z = −C₁, y₁ = ⟨t·z⟩ − C₂, y₀ = Y − y₁, g = z − ⟨l·y₁⟩, r = y₁ − ⟨u₁₂·g⟩,
B = y₀ − ⟨u₀₁·r + u₀₂·g⟩, R = B + r, G = B + g. Its linear part is Y = 0.3R + 0.6G + 0.1B,
C₁ = 1.1785R − 0.5500G − 0.6285B, C₂ = 0.4125R − 1.0410G + 0.6285B.

**How it was found and checked.** The oracle is the CT ECO 2016 tile `995935_sw`: its MG4 file shows the source
GeoTIFF to be exact, so every kept bit of its MG3 file must equal the transform of that source's coefficients.

* Before the patent, the lossless coefficients alone gave the structure: of the 857,891 coefficient triplets at levels
  4–12 and the LL where all three bands are lossless, C₁ and C₂ are functions of (R − G, B − G) alone, and Y − G a
  function of (C₁, C₂) alone, in every one of the 3,399 distinct difference pairs; the table is exactly odd
  (f(−x) = −f(x) on all 2,677 pairs whose negative occurs). Three-step 2×2 liftings of the chrominances on
  (R − G, B − G), fitted by grid search, reproduce at most 99.35% of either chrominance.
* The patent's method applied to the MG2 YIQ matrix, with the factors in double precision, gives Y and C₁ on all
  3,399 pairs and C₂ on all but 5. Those 5 each lie within 9·10⁻⁵ of a rounding tie in the last step, and all 5 need
  t in [−1.198630, −1.198529): the exact −1.1985281 is just outside. The factors rounded to 14 fractional bits pass
  all 3,399; rounded to 12, 13, 15, 16, 20 or 24 bits, to 2–8 decimals, or to float32, each fails some pairs. The
  NTSC (0.299, 0.587, 0.114; 0.596, −0.274, −0.322; 0.211, −0.523, 0.312) and FCC matrices, the other Δ bases (R or
  G) and negating Q instead of I all fail on 15% or more.
* **Every kept bit and sign of the whole file:** all 23,273 coded blocks of the three bands (every level from 1 to 12
  and the coarsest LL, lossless and lossy), checked against the transform of the source's 5/3 coefficients: no
  disagreement.
* The decoder's lossy decode of the tile (with the midpoint fill it used then) differs from the source by rms 3.6, 3.2
  and 4.2 levels in R, G and B with a mean error below 0.01: a plausible 20:1 decode.

What the file does not settle:

* **The exact fixed-point factors.** The 14-bit rounding of the patent's factors is the natural set that passes, but
  not the only one: 168 of the 7⁵ integer sets within ±3 units of it also pass on the lossless triplets. The data pin
  u₀₁ (the exact −0.7 fails) and t to two values; the others have slack of a few units.
* **Rounding at exact ties.** No triplet in the file reaches one: the smallest coefficient difference that does is
  |G − B| ≈ 215 in the first step, more in the others. Symmetric rounding (half away from zero) passes as well as
  ⌊v + ½⌋. The decoder uses ⌊v + ½⌋, the patent's own example ("round to nearest with half-integers rounded upward")
  and what an arithmetic shift of the numerator gives. A lossless file whose coefficients hit a tie could tell. The
  vendor-rendered Brampton MG4 tile (see Reconstruction) does not: its whole inverse transform, on the filled lossy
  coefficients, meets no tie in any of its four roundings, and half away from zero decodes it identically.
* **MG4 colour files** (header bytes 0x32–0x33 `08 0A` like the MG3 files) use the same transform: every kept bit of
  two five-band Indiana tiles equals it (see [Bands](#mg3-and-mg4-bands)), and decoded with it,
  `UAE_crop1_10to1.sid` agrees with its source at LL3 to rms 0.02–0.07 (see [MG4 pixels](#mg4-pixels)).

### MG4 pixels

MG4 rasters use the MG3 codestream unchanged (see [Bands](#mg3-and-mg4-bands)); the decoder fills their cut planes
with the rule recovered for MG3 (see Reconstruction), and two lossy four-band tiles decode to exactly the samples a
map server renders from them with the vendor's SDK (Brampton, under Reconstruction), so for MG4 the rule is confirmed,
in the colour-and-alpha layout. Three band layouts have been seen, and the decoder takes them apart by band
count and header bytes 0x32–0x33. That those bytes describe the band coding is a hypothesis (`01 01` in the
single-band files, `08 0A` in every colour-transformed one, `05 01` in those without); requiring both the count and
the bytes keeps a file that breaks the hypothesis from being decoded wrongly:

| Bands | Bytes 0x32–0x33 | Bands as coded | Decoded as |
| --- | --- | --- | --- |
| 5 | `05 01` | R, G, B, near infrared, alpha; no colour transform (CT ECO 2016, 8-bit; New Jersey 2015 and 2020, 16-bit) | `Rgba32` from bands 0, 1, 2, 4; `Rgba64` at 16 bits |
| 4 | `08 0A` | the colour transform on bands 0–2, then alpha (LizardTech's UAE samples; Brampton 2024) | `Rgba32` from bands 0–3 |
| 5 | `08 0A` | the colour transform on bands 0–2, then near infrared and alpha (Indiana 2021 on) | `Rgba32` from bands 0, 1, 2, 4 |

Every other MG4 combination is refused by name, 16-bit samples in the colour-transformed layout among them, as is a
coarsest LL over one 64×64 block.

**16 bits.** New Jersey's orthophoto tiles of 2015 and 2020 (`A15B12`, 5000×5000, 11 levels, GeoExpress 9.5) are
five-band MG4 files with header byte 0x28 = 16, bytes 0x32–0x33 `05 01`, `IMAGE::DATA_TYPE` 2, and
`IMAGE::DYNAMIC_RANGE_LEVEL` 32767.5 / `DYNAMIC_RANGE_WINDOW` 65536. The same tiles are published as 16-bit four-band
deflate COGs, whose extent matches (`ModelTiepoint` 225000, 355000 against `IMAGE::XY_ORIGIN` 225000.5, 354999.5,
the centre of the top-left pixel). The coding is the 8-bit coding unchanged on the unshifted 16-bit samples: every
kept bit and sign of every coded block of bands 0–3 equals the 5/3 transform of the COG (2015: 16,805,648 +
16,723,728 + 16,838,416 + 16,516,112 coefficients; 2020: 18,921,232 + 21,466,640 + 20,238,352 + 18,711,312), with no
disagreement; subtracting 32768 first, as the dynamic-range level might suggest, breaks every LL coefficient. Band 4
is alpha with its LL at 65535. Decoded, the files come within rms 938–940 (2015) and 596–628 (2020) of the source in
16-bit units, bias below 0.3
(`MrSidTests.Mg4_SixteenBitFilesDecodeNearTheirSources`, with `MRSID_MG4_16_ORACLE`). 16-bit MG4 pixels are
decoded as `Rgba64`. The 8-bit MG3 files of the same tiles (`IMAGE::MODIFICATIONS` `CHANGED-DATATYPE`) were encoded
from the 16-bit samples divided by 257: their decodes' 16×16 block means agree with `source/257` to rms 0.31–0.39 and a
bias below 0.003, against 0.45–0.58 and a bias of 0.08–0.34 for `source >> 8`; a fit gives 1/257.01–257.08. That is
the encoder's business and needs nothing from a decoder.

**Output.** A `RawImage` has no place for a fifth band. The repository's other multi-band readers keep the visible
bands and drop the rest (ENVI keeps the first three of any number; TIFF reads a fourth sample as alpha), so the
near-infrared band is dropped and not decoded at all, and alpha goes to the fourth channel, as coded. The alpha band
of the CT 2016, UAE and 2021 Indiana files is opaque (`IMAGE::MODIFICATIONS` says `OPAQUE-ALPHA`) and decodes to 255
everywhere; the 2026 Indiana file's (`INTERPRETED-ALPHA`) is 0 where the source's four samples were all 255.

**Measured agreement.** Decoded samples minus source samples, over the whole picture ("full"), and of the 5/3 LL*k* of
the decode against the source's ("LL*k*": the decode re-transformed, so a coarse LL that was kept losslessly still
picks up a little of the finer levels' loss and of the clamping):

| File | Ratio | Band | Full bias | Full rms | LL3 rms | LL3 equal |
| --- | --- | --- | --- | --- | --- | --- |
| CT 2016 `995935_sw.sid`, MG4, 5 bands | 20:1 | R, G, B | +0.002, +0.002, −0.001 | 5.95, 5.82, 6.10 | 0.98, 0.98, 0.98 | — |
| CT 2016 `995935_sw.sid`, MG3, 3 bands (for comparison) | 20:1 | R, G, B | +0.001, +0.000, −0.003 | 3.61, 3.22, 4.16 | 0.66, 0.51, 0.70 | — |
| `UAE_crop1_10to1.sid` | 10:1 | R, G, B | −0.002, +0.002, −0.002 | 1.02, 0.97, 1.10 | 0.025, 0.022, 0.072 | 99.94, 99.95, 99.54% |
| `UAE_crop1_20to1.sid` | 20:1 | R, G, B | −0.004, −0.001, −0.003 | 1.85, 1.79, 1.93 | 0.49, 0.38, 0.55 | 77.8, 85.6, 74.0% |
| `UAE_crop1_100to1.sid` | 100:1 | R, G, B | +0.000, +0.000, −0.005 | 5.65, 5.59, 5.73 | 1.65, 1.32, 2.05 | 25.7, 31.6, 21.9% |
| CT 2012 `040655.sid`, MG3 (for comparison) | — | R, G, B | — | — | 0.033, 0.025, 0.041 | 99.90, 99.95, 99.86% |
| Indiana `IN2021_00701998_06.sid`, 5 bands (recovered fill) | 20:1 | R, G, B | −0.003, +0.000, +0.007 | 5.69, 6.20, 8.05 | — | — |
| Indiana `in2026_28222356_03.sid`, 5 bands (recovered fill) | 20:1 | R, G, B | −0.003, +0.000, −0.000 | 4.55, 4.18, 5.18 | — | — |

The UAE 10:1 file at every LL: LL2 rms 0.033 / 0.027 / 0.068 (99.90 / 99.93 / 99.66% equal), LL4 0.034 / 0.033 / 0.092
(99.89 / 99.90 / 99.20%), LL7 0.077 / 0.105 / 0.217 (99.41 / 98.98 / 95.37%). The 20:1 file is as close from LL4 down
(99.0–99.8% equal) and the 100:1 file from LL6 (97.6–98.4%), the coarser the ratio the deeper the cut reaches. A wrong
colour transform would leave errors of tens of levels at every LL; these numbers show the transform recovered on
MG3 at work in the MG4 colour files, and the UAE source matching what was encoded to within the residue that
re-transforming a lossy decode leaves. They are not a kept-bit check.

The CT 2016 `.aux.xml` histograms (9 samples per band: the 3×3 coarsest LL) against the LL12 of the full-resolution
decode, re-transformed: band 5 (alpha) 255 ×9 in both; bands 1–3 equal in 6, 7 and 8 of 9 samples, the others 1 or 2
off (band 1: 128 for 129; band 2: 126 for 127, 162 for 160; band 3: 115 for 116). The decoded LL12 itself, before
synthesis, gives the histograms exactly (see [Bands](#mg3-and-mg4-bands)); re-transforming the clamped lossy
full-resolution picture does not quite return it. The UAE `.aux.xml` files carry only the coordinate system and
geotransform, and their ERDAS `.aux` files no statistics, so there is no published decode to compare them with.

The figures above were measured with the midpoint fill 2^(*p*−1) this decoder used before. With the recovered rule the
full-resolution rms is 5.96, 5.83, 6.10 (CT 2016 MG4), 0.98, 0.94, 1.05 (UAE 10:1), 1.83, 1.79, 1.89 (20:1) and 5.64,
5.59, 5.71 (100:1), biases below 0.01; the 16-bit New Jersey tiles do not change (938–940, 596–628). Why the CT 2016
MG4 file comes out at rms about 6
at full resolution where the MG3 file of the same tile, also 20:1, comes out at 3.2–4.2 was not examined; the MG4 file
spends its budget on five bands instead of three.

### MG3: what is still open

* **A lossy coarsest LL.** No file examined was found to have one; the rule is applied there as to every other block.
* **A coarsest LL larger than one 64×64 block**, and level delays above level 7 (images over 16384 rows): the latency
  model predicts *d* = 2^(*k*−7) and 2^(*k*−6) there, but no file checks it. The New Jersey tiles have 11 levels,
  but at 5000 rows no part of a level above 6 has 64 full rows, so they exercise only the pipeline's tail order (which
  they confirm: their indexes end exactly on the last slot). No sample of any other layout was found (see
  [Oracle search](#oracle-search)). The decoder refuses a coarsest LL over
  64×64 and any file whose index does not end exactly on the last slot of the layout above.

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
| Record length = key length + 12 + 4 · dimension count | 4 |
| key | up to the NUL |
| NUL | 1 |
| type | 4 |
| element count | 4 |
| dimension count | 4 |
| each dimension | 4 |
| elements | count × size; strings NUL-terminated |

The record length counts the key bytes, the type and count fields, and
the dimension lengths. The length excludes the key's NUL, the initial
length word, and the elements. The element count is stored separately
from the shape. A two-dimensional `IMAGE::INPUT_LUT` in the USGS
`atl_grd8bit.sid` contains 3 × 256 bytes. Without a known element type,
the end of the record cannot be computed from its length. Preserve the
rest of that metadata segment as opaque bytes.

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
The [GeoExpress 10 command-line manual](https://doc.lizardtech.com/docs/GeoExpress/10/pdf/GeoExpress%20Command%20Line%20User%20Manual.pdf#page=48)
lists `IMAGE::COLOR_SCHEME` values 0 for RGB, 2 for CMYK, 3 for grey,
and 10 for multispectral. The four-band MG4 sample carries value 13
and the modifications `COMPRESSED CROPPED OPAQUE-ALPHA`. Preserve
other color codes and use the explicit band layout for encoding.
The manual lists `IMAGE::DATA_TYPE` values 0 for unsigned 8-bit, 1
for float32 and 2 for unsigned 16-bit. `IMAGE::DEFAULT_DATA_VALUE`
uses one sample value per band in that sample type. Older 8-bit
files can carry `IMAGE::NO_DATA_VALUE` for the background samples.

When there is no georeference box, the georeferencing comes from `IMAGE::XY_ORIGIN` (the centre of the top-left
pixel) together with `IMAGE::X_RESOLUTION` and `IMAGE::Y_RESOLUTION`. Both resolutions are stored as positive
distances, and rows run south, which reproduces GDAL's geotransform for `mercator.sid`.

## Raster authoring and metadata rewrites

### MG3 and MG4 raster planes

A verified reversible profile starts from separate sample bands and
applies the integer 5/3 transform to each band, rows first then columns.
For a transformed-color layout, apply the integer YIQ lifting to the
coefficient triplets before splitting them into the subband blocks.
Keep alpha and near-infrared samples as separate bands. At 16 bits,
start from the full unsigned samples without bias or shifting. The
checked layout uses blocks of up to 64 × 64 coefficients, including
partial right and bottom blocks and one coarsest LL block.

1. Enumerate the slots and band order from [the modern codestream](#mg3-codestream).
   Give every slot and band 32 plane positions even if its block is a
   placeholder. An all-zero block uses those positions without emitting
   a plane. The global plane number of bit `b` in slot `s`, band `c`
   with `N` bands is `32 * (s*N + c) + 31 - b`.
2. In each nonzero block, write planes from the highest set magnitude
   bit through plane zero for lossless output. An all-zero lower plane
   is still written if it falls in this range. Leaving it out at the
   tail can trigger the lossy midpoint reconstruction.
3. For the raw-plane profile, write one magnitude decision per
   coefficient from left to right and top to bottom. Immediately after
   the first significant decision for a coefficient, append its sign
   XOR the predicted sign. Update significance before the next
   coefficient. Pack the decisions most significant bit first with zero
   bits at the end of the last byte.
4. For each raw plane, the index token has flags `C0`, independent of
   the variable-length size bits. Write the two-byte distortion field
   before its packed data and put only the packed data length in the
   token. Zero distortion fields were accepted in the checked raw-plane
   fixtures. The distortion field must retain its meaningful value for
   streams that will be optimized by distortion-based plane selection.
5. Emit skip tokens for the unused plane positions between packets
   and after the last packet through the full slot count. End an
   entirely zero raster with a single skip covering every position.
   Write `01 02`, the u64 plane packet count, then the u64 offset to
   the index measured from the first `01`. Append the packet stream,
   followed by the index. The first packet starts at offset 18.
6. Write the raster dimensions, band count, sample depth and levels
   in the fixed header, with the appropriate generation and band
   coding fields. Wrap the payload in its codestream box, maintaining
   the chosen profile's box order. The checked modern profile uses
   `44 03 00 01` for both MG3 and MG4. Preserve unknown fixed header
   fields from a matching base profile.

The following probes use the repository decoder to recover every band
in the originally supplied band order, including near infrared.
Bands other than alpha use the low `depth` bits of
`(x*(71+17*b) + y*(47+53*b) + x*y*(13+5*b) + 1021*b) XOR (128*x+61*y)`
for zero-based coordinates and band index. Alpha is zero at
`(x+y) mod 3 = 0` and the maximum sample value elsewhere. The zero
fixture supplies zero everywhere.

| Generation and layout | Size | Depth | Levels | Slots | Raw planes |
| --- | --- | ---: | ---: | ---: | ---: |
| MG3 grey, all zero | 33 × 25 | 8 | 2 | 9 | 0 |
| MG3 grey, delayed block rows | 19 × 4111 | 8 | 7 | 272 | 1593 |
| MG3 transformed RGB | 261 × 259 | 8 | 3 | 57 | 1052 |
| MG4 transformed RGB + alpha | 129 × 131 | 8 | 3 | 21 | 481 |
| MG4 transformed RGB + NIR + alpha | 257 × 263 | 8 | 4 | 51 | 1445 |
| MG4 untransformed RGB + NIR + alpha | 129 × 129 | 8 | 2 | 14 | 368 |
| MG4 untransformed RGB + NIR + alpha | 127 × 131 | 16 | 3 | 17 | 1017 |

### Optimization by plane removal

To reduce an existing modern codestream without repeating the
analysis transform, choose a retained prefix of each block's planes,
possibly empty. Copy each retained plane's flag, two-byte distortion
field and payload from the source. Lower MQ planes depend on the
arithmetic contexts of preceding coded planes, so retain every
preceding plane of the same block. Rebuild the index using the
original global plane numbers and new packet lengths. Recompute the
u64 packet count, index offset and box length. The fixed header and
metadata can be taken from the target template.

For the [OSGeo native MG3 pairs](https://download.osgeo.org/gdal/data/mrsid/),
the plane selection recovered from each lossy file gives an exact
reconstruction of both native codestreams from their lossless files.
The native `mercator` stream retains 158 of 854 packets and has 24,193
payload bytes. The native `utm11-27` stream retains 117 of 555 and has
24,743 payload bytes. Each retained mode, distortion field and payload
matches its source, and the rebuilt skips and index lengths match
the native lossy output byte for byte. Choosing the selection to
meet a requested quality, bitrate or region policy is a separate
optimization step.

### MG2 raster authoring

The 8-bit authoring profile uses the MG2 tile and subblock layouts above.
The [WSQ reference material](https://www.nist.gov/services-resources/software/nist-biometric-image-software-nbis)
defines the entropy alphabet and the wavelet family. MrSID's subband
placement, dither and colour steps come from the [MG2 coding](#mg2-coding)
evidence above. The verified writer starts with one grey plane, three
R/G/B planes, or four C/M/Y/K planes. For CMYK, form each light proxy
`v = 255 - (ink + K)/2`, apply the same forward YIQ matrix to the three
proxies, and code `min(C,M,Y)` as the fourth plane.

1. Apply the forward analysis separably, using the inverse of the
   documented whole-sample-symmetric synthesis operator on each row
   and column. For a finite reference implementation, construct the
   synthesis matrix for each length and invert it. For the input
   plane `S` at one level and the 1-D inverse matrices `A_y, A_x`,
   the interleaved coefficient matrix is `A_y · S · transpose(A_x)`.
   Even rows and columns form LL, even rows and odd columns are HL,
   odd rows and even columns are LH, and odd rows and columns are HH.
   Repeat analysis only on LL. This construction also specifies edge
   lifting behavior for odd dimensions without dropping the final
   low-pass sample.
2. Select a positive finite bin width `Q` per coded band of each block.
   For a desired coefficient `c`, use the stored float32 `Q` and compute
   `t = c/Q - n` with that subband's dither in band 0 and zero dither
   in other bands. Choose the integer index `p` minimizing
   `abs(p + 0.06·sign(p) - t)`. It suffices to check zero, the nearest
   integer to `t`, and its two neighbors. This respects the wider gap
   around zero. The unsigned magnitude of a nonzero index must fit
   in 16 bits. Split the coefficient planes into disjoint rectangles
   no larger than 254 per side. Omit a band by writing offset 0. An
   omitted band has zero coefficient values, including at the dither step.
3. For each band's coded rectangle, choose one canonical Huffman table
   for all its subblocks. Cut up to 128 columns and rows per subblock
   in raster order and scan the coefficients row by row. Keep runs within
   the current subblock. Use a direct symbol for a nonzero index in
   `[-73,74]`, the 8-bit magnitude escapes for other magnitudes up to
   255, and the 16-bit magnitude escapes beyond that. For zeros use the
   direct run symbol for 1–100, and `105` or `106` for the larger 8-bit
   or 16-bit counts. Positive and negative escapes use the corresponding
   sign-specific symbol plus unsigned magnitude.
4. Write the 16 code-length counts and symbols in canonical order.
   One simple construction assigns all `N` symbols a length
   `ceil(log2(N+1))` and orders them by symbol number. For shorter
   output, count tokens across all subblocks, construct a binary
   Huffman tree, and reserve one deepest leaf for padding. Sorting by
   length and then symbol assigns canonical codes. The reserved leaf
   would have the largest code at the deepest length. Drop it from the
   table so a real codeword is never all ones. Limit lengths to 16 bits.
   The tested adaptive construction adds a zero-frequency dummy leaf
   and uses the uniform table if the tree exceeds 16 bits.
5. Prepend `FF A3` to each subblock, append one bits to align its entropy
   payload to a byte boundary, then stuff `00` after each entropy byte
   `FF`. Write `FF AA`, the shared table, the float32 bin width,
   the subblock dimensions and the absolute subblock offsets. Set
   the inclusive rectangle coordinates in the `FF AC` directory and
   fill the band offsets after placing the packets.
6. Write the LL directory first, followed by detail directories from
   coarsest to finest, in HL, LH, HH order. Write their absolute offsets
   into the header. Include the dither offset tag for each directory.
   The standard observed dither sequence and seed in [The dither](#the-dither)
   are suitable defaults. With no metadata, clear the field at byte 5
   and terminate with `FF A1`. For an authored metadata tail, write the
   `FF D0` locator, metadata records and final markers as in
   [Metadata preservation and edits](#metadata-preservation-and-edits).

Given seven archival MG2 files, rewriting the Huffman tables and all
entropy subblocks must preserve every quantized index, bin width,
rectangle, dither tag and metadata record. Both of the table constructions
above were tested on the six [OSGeo files](https://download.osgeo.org/gdal/data/mrsid/lossy-mg2/)
and the separate [GDAL fixture](https://github.com/OSGeo/gdal/blob/master/autotest/gdrivers/data/sid/mercator.sid).
An independent byte-level parser recovered all 1,324,068 signed indices
across 145 nonempty band blocks after each rewrite. The managed decoder
gave identical full-resolution pixels and metadata for every original and
both rewrites. The uniform tables produced 323,862 bytes in total. The
adaptive tables produced 209,862 bytes from 218,057 original bytes, with a
size reduction on each file. These are entropy-only rewrites of lossy files.

For fresh rasters, the geometry, typed metadata and decoded samples must
match independent reconstruction of the quantized planes. For the
vectors below, plane `k` has the 8-bit value
`(13*x + 17*y + 53*k + 9*floor(x/7) + 19*floor(y/11)) mod 256`
at zero-based coordinates `x,y`. The flat example uses 128 at every
sample. Use the fixed-length canonical tables, 254×254 maximum
rectangles and the usual 128×128 entropy subblocks and dither tags.
The RGB detail-omission example stores offset 0 for I and Q in all
three level-1 directories. SHA-256 values refer to decoded 8-bit
grayscale bytes or interleaved RGB bytes, including the CMYK projection.

| Raster | Levels | Bin width | File bytes | Decoded SHA-256 |
| --- | ---: | ---: | ---: | --- |
| 63×47 grey | 3 | 0.0625 | 6,298 | `a60a47585ea1ca6fbcb428f4b8f70b34db77dc327e4d643d49666f9e463905d3` |
| 531×291 grey | 2 | 0.125 | 274,623 | `95fcc3bf4cf5fef24a873413b0b9c6f16cc575a1eb0a0195b9adadc9a03aff65` |
| 96×65 RGB | 3 | 0.0625 | 41,574 | `74919f91ad1b4b2533bee6a94da4c4d374692b058659081635f6f8e772248e55` |
| 71×57 CMYK | 3 | 0.0625 | 35,325 | `561a207fac6e5be252e65c0c5e3a3bef750911d3116c0f4d5be3b4e9e3c94881` |
| 193×145 grey | 3 | 6 | 19,224 | `3d2a1a0ec82344fdf225a2a88a91ac6b0552c29d1b2bd4b45f297442bc069b2f` |
| 193×145 RGB, detail omission | 3 | 4 | 35,994 | `d918d86810ccf21bbf8789be25a4d398cd54feac48685220b2a69b0dd42b2499` |
| 533×291 grey, flat and georeferenced | 2 | 0.0625 | 21,851 | `638ae790dfadbcb86306911b207bd9a77f35ab5b2024bc2231ae793bd85c0041` |

The flat case carries four one-dimensional records. Write ASCII
`IMAGE::INPUT_NAME` as `Synthetic MG2`. Write the origin
`(123.25,456.75)` and the X and Y resolutions `0.5` and `0.25` as
float64 records. The projection of the stored positive Y resolution
has pixel height `-0.25`. The ASCII payload is NUL-terminated.
The smaller bin widths restored each tested source's grayscale or RGB
display samples exactly. This choice does not guarantee sample equality
for arbitrary inputs. The two coarse profiles differed from the input by
up to 7 and 135 sample values respectively and still matched the
independently reconstructed output exactly.

The current LizardTech Linux GeoExpress archive contains the native
encoder. Its packaged license restricts reverse engineering. The
[Decode SDK license](https://www.lizardtech.com/mrsidsdkeula) also restricts
use for encoder development. Native acceptance of newly generated
streams, the original quantization and rate policy, and 16-bit MG2 were
outside these checks.

### Metadata preservation and edits

In MG2 with tail metadata, a similarly located rewrite can change the
length of the metadata records without moving the compressed raster
or changing its pointers. The `FF D0` segment points at
`FF D1 00 01 00 00`. Keep that prefix, write the metadata records,
then end with `FF D2 FF A1`. Keep other header segments and preserve
the coded region exactly.

For the checked MG2 profile with no optional header segments, adding
metadata inserts a six-byte `FF D0` locator after the subband table,
sets the u16 field at offset 5 to 1, and places the new metadata
segment just before the original `FF A1`. The inserted locator moves
the coded region by six bytes. Update each absolute reference into
that region, including the header length, detail-directory offsets,
nonzero band offsets, and entropy subblock offsets in the Huffman
blocks. Do not adjust zero offsets or subband coordinates.
Removing the only metadata segment reverses the relocation and clears
the flag. This removal and restoration reproduces the original
21,774-byte `mercator.sid` exactly and updates 42 absolute fields
in each direction. More optional header segments need their own
relocation rules.

In MG3 and MG4, copy the codestream box payload and the untouched
boxes exactly. For a resized metadata box write the 64-bit box length
as the payload size and its first u32 as payload size minus four.
Keep the next four bytes `00 01 00 00` and finish with
`FF FF FF FF`. Update the outside box size if a varied payload
moves later boxes. The codestream's internal index offset is relative
to its payload, so moving the entire box leaves that offset valid.
Preserve repeated metadata keys and unrecognized records on structural
round trips. Use the same key encoding and element type when editing
known records.

For a north-up raster, keep `IMAGE::XY_ORIGIN`, `IMAGE::X_RESOLUTION`
and `IMAGE::Y_RESOLUTION` consistent with the georeference box if
present. The stored origin is the center of the upper-left pixel,
and both resolution metadata values are positive distances. For
width `w`, height `h`, origin `(x,y)` and signed step `(dx,dy)`, the
second center in the box is `(x + (w-1)*dx, y + (h-1)*dy)`. Write
`dx` and `dy` with their signs to the box. In the verified north-up
profile, `dx` is positive and `dy` is negative. Use the upper-left
pixel center for the world-file equivalent.

The raw-plane fixtures use a georeference box with origin
`(123.25,456.75)` and steps `(0.5,-0.25)`. The metadata rewrite
vectors use the same georeference, plus all seven known metadata
types. They include an empty string, a Latin-1 character, signed
and unsigned limits, and a 2 × 3 byte array. Existing codestream
bytes and all decoded pixels survive the changed metadata in the
MG2 and MG3 `mercator` files, both native MG3 lossless/lossy pairs,
and the [Indiana MG4 tile](https://gisimageryingov.s3.amazonaws.com/imagerymrsid/statewide/2021/SPE/06in/IN2021_00701998_06.sid).
The Indiana rewrite retains the original codestream-first order and
recovers exactly the same 25 million RGBA pixels as before the edit.
The native OSGeo lossless `mercator` and its rewrite both match the
source GeoTIFF at every pixel.

The GeoExpress manual documents block sizes 5–64 for MG3 and MG4.
The MG3 and MG4 raw-plane vectors cover size 64. Native acceptance of all
fresh rasters, general MQ encoder parameter choices, alternative block
sizes, composite mosaics and other sample types remain open.

## Oracle search

Sources checked for further published oracles:

| Source | What it held | Result |
| --- | --- | --- |
| GDAL `autotest/gdrivers/mrsid.py`, current | statistics only (as above) | already used |
| its history (`api.github.com/repos/OSGeo/gdal/commits?path=autotest/gdrivers/mrsid.py`, revisions a5edba0, facb118, 14e4956) | checksums 54132, 12816 (MG2) and 26456 (MG3), 2005–2007; statistics unchanged since May 2007 | MG2 overview 3 exact; MG2 full off at ties; MG3: 26456 and the statistics reproduced by the rule recovered from North Carolina (see [GDAL checksums](#gdal-checksums), Reconstruction) |
| GDAL `autotest/gdrivers/data/sid/` | only `mercator.sid` and `mercator_new.sid` | nothing new |
| `download.osgeo.org/gdal/data/mrsid/` (`lossless-mg3`, `lossy-mg3`, `lossy-mg2`) | `.sid` files only, no `.aux.xml` or other SDK output | nothing new |
| MapServer msautotest, QGIS, GeoServer, OpenLayers, Orfeo, ossim, GRASS (web search; GitHub code search was rate-limited after its first page) | no MrSID fixture with expected output found | none |
| New Jersey OGIS imagery bucket `njogis-imagery` (2015 `sid/`, `MG3/`, `cog/`; 2020 `MG4/`, `MG3/`, `cog/`) | lossy 16-bit MG4 and 8-bit MG3 tiles with the 16-bit COG they were encoded from; the 2015 metadata calls the MG4 files lossless, but they are 10:1 and cut planes | 16-bit MG4 coding settled (see [MG4 pixels](#mg4-pixels)) |
| New Jersey WMS `img.nj.gov/imagerywms/Natural2015`, `Natural2020` (LizardTech Express Server, native EPSG:6527, 1 ft, `image/tiff` 8-bit) | 1:1 renderings of tile A15B12; aligned with `BBOX=225000.5,353999.5,226000.5,354999.5` (the server takes `XY_ORIGIN` as the corner) and mapped by `round(v/257)` | not a decode of the published files: on a 1000×1000 window it is closer to the source than any decode of the file can be (rms 2.38 against 3.02 at full resolution, 0.65 against 0.89 at 4×4 means), so the server reads a different, less compressed encode. Every reconstruction rule tried leaves mean \|error\| 1.34–1.56 against it; it cannot settle the rule |
| LizardTech sample page, USGS mrdata MrSID catalogue | the UAE samples already used; two catalogue entries with no paired raster | nothing new |
| web searches for lossless colour MrSID files with their source and for 16-bit or very large samples (state orthophoto portals) | Indiana's 2021–2024 tiles (20:1 MG4 beside uncompressed GeoTIFFs) and North Carolina's current MG4 tiles (world files only); no lossless colour file, no image over 16384 rows with its source, no coarsest LL over 64×64 | none beyond New Jersey; Indiana and North Carolina are taken up below |
| Search for decodes: rasters published as "converted from MrSID", `mrsiddecode` or GDAL output beside the `.sid` they came from (state, county and city portals, data.gov, source.coop, archive.org) | DC (2015–2021), MassGIS 2013/14, King County 2010, Racine County 2005/2015, DVRPC 2000, Sonoma, Vancouver 2008, NOAA St. John 2007: the TIFF is the source the `.sid` was made from, or only one of the two is offered | none; leads below |
| Indiana IGIO, `s3://gisimageryingov` (`imagerymrsid/statewide/2021`–`2026`, `imageryraw`, `imageryoptimized`, `archive/`) | 2021+ tiles: MG4 at 20:1 (`IN2021_00701998_06.sid`, 5000², 11 levels, GeoExpress 10.0) beside the 100,046,979-byte TIFF that its `IMAGE::INPUT_FILE_SIZE` names, so a source; the `.sid.aux.xml` beside each holds GDAL's approximate statistics of the 79×79 overview (means ×6241 are whole: 855,007, 781,464, 671,405, 1,005,896), but every block from level 6 up is lossless, so they do not depend on the reconstruction. Five bands with header bytes `08 0A`: colour transform, then NIR and alpha. Two pairs fetched, `IN2021_00701998_06` and `in2026_28222356_03` (2026, 100,111,920-byte chunky TIFF, GeoExpress 10.0): every kept bit of all 5,455 and 8,232 coded blocks equals the source's transform, and the 2021 `.aux.xml` (3×3 histograms, 79×79 statistics) is reproduced to the last digit. Of the 615,172 `.sid` files of 2021–2026, all but 317 are 5.0–6.0 MB (smallest 5,004,826 bytes, largest 17.7 MB) beside TIFFs of about 100 MB, so no markedly smaller pair exists. `imageryoptimized/` holds deflate COGs of the same TIFFs (their Photoshop tags carried over, no `IMAGE__` records): sources too. 1998 DOQQs: ERDAS IMAGINE TIFFs, no `.sid`; 2005–2019: TIFF and COG only (the MG3 tiles of 2005 are on IU's ISDP, made from the TIFFs) | **the oracle for the five-band colour layout**; sources, and a decode of lossless levels only |
| Tennessee historical imagery 1997–2006, COGs "converted from MrSID" at `source.coop/giswqs/tn-imagery` with the county `.sid` files on the state's Google Drive | genuine vendor decodes, deflate, lossless (Hamblen 2001: 63000×52000, one band), but every county file checked is MG2 (`msid 01`): Hamblen 2001, Houston and Lake 2005, Clay, Grundy and Bledsoe 2006, each 95–212 MB; TDOT's 2006+ county mosaics are MG3 (Clay 2010, 2.4 GB) with no decode beside them | MG2 decodes of very large files; not used |
| New Jersey bucket, the other years | 2025: `MG4/` zips beside 209,722,199-byte uncompressed 16-bit four-band COGs with no `IMAGE__` records, sources as in 2020; 1930: MG4 mosaics (GeoExpress 8.5, 6.5 ft, from an LZW TIFF mosaic) and 7.13 ft paletted COG tiles cut from a different raster; 2007, 2012: 16-bit four-band COG sources beside 8-bit `.sid` files; 2002, 1977: COG only; 1970, 1995: `.sid` only, `.aux.xml` approximate statistics | no decode beside its `.sid` |
| North Carolina, `s3://dit-cgia-gis-data/orthoimagery-program/tiles/<year>/` | 1995–2009: `sids/` and `cogs/` only, no TIFF; each COG's GDAL metadata repeats its `.sid`'s `IMAGE__*` records, so GDAL made it from that file with the vendor's SDK. JPEG-in-TIFF, quality 85, 4:2:0. MG2 for 1998 (Avery) and 2009 (Vance), MG3 for 2005 (Wake), 2007 (Dare) and 2008 (Orange). 2010: MG3 `.sid` (GeoExpress 7.0, 10000², 3 bands) beside JPEG MRFs (quality 95, 512² pages) whose `.mrf.aux.xml` repeats the `.sid`'s `IMAGE__*` records and `VERSION` MG3: another vendor decode, of MG3 again, not compared. 2012–2025: MG3 `.sid` (`1A 71`, 3 bands, `08 0A`) beside `tifs/` sources and COGs made from those (no `IMAGE__` records; checked 2012, 2016, 2020, 2024). 2026: **MG4** (GeoExpress 10.0.1, 10000², 4 bands, `FF 4A 08 0A`, `REORDERED-BANDS OPAQUE-ALPHA`, `COLOR_SCHEME` 13) beside 400 MB four-band TIFF sources, COGs made from the TIFFs (`OF…` names, statistics only): sources, no MG4 decode | **the vendor-decode oracle**: re-encoded with the COGs' tables, the recovered rule gives all 193,069,056 quantised coefficients of 491 JPEG tiles of three MG3 files (see Reconstruction) |
| ArcGIS Online item search (`arcgis.com/sharing/rest/search`, `type:"Image Service"` with MrSID, sid, MG4, orthoimagery, orthophoto, aerial imagery, ortho 4-band), each service's `?f=json` | 3,707 image service URLs; 619 with the `Download` capability or a catalogue of 4- or 5-band rasters, each asked for the files of one raster (`/download?rasterIds=`), 224 answering: 97 list TIFF, 40 JPEG 2000, 13 JPEG, 6 MRF, 59 nothing (Oakland County MI, for one, its GeoTIFF sources), and only the City of Brampton's seven `BRAM<year><season>_SID_MOSAIC` services (`maps1.brampton.ca/image`, ArcGIS Server 11.5) list `.sid` files | **the MG4 vendor-decode oracle**: two fall 2024 MG4 tiles and one fall 2025 MG3 tile, rendered by the server, equal this decoder's output in every sample (see Reconstruction); the other seasons are MG3 |
| 5-band U8 image services of Wisconsin WROC orthophotos (Calumet County 2021 and 2024, City of Manitowoc 2020: R, G, B, NIR and alpha, as an MG4 file has; Manitowoc's metadata names `Manitowoc_2020.sid`), Carteret County NC 2020, Thunder Bay 2019 and 2024 | none offers `Download` but Thunder Bay 2019, which lists no files for its rasters; Calumet and Manitowoc have no catalogue either, so the file they serve cannot even be named; WisconsinView's own WROC county MrSID mosaics are 1.2–9.5 GB and its file tree (`bin.ssec.wisc.edu/pub/wisconsinview/`) refuses listing | no pair |
| Montana State Library NAIP image services (`gisservice.mt.gov/.../NAIP_2013`–`2021`, 2023 provisional), listed beside its MrSID downloads | 4-band, Web Mercator, no `Download`; the 2021 catalogue holds DOQQ COGs (`m_4410401_ne_13_060_20210829_20211103_COG`), not MrSID | sources, not decodes |
| NC OneMap image services (`services.nconemap.gov/secure/.../Orthoimagery_<year>/ImageServer`), beside the county MG4 mosaics it publishes | token required | not usable |
| Web searches for COGs or rasters carrying `IMAGE__COMPRESSION_VERSION` / `IMAGE__TARGET_COMPRESSION_RATIO` metadata, and for converted MrSID on source.coop | an R-bloggers post's MG2 metadata dump; the Tennessee set above; a GitHub project (`dyerlab/Licensed_to_Ilex`) converting Virginia VBMP 2025 MrSID tiles that publishes no rasters | none |
| The University of Alabama's Express Server 9.5 (`cartweb.geography.ua.edu/lizardtech/iserv`) | `getimage` renders at the natural levels, so it would give an exact decode, but the `.sid` files it serves (historical maps) are not published | no pair |

## Unknown

* MG2: the items under [MG2: what is still open](#mg2-what-is-still-open).
* MG3 beyond one or three 8-bit bands, MG4 beyond the three band layouts under [MG4 pixels](#mg4-pixels), a coarsest LL
  over one block, the meaning of header bytes 0x32–0x33 beyond those layouts, the older codestream of `meg_cr20.sid`, the
  colour transform's tie rule and exact fixed-point factors (see [The colour transform](#the-colour-transform)).
* The unnamed fixed-header fields listed above, the meaning of `IMAGE::COLOR_SCHEME` codes, and metadata types 4, 8
  and 9.
* MG3/MG4 composite (mosaic) files, 16-bit MG4 rasters in layouts other than `05 01`, floating-point MG4 rasters,
  and lossless MG4 files. No sample of any of them was available.
* Authoring beyond the verified raster and metadata profiles above, including the remaining producer validation,
  coding and parameter cases.
