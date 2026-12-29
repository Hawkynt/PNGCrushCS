# Rawzor 0.47 authoring for Canon CR2

The EOS 350D RAW, EOS 40D RAW and EOS 40D sRAW profiles below restore the
entire original CR2 in Rawzor's public SDK. Author from the original lossless
JPEG samples, JPEG tables and TIFF metadata. Use the
[Rawzor envelope](RAWZOR-SPEC.md) and
[shared sensor model](https://github.com/Hawkynt/PNGCrushCS/blob/1564ecaccee1c04d12390beef1abca21a238cdc7/docs/RAWZOR-SPEC.md#shared-sensor-model).

## Reference files and dispatch

The public Linux x64 [Rawzor SDK](https://www.squeezechart.com/sdk.7z)
contains `rwz_sdk.so` with SHA-256
`ecb5fa294b9d258ba9148d471f91294ebb899d4c2971d112da29930abba71b66`.
REA and Ghidra 12.1.4 recovered the dispatch at ELF `0x3a350`. Trace the
indirect sensor call at `0x3a394` after reconstructing the metadata. The
full-size Bayer and subsampled sRAW paths select distinct callbacks.
Addresses below are ELF addresses. Ghidra adds `0x100000` at its default
image base for this binary.

| Original camera file | SHA-256 | Callback | Strip offset / length | Lossless JPEG SOF3 | TIFF `0xc640` |
| --- | --- | --- | --- | --- | --- |
| [EOS 350D](https://www.rawsamples.ch/raws/canon/350d/RAW_CANON_350D.CR2) | `e496788ece326162723b1ade9bb55b61c56d59738400892166e044d1e5ddc175` | `0x1e9e0` | 462,977 / 6,254,086 | 1,758 × 2,328, 12 bits, two `1×1` components | `1, 1758, 1758` |
| [EOS 40D RAW 1.0.3](https://www.rawsamples.ch/raws/canon/40d/RAW_CANON_40D_RAW_V103.CR2) | `b2079d0b03140872d747742e123f6476ffe39bd113b1f9af706d472dc632bc24` | `0x1e9e0` | 1,402,056 / 9,928,200 | 1,972 × 2,622, 14 bits, two `1×1` components | `1, 1952, 1992` |
| [EOS 40D sRAW 1.0.3](https://www.rawsamples.ch/raws/canon/40d/RAW_CANON_40D_SRAW_V103.CR2) | `152382ce4dbf644899d12b41b4c577f07638aa3ec5745ac344c36bad93826125` | `0x1e0e0` | 1,475,980 / 5,324,885 | 1,944 × 1,296, 15 bits, components `2×1`, `1×1`, `1×1` | `3, 976, 960` |

Read the raw IFD offset at byte 12 and find the strip from TIFF tags `0x0111`
and `0x0117`. In all three strips, SOI is followed by DHT, SOF3, SOS,
scan bytes and EOI. SOS selects predictor 1 and point transform 0. The
full-size strips use DC table 0 for component 1 and table 1 for component 2.
The sRAW strip uses DC table 1 for both subsampled chroma components.
The SOF3 width in a two-component strip counts sample pairs. Keep the
slice widths in the source coordinate system used by each callback.
[CR2 marker and slice reference](https://github.com/lclevy/canon_cr2/blob/main/readme.md).

## Full-size Bayer sensor section

Decode the sensor JPEG's canonical DC Huffman codes and signed differences
in scan order. Predictor 1 uses the previous sample of the same component
along a JPEG row. For the first pixel of a row use that component's first
sample of the preceding JPEG row. Start the scan at `1 << (precision - 1)`
for each component. `FF 00` in the entropy scan represents a data byte `FF`.
The three reference strips have no restart intervals. Keep the final scan
alignment bits from the input before advancing to EOI.

For both Bayer files, keep the scan's alternating component order in the
Rawzor stream. Let `i` count individual component samples from the start of
the scan. Read `(n, w, last)` from TIFF `0xc640`. Select slice
`s = min(floor(i/(w × height)), n)`. Subtract `s × w × height` from `i`
to obtain the slice-local index. Divide by the selected slice width `w` or
`last` to obtain the sensor row. Take the remainder and add `s × w` to
obtain the sensor column. This mapping chooses Rawzor model state. JPEG
prediction still uses the original scan coordinates.

Use five independent models with width equal to the full sensor row width,
`2 × JPEG SOF3 width`. Set `range = 1 << precision`, reset threshold 64,
and gradient bucket count 9. On every mapped row change advance all five
models. A model with no samples since the last advance retains its buffers.
Use model 4 whenever the sample lies above the top crop or left of the left
crop. Otherwise select the two-bit index from `0xb4b4b4b4`, shifting by
`4 × ((row - top) & 7) + 2 × ((column - left) & 1)`.
The SDK's Bayer selector is at ELF `0x250b0`. `0x142b0` initializes a model,
`0x14500` reads its next residual, and `0x14720` advances the row state.

| Profile | Full sensor width × height | Top / left crop | Model range |
| --- | --- | --- | ---: |
| EOS 350D RAW | 3,516 × 2,328 | 14 / 42 | 4,096 |
| EOS 40D RAW | 3,944 × 2,622 | 18 / 30 | 16,384 |

## EOS 40D sRAW sensor section

The 15-bit lossless JPEG has two horizontal Y samples and one each of Cb
and Cr per MCU. Recover absolute values in order `Y0, Y1, Cb, Cr`.
For predictor 1 the Y samples use the prior Y sample on the same row,
including the Y0 just decoded before Y1. At the start of a row use the
preceding row's first Y0. Cb and Cr each use their own preceding sample,
with the same first-column rule. The first predictor for each component
is 16,384. Preserve these source component values without a color transform.

The native sRAW callback initializes four models. Both Y samples use model 0
consecutively. Cb uses model 2 and Cr uses model 3. Model 1 is unused in
this `2×1` profile. The native model width is 1,944 and the model range is
65,536, independently of the JPEG sample precision. Its other model
parameters are reset threshold 64 and gradient bucket count 9.

For each of three regular slices, process 244 MCUs per mapped row. The
final slice has 240 MCUs per mapped row. These values are the TIFF slice
widths 976 and 960 divided by the four samples per MCU. Every slice has
1,296 rows. Advance the model rows before each mapped slice row. The
Rawzor residual order is the MCU order of the source entropy scan.

## Archive sections

Preserve the preview JPEG from its SOI through its complete SOS segment in
metadata. Put its scan bytes through the preview EOI into the thumbnail
section, unchanged. Preserve the sensor JPEG marker header through its SOS
and keep its EOI in metadata. Put only its scan into the sensor model.
Append the original sensor JPEG's alignment bits to the residual stream in
MSB-first order. Then zero-pad the residual stream to its own byte boundary.
There is no prefix bit in these three sensor streams.

The four metadata range words are `previewEntropyStart`,
`previewEndExclusive`, `sensorEntropyStart`, `sensorEndBeforeEoi` in that
order. The bzip2 stream contains the three retained intervals of the original
CR2. Use an empty auxiliary suffix. A metadata-only reader must recover the
exact retained ranges while leaving the two removed spans zero-filled.
For fresh archives set the required and creator versions to 47 and the three
unresolved header words to zero. Write the sensor, thumbnail and metadata
sections in that order, starting at archive offset 62. Record their absolute
locations in the header.

| Profile | Preview entropy start / end | Sensor entropy start / end | Final JPEG pad | Residual size | Residual SHA-256 |
| --- | --- | --- | --- | ---: | --- |
| EOS 350D RAW | 10,317 / 161,365 | 463,071 / 6,717,061 | six one bits | 5,114,678 | `c8437c4090729eaa22f25e35a7b99276cc020cf26251c7cd9e3d4eb520549a76` |
| EOS 40D RAW | 47,177 / 457,270 | 1,402,154 / 11,330,254 | five one bits | 8,824,237 | `ef6a526b39b9b1e56dd202b9d67b22173b0d2e0fddea0f39583ba0341ef7f0cc` |
| EOS 40D sRAW | 50,005 / 531,194 | 1,476,085 / 6,800,863 | four one bits | 3,973,983 | `ae028dae738df41851a6659c03c0982214744ac30065891e072c77617a70f604` |

## Native verification

Use bzip2 level 9 on the exact retained ranges for the vector hashes below.
`m_rwz_decompress` returned 0 and restored each source file byte for byte,
including the stuffed JPEG scans, both EOI markers and original metadata.
Both section orders succeeded. Section order changes the archive offsets
and digest without changing reconstruction.

| Profile | Archive bytes | Sensor-first SHA-256 | Metadata-first SHA-256 |
| --- | ---: | --- | --- |
| EOS 350D RAW | 5,362,458 | `cf90caf15820a83aadfb33087fca62f11ab35c270df3831bd4aaff1889bd377f` | `07e08b9b4e90ed521321daad0295e59c596024713e21b6c27327fdaa9679bc95` |
| EOS 40D RAW | 9,890,436 | `5a247d60e06f2e96b09e9c04aca97a6e0647dc74d01b6d536667d8c5cf61915f` | `c168f2409d5679122f02ce8049e6f44eea63701fbbb5b9a442b92f1289cc8b74` |
| EOS 40D sRAW | 5,125,856 | `e6dcf143fedb31eeb57141e7d7837a6e7303afe1ec7caa6eaccef0b76fc2258e` | `e192932364769fa359ec420ea015622899bd5d3f58737a9a365a217effaeba58` |

Given one of the source files, an authored archive must match the specified
sensor profile and restore every input byte in the vendor SDK. A reader
must restore both archive section orders and retain the original camera
metadata. To extend this profile, verify additional camera geometries,
sampling factors, restart intervals, JPEG predictors and native recordings
from earlier Rawzor versions. The vendor decoder has additional paths for
these cases. The three vectors use predictor 1 and point transform 0.
