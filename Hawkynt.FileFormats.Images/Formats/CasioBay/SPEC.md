# Casio BAY / headerless Casio raw sensor dumps

Issue #607. A BAY file holds a native Bayer mosaic. The structured writer
packs photosite samples for any of the 21 supported layouts. Raster export
creates a synthetic mosaic in the layout whose active image size matches the
source. The native `.cam` container is a different format.

## Provenance

Rung 1: LibRaw's [size table and identification](https://github.com/LibRaw/LibRaw/blob/master/src/metadata/identify.cpp)
and [generic decoders](https://github.com/LibRaw/LibRaw/blob/master/src/decoders/generic.cpp)
(LGPL-2.1 or CDDL-1.0; use LGPL). The contemporaneous
[Casio raw format notes](https://www.inweb.ch/foto/rawformat.html) independently
name NOCOMP.BAY for QV-2000UX/3000EX/3500EX and BAY for QV-5700, with
matching lengths; they describe the QV-4000 and later Exilim dumps as RAW.
[2003 camera investigation](https://www.ixbt.com/digimage/casioraw.shtml)
corroborates the QV-3000/3500 and QV-5700 extension and byte counts.

The decoder recognizes the 21 Casio entries in LibRaw's headerless size table,
including the related packed Exilim layouts when supplied as BAY or identified
by content. It does not claim the shared .raw extension (other cameras use it).
Not all 21 are independently documented as having been named BAY.

## Binary layout

There is no header, metadata, checksum or compression. Exact buffer length
selects a known model, raw geometry, crop margins, CFA filter, packing flags
and nominal white point. See the table in the implementation, transcribed from
LibRaw. No user-supplied dimensions or arbitrary strides are inferred.

- Eight-bit: one unsigned sample per byte.
- Ten- and twelve-bit: rows carry MSB-first samples and padding to the
  even-byte stride prescribed by LibRaw. In an EX-ZR100 row the bytes inside
  each three-byte word are reversed before extracting 12-bit samples, and the
  adjacent samples are exchanged. The stored row boundaries are retained.
- QV-4000: 16-bit big-endian words with six low bits outside the 10-bit mosaic.
- Writing an unpacked original retains the unused word bits and the part of
  each packed row after its last sample. Fresh mosaics use zero in those bits.
- Raster export applies the inverse sRGB transfer curve, samples each pixel
  at the color of its CFA site and scales to the model's nominal white point.
  The masked margins of a synthesized image are zero. Size matching uses
  the active rectangle and accepts only known camera sizes.
- The raw sensor contains the entire stored mosaic (including masked margins);
  the developed RGB24 picture uses the table's active rectangle and the shared
  SensorRenderer. The CFA pattern is relative to the stored mosaic; crop parity
  must not change its phase. No fabricated white balance or colour matrix.
- The read-info operation uses the exact input length and reports the active
  developed size, RGB24 depth, Bayer origin and packing. Since the format has
  no header, a short header alone cannot identify or describe a file.

## Observable behaviour

- Given a buffer at a supported Casio size, when decoded, then the model,
  stored dimensions, sample values, CFA pattern, active crop and precision
  match the size row and LibRaw's unpacked mosaic.
- Given a filled packed row, when the next row is decoded, then any end-of-row
  padding is discarded and the next row begins at its prescribed byte offset.
- Given a known-size buffer, when info is requested, then no pixel allocation
  is necessary and its developed dimensions agree with full conversion.
- Given an unknown, truncated or oversized length or a JPEG/PNG/BMP signature,
  when read as BAY, then the reader refuses the input before allocating samples.
- Given a supported capture, when read through the registry and converted
  to PNG, then its developed pixels and active dimensions survive conversion.
- Given any supported original layout, when decoded and written, then the
  complete bytes match, including any unused bits. Editing a photosite changes
  just its bits.
- Given an RGB input at a known active size, when encoded through the registry,
  then the byte count, stored dimensions, CFA phase and precision match its
  native layout. Unsupported image sizes and out-of-range mosaic samples are
  rejected.

Size-only recognition is necessarily heuristic: an unrelated file of exactly
the same length may look like a Casio dump, and a damaged sample byte cannot
be detected. Recognized foreign image signatures take precedence during
registry detection. `FromSensorBytes` uses the size table even if the opening
samples coincide with a foreign signature. There is no
meaningful one-pixel geometry, multiple frames or metadata round trip.

Conformance checks compare the complete sample planes from authored full-size
fixtures against `unprocessed_raw -T` when LibRaw is installed. LibRaw 0.22.3
also recovered all stored samples from registry output in all 21 layouts. The
RGB input was a gradient at each model's active size. Channel values were
`(13x + 17y + 71) mod 256`, `(3x + 11y + 37) mod 256` and
`(5x + 23y + 11) mod 256` in red, green and blue order. No real BAY corpus has
been located; authentic camera output and the extension of every later model
remain unverified.
