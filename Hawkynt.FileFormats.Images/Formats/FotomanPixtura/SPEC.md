# Logitech Fotoman Pixtura raw (PXN)

Issue #612. The Logitech Fotoman Pixtura (1997) stores its captures as `.pxn` files. Read-only: the
sensor data is Kodak's lossy RADC coding, for which no encoder exists to check a writer against.

The issue describes the files as size-identified, uncompressed 8-bit data. LibRaw shows otherwise: the
file carries a `PXN` signature and RADC-coded data, the same coding as the Apple QuickTake 150.

## Sources

- Rung 1: LibRaw 0.22 `src/metadata/identify.cpp` (LGPL-2.1 / CDDL-1.0): the `PXN` signature (the
  first bytes compared with `strcmp`, so `PXN` followed by NUL), 768x512, data offset 3632,
  `filters = 0x61616161` (GRBG) and RADC as the decoder. Facts only.
- The RADC decoder is the repository's existing `CameraRaw/KodakRadcDecoder.cs`, converted from
  LibRaw's `kodak_radc_load_raw` for the QuickTake format (notice in
  `QuickTake/THIRD-PARTY-NOTICE.QuickTake.txt`).

## Layout

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | `50 58 4E 00` — `PXN` and NUL |
| 4 | 3628 | header; not interpreted, kept verbatim in `FotomanPixturaFile.Header` |
| 3632 | … | RADC bitstream for a 768x512 mosaic |

The mosaic is GRBG; RADC's curve linearises the samples to 14 bits (white 0x3FFF). LibRaw also applies
a fixed camera matrix (`simple_coeff(2)`); the renderer here uses its default colour handling, so
colours may differ slightly from LibRaw's.

## Refused

- A missing `PXN\0` signature, a file ending at or before byte 3632, RADC streams that run out or
  carry an invalid scale (as for QuickTake).

## Unverified

No real `.pxn` file was available. The tests hold the reader to a synthetic RADC stream and compare
with LibRaw (`unprocessed_raw`) on that synthetic file when LibRaw is installed.
