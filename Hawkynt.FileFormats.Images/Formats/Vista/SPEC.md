# Vista data file (Vfile) and Vista plain file (Vplain)

Issue #740. Read and write. The data files of the Vista library (Art Pope, University of British
Columbia, 1993/94), still used by the Lipsia fMRI suite. A Vfile (`.v`) is a text tree of attributes
with typed objects whose binary data follows the tree; a Vplain file (`.vp`) is one image as ASCII
numbers.

## Provenance

- **Rung 1, converted:** Vista 2.2.1 (`vista/FileIO.c`, `ImageType.c`, `PackData.c`, `ReadPlain.c`,
  `ConvertC.c`, `Dictionary.c`, `Type.c`), "Copyright 1993, 1994 University of British Columbia",
  an X11-style permissive licence. See `THIRD-PARTY-NOTICE.Vista.txt`.
- **Real data:** the Lipsia sample files (`data/*.v` of https://github.com/lipsia-fmri/lipsia,
  Apache-2.0), written by Lipsia's fork of the same library. They are not committed for their size;
  `VISTA_CORPUS` points the tests at them.
- No Vista tool was built here (building it was not approved), so the Vfile writer is checked
  against the reader's own source and against the Lipsia files it writes back byte for byte.

## Vfile layout

```
V-data 2 {                                 header "V-data", version 2, then the attribute list
	history: {                              attribute whose value is an attribute list
		vbinarize: "V3.1.0 -min  0.9999"      attribute whose value is a string
	}
	image: image {                          attribute whose value is an object: type name, then its list
		data: 152                             where its binary data starts, after the delimiter
		length: 198218                        how many bytes it has
		nbands: 107
		nrows: 114
		ncolumns: 130
		repn: bit
	}
}
\f\n                                        the delimiter: form feed, line feed
<binary data of all objects>
```

- An attribute is `name: value`. A name is up to 256 characters other than `}`, `:`, blank, tab and
  line feed. A value is `{` (a nested list), or a string followed by `{` (an object of that type), or
  a string. A string is either quoted (`"`, with `\"`, `\n` and a backslash before a line end
  understood) or runs to the next white space.
- Whatever is not an object is a string; numbers are strings too.
- Data offsets count from the first byte after the delimiter. Objects without `data`/`length` have
  no binary data. Blocks may lie anywhere after the delimiter but never before an earlier one.
- The writer puts a tab of indent per level, `data` and `length` first in an object's list, quotes
  any string with a character other than letters, digits, `.`, `-`, `+` and `_`, ends the tree with
  `}`, a line feed and the delimiter, and lays the blocks out in the order the objects appear.

## Images

An object of type `image` has `nrows`, `ncolumns` and `repn` (required) and `nbands`, `nframes`,
`nviewpoints`, `ncolors`, `ncomponents` (default 1). `nbands` must be the product of the other four,
except that a file with only `nbands` set means `ncomponents = nbands`.

| `repn` | Sample | Bytes |
|---|---|---|
| `bit` | 0 or 1 | all pixels of all bands packed together, most significant bit first, `ceil(n / 8)` |
| `ubyte` | unsigned 8 | 1 |
| `sbyte` | signed 8 | 1 |
| `short` | signed 16, big-endian | 2 |
| `long` | signed 32, big-endian | 4 |
| `float` | IEEE single, big-endian | 4 |
| `double` | IEEE double, big-endian | 8 |

Samples run band after band, row after row, column after column. `length` must equal the size.
Other objects (`bundle`, `edges`, `graph`, `volumes`, Lipsia's raw `bundle`s of geometry) are kept
as they are, binary data included, and written back unchanged.

## Vplain layout

White-space-separated tokens; `#` starts a comment to the end of the line. The first four are
`repn nbands nrows ncolumns` (`repn` one of the seven above), then exactly `nbands x nrows x
ncolumns` numbers, read as doubles and converted as Vista's `VConvertImageCopy` does: clamped to the
range of the representation and rounded to the nearest integer, halves to even (`rint`). Nothing may
follow.

## Mapping to pictures

The bands of the images at the top level of the tree are the pages of `IMultiImageFileFormat`, the
first image's bands first; images nested in lists (Lipsia's `sform`) are not pages. An image with
`ncolors` 3 and `color_interp: rgb` and three bands is one RGB page. `ubyte` is `Gray8`, `bit` is
`Gray8` (1 white); `sbyte`, `short` and `long` are `Gray16` as they are where the whole image lies in
0..65535, otherwise, like `float` and `double`, spread over `Gray16` between the lowest and the
highest finite value of the image.

## Writing from a picture

`Gray8` as `ubyte`, black-and-white indexed pictures as `bit`, `Gray16` as `long`, floating-point grey
as `float`, colour as three `ubyte` bands with `ncolors: 3` and `color_interp: rgb`. The extension
`.vp` gives a Vplain file of the same image.

## Detection

A Vfile opens with `V-data`; VIPS, which shares `.v`, opens with a binary magic number. Vplain has no
signature; `.vp` decides.
