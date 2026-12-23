# Casio BAY / headerless Casio raw sensor dumps

Issue #607. This is a read-only format: a raw Bayer capture is not an RGB
picture and creating a purported camera capture from arbitrary pixels is outside
the issue's explicit scope. The native `.cam` container is a different format.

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
- QV-4000: 16-bit big-endian words, six low bits discarded, leaving 10 bits.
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
- Given an arbitrary RGB image, when a writer is requested, then BAY is absent
  from the supported writer list.

Size-only recognition is necessarily heuristic: an unrelated file of exactly
the same length may look like a Casio dump, and a damaged sample byte cannot
be detected. Recognized foreign image signatures take precedence. There is no
meaningful one-pixel geometry, multiple frames or metadata round trip.

Synthetic full-size fixtures with nonzero sample patterns will be compared
against `unprocessed_raw -T` when LibRaw is installed. No real BAY corpus has
been located; authentic camera output and the extension of every later model
remain unverified. No writer oracle is claimed.
