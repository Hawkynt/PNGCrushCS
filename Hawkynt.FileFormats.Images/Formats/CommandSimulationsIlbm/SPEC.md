# Command Simulations ILBM (no extension; `.csilbm` here)

Issue #752. Games by Command Simulations store pictures as IFF
ILBM written by a little-endian program: every four-character id is reversed and every length and
BMHD word is little-endian. Read and write. One image a file.

## Provenance

Rung 1: Deark's `cs_ilbm` module (`modules/ilbm.c`, MIT, commit 70c2acb), converted to C# in
`CommandSimulationsIlbmCodec.cs`; see `THIRD-PARTY-NOTICE.CommandSimulationsIlbm.txt`. The ILBM
itself is decoded and encoded by this package's `Ilbm` reader and writer.

Oracle: Deark built locally. Its output for the hand-built test file is embedded in the tests;
ten real files (the `commandSimulationsGameGraphic` samples of the discmaster/sembiance collection,
kept locally only) were compared with Deark's PNGs: every colour matches in all ten, and so does
the transparency once the transparent colour of masking 2 is applied (see Decoding).

## Decoding

The standard ILBM decoding of the package. A picture with masking 2 (all known files) leaves its
transparent colour index clear, as Deark does; the ILBM decoder applies that for every ILBM (#1928).

## Layout

| Offset | Field |
| --- | --- |
| 0 | `MROF` |
| 4 | `u32le` FORM length (may count one byte more than the file has: the closing pad byte is missing) |
| 8 | `MBLI` |
| 12 | chunks: reversed id, `u32le` length, data, pad to even |

Chunks kept:

- `DHMB` (BMHD), 20 bytes. Fields in standard order — width, height, x, y (words), planes, masking,
  compression, pad (bytes), transparent colour (word), x and y aspect (bytes), page width and
  page height (words) — each word little-endian.
- `PAMC` (CMAP) and `YDOB` (BODY): byte data, copied unchanged.

Every other chunk (`GMAC`, `BARG`, `GNRC` in the known files) is dropped: some are
big-endian or otherwise nonstandard, so Deark does not trust them either.

## Detection

`MROF`, a FORM length whose top byte is below 0x20, `MBLI`. Standard big-endian ILBMs are never
claimed. The files carry no extension; `.csilbm` exists only so the format can be chosen by name.

## Writing

A standard ILBM from the `Ilbm` writer, converted back: ids reversed, lengths and BMHD words
little-endian, only BMHD, CMAP and BODY kept.

## Refused

A file without the header, without BMHD or BODY, a BMHD of other than 20 bytes, a chunk running past
the FORM; everything the `Ilbm` reader refuses (dimensions, plane counts, truncated BODY).

## Unverified

All known samples use masking 2 (transparent colour) and compression 0 or 1. Files with a mask
plane, HAM or EHB were not seen.
