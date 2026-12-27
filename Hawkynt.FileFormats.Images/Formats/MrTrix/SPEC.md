# MRtrix3 image (`.mif`, `.mif.gz`, `.mih` + data file)

Issue #731. Read and write. A text header of `key: value` lines, then the voxels, in the same file (`.mif`) or
in files the header names (`.mih`).

## Provenance

- **Rung 3:** MRtrix3's own documentation, `docs/getting_started/image_data.rst` ("The MRtrix image formats"):
  the header keys, the data type names, the layout notation, `file:` and the `.mih` variant.
- MRtrix3's sources (MPL-2.0, `core/formats/mrtrix_utils.*`, `core/datatype.cpp`) were read only to settle what
  the documentation leaves open: where `mrconvert` puts the voxels, and that bits are packed most significant
  first. Nothing was converted from them, so no MPL notice is needed. The names of the data types are copied.
- **Oracle:** MRtrix3 3.0.8 (`mrinfo -json_all`, and `mrconvert` to NIfTI read with nibabel 5.5).
  `Tests/.../MrTrix/Fixtures/expected.tsv` holds what it reads from the fixtures and from the files written here.
  MRtrix3's own test corpus (github.com/MRtrix3/test_data, 455 images, no licence, not committed) agrees as
  well, through the test `TheMrTrixCorpus_AgreesWithMrTrix` when `MRTRIX_CORPUS` points at a clone of it.

## Header

The first line is `mrtrix image`. Then one `key: value` a line until a line `END`; anything after `#` is a
comment, keys are matched without regard to case, and blank lines are skipped. Compulsory:

| Key | Value |
| --- | --- |
| `dim` | sizes, comma-separated, one an axis |
| `vox` | voxel sizes, as many; `nan` is allowed |
| `layout` | one `+`/`-` and rank an axis: `+0,+1,+2` is x fastest. A `-` runs backwards |
| `datatype` | below |
| `file` | `. <offset>` for the same file, or a file name and an optional offset; may repeat |

Optional: `transform` (three lines of four numbers: the voxel-to-scanner matrix), `scaling` (`offset,scale`:
value = offset + scale × stored). Every other key is kept in order, repeated keys too: `comments`,
`command_history`, `dw_scheme` (one line a volume: direction and b-value), `mrtrix_version`.

## Data types

`Bit`, `Int8`, `UInt8`, `Int16`, `UInt16`, `Int32`, `UInt32`, `Int64`, `UInt64`, `Float32`, `Float64`,
`CFloat32`, `CFloat64`; every type wider than a byte takes `LE` or `BE`, and without one is native, read as
little-endian. Bytes with a byte order are refused. Bits are packed most significant first. Complex numbers are
real and imaginary parts; the picture shows the magnitude.

## Layout

Strides follow the ranks: the axis of rank 0 steps by one voxel, the next by its size, and so on. An axis with
`-` starts at its far end, so voxel 0 of that axis is the last one stored.

Axes stay as stored. MRtrix by default turns and flips them on loading until the transform is close to the
identity (`RealignTransform`); its tools are asked with `-config RealignTransform false` to compare. The voxel
sizes MRtrix reports are `vox` times the length of each transform column where that column is not of unit
length (`SpatialVoxelSizes`); `VoxelSizes` keeps `vox` as written.

## Writing

The header is written in `mrconvert`'s order (`dim`, `vox`, `layout`, `datatype`, `transform`, `scaling`,
then the other keys) and `file: . <offset>` with the offset aligned to four bytes past the header, as
`mrconvert` does. `.mih` files name `<name>.dat` beside them and have no `END`. `.mif.gz` is the `.mif` under
gzip. Keys that would clash with the compulsory ones, values with newlines or `#`, and layouts that are no
permutation are refused.

## Pictures

Every plane of the first two axes is a picture, the third axis counting fastest, then the fourth.
`ScientificVolume/VolumeSamples` says how numbers become grey: bytes directly, whole numbers up to 65535
directly as 16 bits, others spread between the lowest and highest number of the whole image. The picture
carries `MRtrix.DataType` (and `MRtrix.Lowest`/`MRtrix.Highest` where it spread them) so that writing it back
restores the type and the numbers.
