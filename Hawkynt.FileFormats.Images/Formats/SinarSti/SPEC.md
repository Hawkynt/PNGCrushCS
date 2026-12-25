# Sinar raw (STI)

Issue #616. Sinar's CaptureShop writes `.sti` files for its digital backs: a TIFF with an RGB preview and
a CFA directory holding one exposure (one-shot) or four (four-shot, the sensor moved by one photosite
between shots). Read-only, as the issue scopes it. CaptureShop's `.cs1` is not read (see Unverified).

## Sources

- Rung 1: LibRaw 0.22 (LGPL-2.1 / CDDL-1.0): `src/decoders/load_mfbacks.cpp`
  (`sinar_4shot_load_raw`: shot order, shifts and colour slots) and `src/metadata/tiff.cpp` (tags
  50454/50455: the last `Neutral r g b` line gives the camera multipliers). Converted; see
  THIRD-PARTY-NOTICE.SinarSti.txt.

## Layout

TIFF in either byte order. IFD0: preview, Make `Sinar…`, Model. The CFA directory (IFD1 in the sample):

| Tag | Value |
| --- | --- |
| PhotometricInterpretation | 32803 (CFA) |
| BitsPerSample | 16 (14 used; white 0x3FFF) |
| Compression | 1 |
| TileWidth / TileLength | the whole frame |
| TileOffsets | 1 (one-shot) or 4 (four-shot) frames |
| CFARepeatPatternDim / CFAPattern | 2x2; GRBG in the sample (fallback when absent) |
| Orientation | applied to the developed picture (3, 6, 8) |

Private ASCII tags 50454/50455 hold CaptureShop settings, one per line; `Neutral r g b …` gives the
white balance, normalised to green.

## Four-shot merge

Shot s (0–3) is offset by (s & 1) columns and (s >> 1 & 1) rows; the sample at sensor (row, col) goes
to pixel (row − rowshift, col − colshift), slot `(row & 1) * 3 ^ (~col & 1)` of four (R, G, B, G2), as
LibRaw does. Pages: the merged picture (greens averaged), then each shot's mosaic.

## Detection

Content: a non-DNG TIFF with Make starting `Sinar` and a CFA directory as above, at priority 20.

## Refused

- Other makes, DNGs, CFA directories that are compressed, not 16-bit, or stored in other than 1 or 4
  frame-sized tiles.
- A frame running past the end of the file (checked before allocating).

## Unverified

- Four-shot files: no real sample; the merge follows LibRaw and is tested on constructed files.
- `.cs1` (CaptureShop 1.x, PSD-based multi-shot) — neither a sample nor an open implementation found.
- Black level: none is stored; 0 is used, as LibRaw does for this sample.

## Verification

`Tomatio_03.sti` (public sample; read locally from `STI_SAMPLES`, not committed): one-shot 4992x6668,
big-endian, orientation 3; its mosaic's SHA-256 equals LibRaw 0.22.3's `raw_image`, and the white
balance equals LibRaw's as-shot multipliers (1.354516, 1, 1.242928).
