# Microsoft Visio drawings

What `FileFormat.Visio` reads and writes, and how a drawing becomes a picture.

| Extensions | Container | Read | Written |
| --- | --- | --- | --- |
| `.vsd` `.vss` `.vst` | compound file with the stream `VisioDocument`, versions 1–6 and 11 (Visio 5 to 2010) | ✅ | ❌ |
| `.vdx` `.vsx` `.vtx` | one XML file, root `VisioDocument` (Visio 2003 to 2010) | ✅ | ✅ `.vdx` |
| `.vsdx` `.vsdm` `.vssx` `.vssm` `.vstx` `.vstm` | OPC package whose main part has a Visio content type (Visio 2013 on) | ✅ | ✅ `.vsdx` |

Sources: [MS-VSDX], the DatadiagramML schema of Visio 2003, and libvisio 0.1 (MPL-2.0), from which the
layout of the binary files is converted. See `THIRD-PARTY-NOTICE.Libvisio.txt`.

## From file to picture

```mermaid
flowchart LR
  vsd[".vsd stream"] --> records["pointers and chunks"] --> model
  vdx[".vdx / .vsdx XML"] --> cells["cells, rows, sections"] --> model
  model["pages, masters, shapes, style sheets"] --> look["cells a shape ends up with"] --> odg["OpenDocument drawing in memory"] --> picture
```

A drawing is a stack of pages. Every page is one picture at 96 dots an inch on a clear ground, with the
background pages it names underneath. Background pages follow the others as pictures of their own. A file
without pages (a stencil) shows its masters instead.

## Shapes

A shape is a set of named cells. A cell the shape lacks comes from the next place that has it:

```mermaid
flowchart LR
  shape["shape"] --> sheets["the shape's style sheets and those they are based on"] --> master["shape of the master"] --> msheets["the master's style sheets"] --> default
```

- Lengths are inches with y pointing up; angles are radians against the clock.
- `PinX`, `PinY` is where the point `LocPinX`, `LocPinY` of the shape lies in its parent. Flips come before the turn.
- `PageScale / DrawingScale` brings lengths of the drawing onto the paper. Sizes of letters, margins of text and
  widths of lines are lengths on the paper already.
- A shape is drawn before the shapes in it, and its text after them.
- A shape on hidden or unprintable layers only is not drawn. If all its layers have one colour, so do its lines,
  areas and letters.
- Colours are `#RRGGBB` or numbers of the document's colour table.
- A colour cell with the value `Themed` has the colour the theme has for the shape's quick style
  (`QuickStyleLineColor`, `QuickStyleFillColor`, `QuickStyleFillMatrix`, `QuickStyleShadowColor`). A page or shape
  with `ColorSchemeIndex` 0 has no theme; then style sheet 0 says the colour.
- Which fill and line of the theme's lists a shape takes is its matrix number. Connectors, shapes with a `BeginX`,
  take their line from `lnStyleLst` of `fmtConnectorScheme`. `tint` and `shade` of a theme colour mix with white and
  black in linear light: `5B9BD5` at a shade of 50 % is `41719C`, as Visio itself caches it.

## Fields

A field in a text is a mark whose words are the value of a row of the section `Field`, written as its format
says: numbers with a unit, fractions, feet and inches, angles, currencies, dates, times, or a pattern in braces
such as `{{dd. MMM. yyyy}}`. Values already written out in the file are taken as they are.

| Version | Mark in the text |
| --- | --- |
| XML files | element `fld` with the words in it |
| 6 and 11 | the character `U+FFFC` |
| 5 | byte `1Eh` and three bytes, the last of which is 20h plus the number of the format (a hypothesis: it holds in every sample) |

## Geometry

| Row | Cells |
| --- | --- |
| `MoveTo` `LineTo` | X, Y |
| `ArcTo` | X, Y end; A bow: how far the middle of the arc lies from the chord |
| `EllipticalArcTo` | X, Y end; A, B a point on the arc; C angle of the longer axis; D ratio of the axes |
| `Ellipse` | X, Y centre; A, B and C, D the ends of two radii |
| `InfiniteLine` | X, Y and A, B two points on it |
| `NURBSTo` | X, Y end; A, C knots; B, D weights; E `NURBS(last knot, degree, x type, y type, x, y, knot, weight, …)` |
| `PolylineTo` | X, Y end; A `POLYLINE(x type, y type, x, y, …)` |
| `SplineStart` `SplineKnot` | X, Y; A, B, C knots; D degree |
| `Rel…` | the same with shares of the width and height; `RelCubBezTo` A, B, C, D and `RelQuadBezTo` A, B are control points |

A section with `NoShow` is not drawn, one with `NoFill` or `NoLine` has only a line or an area. Areas are filled
even-odd over all sections. `Rounding` rounds corners between straight lines.

## Binary files

The stream begins with `Visio (TM) Drawing\r\n\0`; byte 1Ah is the version. At 24h stands the pointer to the
trailer, which holds the pointers to everything else.

| Pointer | Bytes |
| --- | --- |
| versions 6 and 11 | u32 type, 4 unused, u32 offset, u32 length, u16 format |
| version 5 and before | u16 type, u16 format, 4 unused, u32 offset, u32 length |

Bit 1 of the format says that the stream is packed: a flag byte, lowest bit first, tells literal bytes from
references of 12 bits position in a ring of 4096 and 4 bits length less 3. The high nibble says whether a
stream holds data, further pointers, or chunks. A chunk has a type, a number, a level and a length; a chunk of
a level not deeper than the shape's ends the shape. After some chunks stand 4 or 8 bytes more, which depends on
type, level and version; `VisioBinary.cs` has the list.

## Writing

Each picture is a PNG in a shape of type `Foreign` that covers a page of its own with a 96th of an inch for every
pixel. What the first picture says about itself in words becomes the document's properties. A file that was read
is written as it was. Binary files are not made: nothing but Visio itself could tell whether they are right.

## Metadata

Title, subject, author, keywords, description, program and time of creation are read from `docProps` of a
package, from `DocumentProperties` of an XML file and from the summary streams of a compound file.

## Not drawn

`NotDrawn` names what a page has and its picture lacks: pictures of kinds nothing here reads, embedded objects
without a picture, line patterns and fills of a document's own (shown plain), and glow, bevel and other effects of Visio 2013.
