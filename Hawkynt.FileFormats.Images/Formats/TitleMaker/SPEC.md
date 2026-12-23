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

The documented DEMO.EXE is 73,626 bytes with offsets 31,521, 48,114, 60,842 and 65,667. The stub length is variable; do not identify only the evaluation version. The four images are alternative hardware displays, not animation. Each must contain precisely one full-screen raster with a valid active GIF color table, LZW data and trailer. GIF87a is the observed version; GIF89a extension blocks can be preserved as opaque metadata, but their behavior in the DOS stub is unverified. The canvas and image descriptor must both match the mode dimensions. Zero-sized, odd-sized, oversized or offset images and multiple GIF frames are not Title-Maker displays.

## Behavior

- Given a complete indexed executable, when identified by bytes, then all four indexed GIF boundaries, signatures, geometries and trailers must agree; MZ alone, a single appended GIF or unrelated renamed image is not sufficient.
- Given a structurally valid stream, when decoding, then validate the block boundaries and pixel count before delegating rendering to the existing GIF reader; reject malformed sub-blocks, invalid palette indices, unsupported animation or truncation with descriptive data errors. The frame dimensions bound raster allocation.
- Given a complete file, when reading info, then report VGA dimensions, the active palette depth, indexed color, GIF LZW and four images without decompressing pixels. A short header alone does not contain the index.
- Given a decoded file, when writing, then preserve its stub and all original GIF bytes (including metadata) and reconstruct the little-endian index. Never execute the stub.
- Given a caller-supplied licensed TITLEMAK.BIN stub and four exact opaque indexed rasters in mode order, when constructing a file, then encode their GIF87a streams with the existing GIF encoder and construct the index. Refuse nonconforming geometry, palette size, indices or alpha rather than silently quantizing. A caller may also supply four independently encoded GIFs.
- Given no stub, raster-only authoring is unsupported: the shareware executable code is not redistributable under this repository's license. Do not bundle, download implicitly, or synthesize an unverified replacement. The typed writer is available; the arbitrary single-raster registry writer and viewer Convert target are deliberately not advertised.
- Given a valid file in the viewer, when opening or extracting pages, then the four display alternatives are accessible in order and exportable to other supported formats. Ordinary executables are not pictures.

## Validation

Synthetic fixtures independently concatenate a non-executable MZ-shaped test prefix, GIF streams (known raster data), and explicit offsets. Test detection and refusal, all four pages, byte-identical read/write, metadata preservation, palette/geometry restrictions, invalid offsets and truncated/corrupt streams, and viewer page extraction. The prefix is not a distributable DOS display program. The fixture displays are encoded by Pillow, independently of this repository's GIF writer (`Fixtures/make_fixtures.py`). No external executable is run. DEMO.EXE cannot be committed; `TitleMakerDemoTests` reads it from `TITLEMAKER_DEMO` and holds every display to the geometry, palette and index hash Pillow decodes (`Tools/parity/titlemaker_oracle.py`), and to a byte-identical write-back. DOSBox-X display and authoring compatibility remain unverified; no external writer oracle is claimed.
