# Dolby Vision

A film in Dolby Vision is an ordinary H.265 or AV1 film, the **base layer**, with metadata for every picture. The
metadata says how the samples of the base layer, and of a second **enhancement layer** where there is one, turn into a
BT.2100 PQ picture, and gives advice for displays.

```mermaid
flowchart LR
  B[base layer] --> U1[to full size] --> R[reshape] --> A((+))
  E[enhancement layer] --> U2[to full size] --> D[dequantise] --> A
  A --> M[matrix, PQ to light, matrix, light to PQ] --> P[BT.2100 PQ picture]
  X[metadata of the picture] -.-> R & D & M
```

## Profiles

| Profile | Base layer | Enhancement layer | Here |
| --- | --- | --- | --- |
| 4 | H.265, SDR | half size | refused: the transfer curve of the result is not described anywhere |
| 5 | H.265, no meaning without the metadata | none | composed |
| 7 | H.265, HDR10 | same or half size; full (FEL) or empty (MEL) | composed with its layer |
| 8.1, 8.2, 8.4 | H.265, HDR10, SDR or HLG | none | composed |
| 9 | H.264, SDR | none | refused: no sample and no independent decoder |
| 10 | AV1: 10.0 no meaning without the metadata, 10.1 HDR10, 10.4 HLG | none | composed |
| 20 | MV-HEVC | none | the base view is composed |

## Where the parts are

| Part | H.265 | AV1 |
| --- | --- | --- |
| Metadata | NAL unit of type 62, the last one of layer 0 in the access unit | metadata OBU of type 4 (ITU-T T.35): `B5 00 3B 00 00 08 00`, then the container below |
| Enhancement layer | whole NAL units, each behind the two bytes `7E 01` (type 63), or a track of its own, which then holds the metadata | none |
| Configuration | `dvcC`, `dvvC` or `dvwC` in the sample entry; Matroska: a block addition mapping whose type is that name | the same |
| Parameter sets of the enhancement layer | `hvcE`, an HEVCDecoderConfigurationRecord, or in the stream | none |

Sample entries `dvh1`, `dvhe` and `dav1` ask for composition. With `hvc1`, `hev1` or `av01` a plain player may show the base
layer, unless the configuration says it is not compatible with anything.

Configuration record: version (8, 8 bits), profile (7), level (6), metadata present (1), enhancement layer present (1), base
layer present (1), then in records of 5 bytes or more the compatibility (4): 0 none, 1 HDR10, 2 SDR, 4 HLG, 6 HDR10 of a
Blu-ray disc; compression of the metadata (2).

Container in AV1, not aligned to bytes: 27 bits `0x1BE6841`, the length in bytes as groups of 8 bits with a bit that says whether
another follows (each further group: (length + 1) · 256 + group), the metadata, 17 bits `0x400`.

## Metadata

`u(n)` is an unsigned number of n bits, `ue` and `se` are Exp-Golomb codes as in H.265. In H.265 the byte 25 comes first.

| Field | Coding |
| --- | --- |
| type (2), format, profile, level | u(6), u(11), u(4), u(4) |
| sequence part present | u(1), always 1 |
| explicit chroma filter; type of coefficients; fractional bits, only for type 0 | u(1); u(2); ue, 13 to 32 |
| normalisation; base layer has full range | u(2); u(1) |
| depth − 8 of the base layer, the enhancement layer (upper byte: an extended mapping) and the signal | ue, ue, ue |
| base layer filter; compression of the display part; enhancement layer resampled; no residual | u(1), u(3), u(1), u(1) |
| display part present; mapping of an earlier picture used | u(1), u(1) |
| number of the mapping, used or defined | ue, 0 to 15 |
| *mapping*, unless an earlier one is used | below |
| *display part*, if present | below |
| zero bits to the next byte, CRC-32, the byte 0x80, zero bytes | |

CRC-32: polynomial 0x04C11DB7, start value all ones, highest bit first, over everything after the byte 25.

Coefficients of type 0 are a whole part (`se`, or `ue` where they cannot be negative) plus a fraction of the stated bits; the
fraction counts upwards for negative whole parts too. Type 1 is a 32-bit float.

**Mapping.** Colour space and chroma format (ue, ue); for each component the number of pieces − 1 (ue) and the pivots, each
as the distance from the last (bits of the base layer); with a residual its method (u(3), 0) and two pivots; the numbers of
parts across and down − 1 (ue, ue, always 0). Then for each component and piece a kind (ue):

