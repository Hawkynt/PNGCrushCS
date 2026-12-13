# Sony RAW in MXF: identification and refusal contract

Issue [#1561](https://github.com/Hawkynt/PNGCrushCS/issues/1561). This is an
identification-only specification, not a Sony RAW bitstream specification.

## Evidence and scope

Sony describes X-OCN as 16-bit compressed sensor data in OP1a MXF:
[format overview](https://pro.sony/ue_US/technology/recording-formats/technology-xocn).
Sony publishes [VENICE test clips](https://pro.sony/en_DK/cinematography/cinematography-tips/x-ocn-8k-downloads)
and [BURANO test clips](https://pro.sony/en_BE/cinematography/cinematography-tips/x-ocn-burano-8k-downloads).
Neither page supplies an entropy coding specification or a redistribution
grant for a fixture in this project.

The following factual coding UL prefixes come from
[MediaInfoLib, Mxf_EssenceCompression](https://github.com/MediaArea/MediaInfoLib/blob/master/Source/MediaInfo/Multiple/File_Mxf.cpp)
(BSD-2-Clause-style licence, rung 1). The registry version byte and final byte
are not tested, consistent with the source's lookup.

| Picture essence coding UL (hex, vv = version, xx = last byte) | Identification |
| --- | --- |
| 060e2b34.040101vv.0e060401.020605xx | Sony X-OCN ST |
| 060e2b34.040101vv.0e060401.020606xx | Sony X-OCN LT |
| 060e2b34.040101vv.0e060401.020607xx | Sony X-OCN XT |
| 060e2b34.040101vv.0e060401.020402xx | Sony RAW SQ |

The same source identifies essence container prefix
`060e2b34.040101vv.0e060d03.020201xx` as X-OCN. This only identifies the family;
it does not establish a quality level. For unknown quality identifiers do not
infer a profile from file size, camera model or the final UL byte.
[SwiftMediaMetadata](https://github.com/aagedal/SwiftMediaMetadata/blob/main/Sources/SwiftMediaMetadata/Video/MXFReader.swift)
also identifies Sony-private coding ULs but its quality inference differs;
the explicit MediaInfo mapping is used pending a camera-file comparison.

[Dec18 Studios' X-OCN tools](https://github.com/Dec18studios/fx5-xocn-tools)
(MIT, rung 1 for the container facts) identify Sony-private essence element
keys by the first ten bytes `060e2b34010201060e06`. Preserve these as opaque
KLV payloads using the existing track and packet machinery. The standalone
parser is incomplete at the entropy coder; the working path uses a proprietary
native SDK, not a managed independent implementation.

## Observable behaviour

- Given a video descriptor with a listed picture coding UL, when the MXF
  stream is described, then its codec identity names the corresponding quality
  (or Sony RAW SQ) and retains the original UL in the diagnostic identity.
- Given an X-OCN container UL without a known quality label, when its video
  stream is described, then identify the family without inventing a quality.
- Given a Sony-private essence KLV belonging to that track, when packets
  are read, then return its original bytes, not a fabricated decoded picture.
- Given a recognized Sony RAW stream, when decoder creation or MXF writer
  creation is attempted, then refuse with NotSupportedException naming the
  identity. No decoder or encoder is registered for this format.
- Given an opaque synthetic packet with any single byte changed, when it is
  demuxed and decoding is requested, then its bytes are still opaque and
  decoder creation is refused. No Sony entropy parser is called.
- Given an unrelated coding UL and no known Sony container UL, do not
  identify it as Sony RAW.

## Not supported

XT/ST/LT/LT+ (and other quality levels) pixel decode, 16-bit Bayer reconstruction,
F55RAW/F65RAW pixel decoding and distinction, Sony-specific metadata, writing,
viewer playback and conversion remain unsupported. Sony RAW SQ is not sufficient
to distinguish F55RAW from F65RAW. No verified LT+ coding UL is available.
No writer output or decoded frame is claimed, and no external oracle has been
executed. Synthetic tests validate identification and refusal only; the
vendor sample clips and a Sony RAW Viewer DPX/OpenEXR export with documented
settings are still needed to verify real-file interoperability.

The Sony RAW SDK is not included; no external dependency is added. No
implementation code is copied from the sources above.
