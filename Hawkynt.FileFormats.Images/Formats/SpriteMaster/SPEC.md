# Sprite Master (DOS, Frederick P. Sexton Jr., 1991)

## Evidence and scope

Rung 4: layout observations in [issue #868's sourcing notes](https://github.com/Hawkynt/PNGCrushCS/issues/868#issuecomment-7786483420), derived from the [original distribution](http://cd.textfiles.com/psl/pslmonthly25/words/dos/gr_draw/spr_mast.zip). The [format catalogue](http://fileformats.archiveteam.org/wiki/Sprite_Master) identifies the program, but does not specify the coding. The distribution could not be retrieved here, and no reusable implementation or normative layout specification was located. No executable code or sample art is included. This is a conservative implementation of the observed stored layout, not a reconstruction of the unconfirmed compressed coding.

## Stored sprite (.SPR)

All integers are unsigned little-endian.

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 2 | Storage indicator: zero for the observed stored sprite |
| 2 | 2 | Width in bits (8 times the pixel width) |
| 4 | 2 | Height in pixels |
| 6 | width × height | One unsigned palette index per pixel, in raster order |
| 6 + width × height | 2 | Zero bytes observed after the stored raster |

The original 320×200 stored sample was 64,008 bytes. Limit dimensions to the SCREEN 13 raster (1–320 by 1–200), require width-in-bits divisible by eight, and accept only the observed exact length and zero trailer. The writer emits this same layout; odd pixel counts and small geometries are exercised with constructed files, not asserted to be confirmed by the DOS program. No signature exists. Use an exact whole-file structural check, ranked below strong signatures; the filename extension alone is not evidence. Nonzero storage indicators are explicitly unsupported: the compressed examples do not yet have a validated run coding. No inference of transparency from index zero.

## Companion palette (.ARY)

Not an independent image: exactly 768 bytes, 256 RGB triples of six-bit VGA DAC values (0–63). Preserve the DAC bytes, expand with bit replication for display, and reduce eight-bit channels by taking their high six bits for writing. When reading a named sprite, prefer its same-stem ARY, then SHADE.ARY in the same directory (DOS case-insensitive spelling); reject a malformed present palette. A byte-only or palette-less sprite uses a neutral grayscale display ramp, not a claim about Sprite Master's actual default SHADE contents. A named write emits the ARY beside the SPR; byte-only writing cannot emit a second file, so callers must serialize the palette separately. ARY is not registered as an image extension.

## Observable behaviour

- Given a stored sprite with validated geometry and trailer, when decoded, then it yields exactly the stated number of 8-bit indices; header-only info reports that geometry, indexed color and stored coding.
- Given a matching ARY (or SHADE.ARY when the matching file is absent), when reading a file, then the named palette supplies the colors; given no palette, indices are unchanged.
- Given an indexed image with representable DAC colors, when written to a named file and read back, then indices and colors are preserved; other RGB colors are quantized to at most 256 colors and six bits per channel. Alpha is not stored.
- Given an invalid geometry, missing/nonzero trailer, inconsistent payload length, out-of-range DAC value or compressed indicator, when read explicitly, then it is refused rather than rendered as a plausible but incorrect picture.
- Given other SPR formats or a PNG, JPEG or BMP renamed to SPR, when detection is asked, then the Sprite Master stored structure must not claim them.

## Outstanding verification

The DOS program and all five original sprites remain to be tested; in particular compressed streams, array padding for odd pixel counts, exact fallback palette contents and original writer acceptance. No independent writer oracle is claimed. The issue remains partial until the compression is recovered and interoperability is verified.