- 0, polynomial: order − 1 (ue, 0 or 1); for order 1 a bit that must be 0; coefficients of x⁰, x¹ and x².
- 1, regression: order − 1 (u(2), 0 to 2); a constant; seven coefficients for each order.

With a residual, for each component: offset (bits of the enhancement layer), maximum, slope, threshold.

**Display part.** Two equal numbers (ue, ue) and the scene flag (ue). Unless compressed: nine coefficients in units of 2⁻¹³
(16 bits, signed), three offsets in units of 2⁻²⁸, in profile 4 2⁻³⁰ (32 bits), nine coefficients in units of 2⁻¹⁴; transfer curve (16, 16, 16, 32
bits), depth (5), colour space, chroma format and range (2 bits each); darkest and brightest light of the mastering
display (12 bits each, PQ), its diagonal (10). Then one or two lists of blocks: a count (ue), zero bits to the next byte, and for
each block its length in bytes (ue), its level (u(8)) and its content. The second list is there where at least 12 bits are
left. Compressed metadata takes the matrices and the blocks of levels 6, 10, 254 and 255 from the last complete one.

| Level | Content, in bits |
| --- | --- |
| 1 | darkest, brightest, average light (12 each) |
| 2 | target light, slope, offset, power, chroma weight, saturation (12 each), weight (13, signed) |
| 3 | offsets to level 1 (12 each) |
| 4 | anchor light and power (12 each) |
| 5 | black borders left, right, top, bottom (13 each) |
| 6 | HDR10 metadata: brightest, darkest, MaxCLL, MaxFALL (16 each) |
| 8 | target display (8), the trims of level 2 and weight (12 each); from 12 bytes contrast (12); from 13 clip (12); from 19 six saturations (8 each); from 25 six hues (8 each) |
| 9 | primaries of the source (8), from 17 bytes eight coordinates (16 each, signed, units of 1/32767) |
| 10 | display (8), brightest and darkest light (12 each), primaries (8), from 21 bytes eight coordinates |
| 11 | content type (8), reserved (3), reference mode (1), white point (4), reserved (16) |
| 253 | filler |
| 254, 255 | mode and version (8 each); 255 has four more bytes |

Not settled: FFmpeg reads the second byte of level 11 from the other end, white point first. No sample decides it; the order
here is that of dovi_tool.

## Composition

Samples are codes divided by 2^depth. The display metadata takes no part.

1. **Size.** All components are brought to the size of the base layer with bilinear interpolation. Chroma samples lie where
   the stream says (left by default). Samples of an enhancement layer of half size lie on the first of two columns and
   halfway between two rows.
2. **Reshaping.** Each component is limited to its first and last pivot. The piece is the last one whose pivot is not above
   the sample. A polynomial takes the component itself. A regression of order n takes all three, a, b, c:
   constant + Σₖ₌₁ⁿ over (aᵏ, bᵏ, cᵏ, (ab)ᵏ, (ac)ᵏ, (bc)ᵏ, (abc)ᵏ) times their coefficients. Results are limited to 0…1.
3. **Residual**, where its rule is not offset 0, maximum 1, slope 0, threshold 0 for all components: r = code of the
   enhancement layer, rounded, − offset. Added is 0 for r = 0, otherwise sign(r) · min((|r| − ½) · slope + threshold, maximum). The sum is
   limited to 0…1.
4. **Colour.** First matrix · (signal − offsets) gives PQ-coded cone responses; PQ to light; second matrix; the matrix from cone
   responses (Hunt, Pointer, Estévez) to BT.2020; light to PQ.

Output is RGB with 16 bits a component, full range, BT.2020, PQ.

## Sources

| Part | Source | Rung |
| --- | --- | --- |
| Metadata, configuration record, split of the layers | FFmpeg `dovi_rpudec.c`, `dovi_isom.c`, `dovi_split.c` (LGPL-2.1-or-later) | 1, converted |
| Checksum position, level 253, order in level 11 | dovi_tool's `dolby_vision` crate (MIT) | 1, converted |
| Composition | libplacebo `colorspace.c`, `renderer.c` (LGPL-2.1-or-later) | 1, converted |

There is no writer, neither of films nor of metadata: patents cover the coding of H.265 and AV1 and Dolby Vision itself.
