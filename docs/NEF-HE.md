# Nikon NEF High Efficiency (HE / HE*) — sensor decoding

NEF is a TIFF container; HE and HE* are two lossy quality selections of the same
intoPIX TicoRAW (JPEG XS-derived) sensor codec. They are not Nikon's earlier
Huffman-coded NEF. Both are read through the existing CameraRaw registration
and `CameraRawReader.ReadSensor`; no separate .nef registration or extension
heuristic is introduced.

## Behaviour and limits

- Given a Nikon TIFF with a 14-bit CFA strip beginning FF 10 FF 50 (SOC/CAP),
  when it is opened, identify it as CameraRaw, decode the TicoRAW codestream,
  and develop the recovered sensor, not the JPEG preview. Do not select the
  codec from a TIFF compression number alone.
- Given a supported intoPIX Bayer stream, parse big-endian marker segments
  (CAP, PIH, CDT, WGT, optional COM, SLH and EOC), packet lengths and precinct
  band flags. Decode the four-coefficient GCLI groups and eight-group
  significance sets, bounded unary prediction, separate or inline signs,
  deadzone or uniform inverse quantisation, inverse integer 5/3 wavelet and
  inverse Bayer colour lifting. Undo the nonlinear gamma mapping where stated.
  The two quality selections differ by quantisation, not container identity.
- The Bayer profile has four full-resolution half-width components, one
  undecomposed component (green difference), and one vertical decomposition
  of the other components. The primary target is the intoPIX VCGH and VGCH
  progression. Other profiles and modes, including interframe, subsampling
  and unimplemented progression orders, must be refused explicitly, not
  interpreted as equivalent.
- Given an incomplete marker, packet, strip or impossible geometry, sensor
  decoding must throw InvalidDataException; valid but unsupported profiles
  must throw NotSupportedException naming Nikon HE. No unbounded allocations.
- Given the headers up to the strip's codec header, header-only info reports
  the same developed geometry and codec name as decoding. TIFF CFA and
  calibration fields, when present, are retained in CameraRawSensor.
- Given JPEG/PNG/BMP bytes regardless of filename, the Nikon HE path does
  not claim them; other NEF paths remain unchanged.
- Writing HE / HE* is expressly out of scope (issue #600: “Not writable”).
  The generic CameraRaw writer produces a TIFF RGB wrapper, never TicoRAW.

## Provenance and conformance

Sourcing rung 1: LibRaw's November 2026 snapshot (202611), Nikon HE/HE*
decoder, [nikonhe.cpp](https://github.com/LibRaw/LibRaw/blob/master/src/decoders/nikonhe.cpp)
(blob 625c3453c04b449da4b1b40db4932999514ab639); copyright 2024 Alexey
Danilchenko and 2024–2026 Alex Tutubalin, LibRaw LLC; LGPL-2.1 option,
converted into managed code under this repository's LGPL-3.0-or-later.
[Release notes](https://www.libraw.org/news/libraw-202611-snapshot),
[intoPIX](https://www.intopix.com/tico-raw), [JPEG XS](https://jpeg.org/jpegxs/).
The proprietary Bayer extension is not interchangeable with standard JPEG XS.

Synthetic precinct streams must cover entropy, sign and quantisation paths
and marker/length refusals. Independent conformance is the unprocessed CFA
from LibRaw snapshot 202611 or later, not the embedded JPEG; use the existing
LibRawOracle on the HE/HE* Nikon Z 8 and Z 9 files from
[raw.pixls.us](https://raw.pixls.us/). Real-file and viewer results may not be
asserted until those comparisons run.
