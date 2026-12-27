# VTK image data (`.vtk` legacy `STRUCTURED_POINTS`, `.vti` XML `ImageData`)

Issue #741. Read and write.

## Provenance

- **Rung 3:** Kitware's "VTK File Formats" (VTK User's Guide; docs.vtk.org/en/latest/design_documents/VTKFileFormats.html):
  the legacy header, the dataset and attribute keywords, the XML elements and attributes, and the appended
  data section.
- VTK's sources (BSD-3-Clause: `vtkDataReader.cxx`, `vtkDataWriter.cxx`, `vtkXMLDataParser.cxx`,
  `vtkXMLWriter.cxx`) settled what the document leaves open: binary legacy data starts after the newline that
  ends the keyword line; ASCII colours are fractions read as `(unsigned char)(255 × f + 0.5)`; names escape
  bytes below 33, above 126, `"` and `%` as `%XX`; the header of compressed XML data (block count, block size,
  last block size, compressed sizes) and that it is base64-encoded apart from the blocks. No code was converted.
- **Oracle:** VTK 9.7 (`vtkStructuredPointsReader`, `vtkXMLImageDataReader`). `Tests/.../VtkImage/Fixtures/expected.tsv`
  holds what it reads from the fixtures (made with VTK's own writers by `make_fixtures.py`) and from the files
  written here. Real images from PyVista's vtk-data (Apache-2.0: vase, head, ironProt, carotid, brain) agree as
  well through `RealImages_AgreeWithVtk` when `VTK_CORPUS` points at them; they are too large to commit.

## Legacy

```
# vtk DataFile Version x.y
title
ASCII | BINARY
DATASET STRUCTURED_POINTS
DIMENSIONS nx ny nz        (or EXTENT x0 x1 y0 y1 z0 z1)
SPACING sx sy sz           (or ASPECT_RATIO)
ORIGIN ox oy oz
POINT_DATA n | CELL_DATA n
SCALARS name type [components]
LOOKUP_TABLE name
...
```

Attributes: `SCALARS`, `COLOR_SCALARS` (bytes in binary files, fractions in ASCII ones), `VECTORS`, `NORMALS`,
`TEXTURE_COORDINATES`, `TENSORS`, `TENSORS6`, `GLOBAL_IDS`, `PEDIGREE_IDS`, `FIELD` (arrays `name components
tuples type`), `LOOKUP_TABLE name size` (RGBA), `METADATA` (skipped to the blank line). Types: `bit` (packed,
first bit most significant), `char`, `signed_char`, `unsigned_char`, `short`, `unsigned_short`, `int`,
`unsigned_int`, `long`, `unsigned_long` (read as 64 bits), `vtktypeint64`, `vtktypeuint64`, `float`, `double`.
Binary data is big-endian. Point data is x fastest, then y, then z.

## XML

`<VTKFile type="ImageData" byte_order header_type compressor>`, `<ImageData WholeExtent Origin Spacing Direction>`,
`<Piece Extent>` (several are placed into the whole extent), `<PointData Scalars>`, `<CellData>`,
`<DataArray type Name NumberOfComponents format offset>`. Formats: `ascii`; `binary` (base64 in the element);
`appended` (at `offset` after the `_` of `<AppendedData encoding="raw|base64">`). Binary data starts with a
header of `header_type` (UInt32 default, UInt64) numbers: uncompressed the byte count; compressed the block
count, block size, last block size (0 = whole) and every block's compressed size. Compressors: zlib, LZ4 (raw
blocks), LZMA (xz streams). `String` arrays are skipped.

## Writing

Legacy: version 3.0, binary (big-endian) or ASCII; the active point array as `SCALARS` (`COLOR_SCALARS` for
colours), the others in a `FIELD`; cell arrays likewise under `CELL_DATA`. XML: version 1.0, little-endian,
UInt32 headers, appended raw, appended base64, binary or ASCII, uncompressed or zlib in 32 KiB blocks. Bit
arrays only go to legacy files. 64-bit numbers in ASCII are written through doubles.

## Pictures

Every z-slice. The active array (the `SCALARS`/`COLOR_SCALARS` array, or the XML `Scalars`, else the first):
bytes of three or four components are RGB or RGBA, any other array shows its first component as grey
(`ScientificVolume/VolumeSamples`). Row 0 is y = 0.
