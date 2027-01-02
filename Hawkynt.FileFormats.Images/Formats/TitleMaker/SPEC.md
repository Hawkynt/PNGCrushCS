# Title-Maker self-displaying EXE

## Wire format (#874)

Rung 3: Oxford Computer Journals Ltd (1991), TITLEMAK.ZIP, README.TXT and MAKETITL.BAT, as transcribed and checked against DEMO.EXE in the [sourcing notes](https://github.com/Hawkynt/PNGCrushCS/issues/874#issuecomment-7786484269). [Original archive](http://cd.textfiles.com/simtel/simtel0595/DISC1/GIF/TITLEMAK.ZIP); [format overview](http://fileformats.archiveteam.org/wiki/Title-Maker). No compatible source or distinct decoder is known. The archive was retrieved for the implementation: DEMO.EXE (SHA-256 `bfcf5470…f18d32`) is TITLEMAK.BIN (31,521 bytes) followed by VGA.GIF, EGA.GIF, CGA.GIF and EGAM.GIF in that order, exactly as MAKETITL.BAT's `copy /b` line concatenates them before MAKEIDX's `sizes.bin`, and every offset, geometry and palette size below agrees with it.

A DOS MZ executable stub is followed immediately by four complete standalone GIF streams, then a 16-byte index of four unsigned little-endian 32-bit absolute start offsets. The end of each stream is the next offset (or the index start for the last stream). No search for incidental GIF signatures in the executable is needed.

| Index | Display | Canvas | Maximum palette entries |
| --- | --- | --- | ---: |
| 0 | VGA | 640 × 480 | 16 |
| 1 | EGA | 640 × 350 | 16 |
| 2 | CGA | 640 × 200 | 2 |
| 3 | EGA monochrome / Hercules | 640 × 350 | 2 |

The documented DEMO.EXE is 73,626 bytes with offsets 31,521, 48,114, 60,842 and 65,667. The stub length is variable; do not identify only the evaluation version. The four images are alternative hardware displays, not animation. Each must contain precisely one full-screen raster with a valid active GIF color table, LZW data and trailer. The 1991 evaluation stub requires GIF87a for playback. The structured reader and writer can preserve original GIF89a bytes on archival rewrites. The canvas and image descriptor must both match the mode dimensions. Zero-sized, odd-sized, oversized or offset images and multiple GIF frames are not Title-Maker displays.

## Behavior

- Given a complete indexed executable, when identified by bytes, then all four indexed GIF boundaries, signatures, geometries and trailers must agree; MZ alone, a single appended GIF or unrelated renamed image is not sufficient.
- Given a structurally valid stream, when decoding, then validate the block boundaries and pixel count before delegating rendering to the existing GIF reader; reject malformed sub-blocks, invalid palette indices, unsupported animation or truncation with descriptive data errors. The frame dimensions bound raster allocation.
- Given a complete file, when reading info, then report VGA dimensions, the active palette depth, indexed color, GIF LZW and four images without decompressing pixels. A short header alone does not contain the index.
- Given a decoded file, when writing, then preserve its stub and all original GIF bytes (including metadata) and reconstruct the little-endian index. Never execute the stub.
- Given a caller-supplied licensed TITLEMAK.BIN stub and four exact opaque indexed rasters in mode order, when constructing a file, then encode their GIF87a streams with the existing GIF encoder and construct the index. Refuse nonconforming geometry, palette size, indices or alpha rather than silently quantizing. A caller may also supply four independently encoded GIFs.
- Given no stub, raster-only authoring is unsupported: the shareware executable code is not redistributable under this repository's license. Do not bundle, download implicitly, or synthesize an unverified replacement. The typed writer is available; the arbitrary single-raster registry writer and viewer Convert target are deliberately not advertised.
- Given a valid file in the viewer, when opening or extracting pages, then the four display alternatives are accessible in order and exportable to other supported formats. Ordinary executables are not pictures.

## Validation

Synthetic fixtures independently concatenate a non-executable MZ-shaped test prefix, GIF streams (known raster data), and explicit offsets. Test detection and refusal, all four pages, byte-identical read/write, metadata preservation, palette/geometry restrictions, invalid offsets and truncated/corrupt streams, and viewer page extraction. The prefix is not a distributable DOS display program. The fixture displays are encoded by Pillow, independently of this repository's GIF writer (`Fixtures/make_fixtures.py`). No external executable is run. DEMO.EXE cannot be committed; `TitleMakerDemoTests` reads it from `TITLEMAKER_DEMO` and holds every display to the geometry, palette and index hash Pillow decodes (`Tools/parity/titlemaker_oracle.py`), and to a byte-identical write-back. The independent DOS authoring and display checks below also cover fresh encoded data.


## Native 1991 authoring and display checks

The evaluation stub is 31,521 bytes with SHA-256
`173cfdbe2e22347b36f571958ca12a2efeaded03d5c5bb604c5c2d157664479d`.
The original `MAKETITL.BAT`, `GETSIZE.EXE` and `MAKEIDX.EXE` ran in an
offline DOSBox 0.74-3 guest. With fresh input GIFs, the DOS tools produced
exactly the same 68,299 bytes as independent concatenation and the
managed `TitleMakerWriter.Create(stub, gifs)` overload. The output
SHA-256 is `cdba62246fe2bb68947b97cba87c03001ab525176ab9d81eeac15a9206aa2877`.
The index is `[31521, 46047, 56565, 61015]`. The batch measures the
stub and first three GIF lengths to compute these four start offsets.
[Original SimTel archive](https://ftpmirror2.infania.net/sites/ftp.simtel.net/pub/simtelnet/msdos/gif/titlemak.zip).

For files intended for the 1991 stub, write a single GIF87a image with
a global color table and no local table. Set the canvas and image
rectangle to the exact size listed above. Use one opaque raster at
origin zero. Encode the index values, including their original order,
through GIF LZW. GIF LZW minimum code size 8 worked in the authored
profiles. The original demonstration uses minimum 4 for VGA and EGA
and minimum 2 for both monochrome streams. Its four images are
interlaced. EGA fixtures also verified both interlaced and sequential
rows, and global tables with 2, 4, 8 and 16 entries.

The 1991 player refused a well-formed GIF89a carrying just one image and
no extension. It gave the same type error for GIF89a comment, graphic
control and application extension cases. GIF87a fixtures with a local
table only, or with both global and local tables, also failed to display
the expected EGA raster. The managed structural API can retain bytes
that the original executable cannot display. Expose native playback
compatibility separately from archival preservation.

The original evaluation prompt is acknowledged by pressing Return. On
EGA, the stub renders the index using a fixed palette in which index `i`
has `R=170*((i>>2)&1)`, `G=170*((i>>1)&1)` and
`B=170*(i&1)+85*((i>>3)&1)`. A fixture with sixteen different embedded
RGB triples produced the same EGA framebuffer. For CGA and Hercules,
index 0 is dark and index 1 lit. Reversing the GIF's two palette RGB
triples produced the same framebuffers as the standard black/white
table. The arrangement of the indices therefore determines monochrome
polarity on these adapters.

DOSBox 0.74-3 captured EGA at 640 × 350 and CGA at 640 × 400 with
each 200-line source row doubled. The Hercules framebuffer is 720 × 348.
It displays source columns 0–639 and rows 0–347 at the upper left and
leaves the rightmost 80 columns dark. All visible pixels matched the
expected adapter projection. This also held for a fresh executable
created with the managed raster overload, SHA-256
`69782f5e973b6aa1510fa47138aa19e5b7ce8afecf36c2b9933b0244e2187d7d`.
DOSBox Staging 0.83.1 entered VGA mode 12h at 640 × 480. Its captures did
not reliably distinguish deliberately different input executables, so
VGA pixel parity needs an independent reference capture.

For the standard fixture, use `i=(floor(x/36)+3*floor(y/22)+modeIndex)%N`,
with the mode indices and exact raster geometry from the
format table and `N=[16,16,2,2]`. Use the 16-color IBM RGBI palette
for the two color inputs and black then white for monochrome. The
following SHA-256 hashes cover top-to-bottom RGB framebuffer bytes,
including the DOSBox row doubling and right margin where applicable.

| Verified framebuffer | Bytes from the emulator |
| --- | --- |
| EGA 640 × 350 | `2d839907c83e3763ab537fc26f786fd1bb1f64fbe728e89c406ee61c6a27d70b` |
| CGA 640 × 400 | `932521eb7dd56d34b69f7cd468e5308971dd417c8a08dca3da4ec8428eddd10a` |
| Hercules 720 × 348 | `5a3b373cc83c4849b71d3e1a0123577a3c74e8ad3067c427dcd05fbe7f80fcfe` |
