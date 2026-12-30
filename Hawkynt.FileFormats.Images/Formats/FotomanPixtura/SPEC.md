# Logitech Fotoman Pixtura raw (PXN)

Issue #612. The Logitech Fotoman Pixtura (1997) stores its captures as `.pxn` files. The managed registration reads captures. The sensor uses Kodak lossy RADC. Fresh authoring and the available oracle are specified below.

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

A camera-produced `.pxn` specimen is still required to identify the native header subrecords and trailer behavior. The managed tests include a synthetic absolute RADC fixture and an optional LibRaw comparison.

## Authoring profile

The domain input is a 768 × 512 GRBG sensor plane, with an original 3632-byte header for a structural rewrite. Use the [shared five-bit Kodak RADC authoring profile](../QuickTake/SPEC.md#kodak-radc-picture-encoding). The stream has 128 four-row groups. Use the Pixtura dimensions for the predictor and interleave. For a structural rewrite keep the captured header, the compressed section and any suffix exactly. For fresh output using a native header template, keep its metadata opaque until its original payload and preview dependencies are understood. A zero-filled header with `PXN\0` is an independently verified minimal LibRaw profile.

LibRaw 0.22.3 identified a generated file as Logitech Fotoman Pixtura and reconstructed each of its 393,216 sensor samples. The fresh fixture starts with the four-byte magic and 3628 zero bytes, then uses the QuickTake specification's mixed-tree recipe and four zero lookahead bytes. All seven residual tables, the absolute mode, variable block state and the extended predictor run were exercised. File length is 267,028 and file SHA-256 is `69d8db2d3cd22f60aebed4b8a696d76f34fa7d020ad7c2fd7b6bfa1cc6457a8e`. The landscape little-endian u16 mosaic SHA-256 is `86326176065178abb22587912c4f9955f67cc68df5c2bedcb1b1ec250e66d7d0`. Use `unprocessed_raw -T` or read `LibRaw.imgdata.rawdata.raw_image` after opening and unpacking.

The available reference establishes sensor coding and minimal framing. Pixtura capture settings, embedded previews and vendor application acceptance require original data or additional vendor tooling. [LibRaw RADC reference](https://github.com/LibRaw/LibRaw/blob/0.22.3/src/decoders/kodak_decoders.cpp).
