# Amira/Avizo AmiraMesh lattice (`.am`)

Issue #714. Read and write. AmiraMesh is the native data format of Thermo Fisher Amira and Avizo.
One file holds a text header and one or more data sections. This package reads and writes the
**uniform lattice**: a 2-D image or a 3-D volume. The other AmiraMesh contents (surfaces,
tetrahedral grids, spreadsheets, landmark sets) are refused by name.

## Provenance

- **Rung 1, converted:** [ahds](https://github.com/emdb-empiar/ahds) (EMBL-EBI, Apache-2.0),
  commit `86ccb90`. Taken from it: `grammar.py` (the header grammar), `data_stream.py`
  (`byterle_decoder` for HxByteRLE, `hxzip_decode` as a zlib stream, the type table and the x-fastest
  lattice order). See `THIRD-PARTY-NOTICE.AmiraMesh.txt`.
- **Rung 1, public domain:** T. Weinkauf,
  [Reading AmiraMesh Files](https://www.csc.kth.se/~weinkauf/notes/amiramesh.html). It describes
  `define Lattice`, `BoundingBox`, `CoordType "uniform"`, `Lattice { float[N] Data } @1`, x fastest
  and interleaved components.
- **Rung 2, oracle only:** Bio-Formats `AmiraReader.java` (GPL-2.0-or-later). No code was taken.
  Its `showinf` was run as an oracle. It confirms the same HxByteRLE control-byte rule and zlib
  framing for HxZip.
- **Rung 3, partial:** the Amira 6.5 User's Guide, "AmiraMesh API". It confirms the
  location/data model and names HxByteRLE (per-byte RLE) and HxZip (zlib). It gives no byte
  grammar.

## Layout

```
# AmiraMesh BINARY-LITTLE-ENDIAN 2.1        designation: AmiraMesh|Avizo [3D] format version [<hxsurface>]
define Lattice 284 284 284                  location: 2 or 3 sizes (older files: "nNodes 40499")
Parameters {                                nested name/value tree; values end at ',' or newline;
    Materials { Inside { Id 1, Color 0.64 0 0.8 } }   quoted strings may contain ','
    BoundingBox 0 384.88 0 384.88 0 384.88,
    CoordType "uniform"
}
Lattice { byte Labels } @1(HxByteRLE,360731)   data: location { type[N] name } [=] @k[(codec,bytes)]
# Data section follows
@1
<section bytes>
```

- Formats: `BINARY-LITTLE-ENDIAN`, `BINARY` (big-endian), `ASCII` (whitespace-separated
  decimals). Versions 1.0, 2.0, 2.1 and 3.0 are told apart only by this line. The reader does not
  check the version number.
- Types: `byte` (unsigned 8-bit, as in ahds' binary table and in Labels lattices), `short`,
  `ushort`, `int`, `uint`, `float`, `double`, with `[N]` components interleaved per voxel.
- Order: x fastest, then y, then z. Row 0 of a page is lattice y = 0, the same as Bio-Formats.
- The header ends at the first line that is exactly `@k`. Sections are found **by label**. The
  reader walks from the first `@k`. It steps over a binary section by the byte length the header
  implies (the declared compressed length, or count x size), which binary payloads cannot fool.
  It steps over ASCII and unknown sections by searching for the next `@k` line.
- HxByteRLE: a control byte `c` with the high bit set is followed by `c & 0x7F` literal bytes.
  Any other `c` is followed by one byte that is repeated `c` times. HxZip is a zlib (RFC 1950)
  stream, not gzip. Both carry their compressed byte count in the data pointer.

## Mapping to pictures

Each z-slice is one page of `IMultiImageFileFormat`, the same as the FITS and ERDAS volume
models. Page 0 is the first slice. `PixelData` holds every sample exactly, little-endian.

| Lattice | Page |
|---|---|
| `byte`, 1 component | Gray8. Indexed8 when a `Materials` table exists: a grey ramp with each material's `Id` recoloured by its `Color` |
| `byte[3]` / `byte[4]` | Rgb24 / Rgba32 |
| `short` / `ushort` | Gray16 (`short` offset by 32768, the same as NRRD); `[3]`/`[4]` give Rgb48/Rgba64 |
| `int`, `uint`, `float`, `double` | GrayF32 / RgbF32 / RgbaF32, values kept (`double` narrowed) |
| other component counts | the first component, as above |

A material without `Id` takes its position in the table, which is what test12.am in ahds implies
(Exterior, Inside, then `Spikes` with `Id 3`). This is unverified against Amira itself.

## Writer

The writer produces `# AmiraMesh <format> 2.1`, `define Lattice W H D`, a `Parameters` block
(`Materials` if present, `Content`, `BoundingBox`, `CoordType "uniform"`), one
`Lattice { type[N] name } @1[(HxByteRLE|HxZip,n)]` and the section. It writes all three formats
and HxZip for every type. Compression with ASCII is refused. HxByteRLE is written for `byte`
lattices only, because ahds and Bio-Formats decode it as one byte per voxel. The reader still
decodes a wider HxByteRLE section byte by byte.

`FromRawImage` keeps Gray8/Gray16, RGB(A) at 8 and 16 bits and the float formats. Everything else
is written as 8-bit RGB or RGBA.

The RLE encoder repeats runs of three or more bytes, writes everything else as literals, and
encodes each z-slice on its own, ending each one on a repeat code. Bio-Formats needs both. It
refuses a run that crosses a slice ("Slice n is unaligned"). It also finds the next slice two
bytes past the last code it read, which re-reads a trailing literal. Amira's own encoder may split
runs differently, but any valid stream decodes the same here and in ahds.

## Refused, by name

- `<hxsurface>` files and `# HyperSurface` (not claimed at all).
- Files without a `Lattice` location: tetrahedral meshes, spreadsheets, landmark sets. The message
  lists the locations the file does define.
- `CoordType` other than `"uniform"` (`rectilinear`, `curvilinear`, `stacked`).
- Lattices with other than 2 or 3 dimensions, or more than 64 components.
- Sample types `char`, `long`, `ulong`, `complex` and anything unknown.
- Section codecs other than HxByteRLE and HxZip. A compressed section in an ASCII file.

Every size is checked before allocating. Raw sections must fit in the bytes that remain.
HxByteRLE output cannot exceed 127 bytes per 2 input bytes, and HxZip output cannot exceed
deflate's ~1032:1 ratio (it is also inflated incrementally, never pre-allocated). ASCII needs at
least 2 bytes per value. Arrays never exceed `Array.MaxLength`.

## Extensions

`.am` (primary), `.amiramesh`, `.labels`. Detection is by the `# AmiraMesh` / `# Avizo` signature.
`.grey` (used by Amira for grey lattices) belongs to the headerless raw greyscale format and is not
claimed. A `.grey` AmiraMesh file is still recognised by its signature.

## Verification

- **ahds** (git `86ccb90`, CPython 3.11, numpy 1.x) on its own `testscalar.am`, `testvector2c.am`,
  `testvector3c.am` (float, LE) and `test9.am` (284^3 Labels, HxByteRLE, all zero). The SHA-256 of
  the decoded little-endian samples matches this reader on all four. The first and third files
  are embedded in the tests with ahds' sample values and digests.
- **Writer output, ahds:** 32 files written by this writer, covering byte, short, ushort, int,
  float and double in LE, BE and ASCII with no compression and HxZip, plus byte with HxByteRLE.
  ahds decoded every one to exactly the samples written.
- **Writer output, Bio-Formats 9.0.0** (`bfconvert` to OME-TIFF, read back with tifffile): byte,
  short, ushort, int and float in every format and codec match exactly, including byte HxByteRLE
  after the slice-aligned encoding above. Bio-Formats maps `double` to uint8 (its own limitation),
  and it fails on ahds' real `test9.am` too.
- ahds' `test12.am` (a truncated `3D BINARY 2.0` HxByteRLE header) is refused as truncated. ahds'
  non-lattice files (`test8.am` hxsurface, `TetraMesh.am`, `FieldOnTetraMesh.am`,
  `BinaryHxSpreadSheet62x200.am`) are refused by name.

**Unverified:** no Amira/Avizo-written HxZip, big-endian, ASCII or Materials-coloured lattice from
the wild was available, and none is published. Those paths are verified only through files this
writer made and the two independent readers accepted. The material colours were not compared with
Amira's own rendering. Version 3.0 headers were not seen.
