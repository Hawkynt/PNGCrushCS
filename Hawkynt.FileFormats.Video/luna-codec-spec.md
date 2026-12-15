# Luna Lossless Video Codec (LR1A, LY1A) — evidence and specification

Tracking: [#1543](https://github.com/Hawkynt/PNGCrushCS/issues/1543).
Status: container-level contract only; frame decoding and encoding remain unimplemented.

## Sources and provenance

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Luna_Lossless_Video_Codec) identifies the two FourCCs and links the original Japanese homepage. It does not describe any packet fields.
- [Vector software listing](https://www.vector.co.jp/soft/winnt/art/se348635.html) identifies the author (依井誠), Windows XP/VfW, and freeware distribution.
- [Vector download listing](https://www.vector.co.jp/soft/dl/winnt/art/se348635.html) identifies release 1.02, archive `luna102.zip`, 68,405 bytes, dated 2009-03-16. [Download landing page](https://www.vector.co.jp/download/file/winnt/art/fh474363.html).
- [Kostya's lossless codec survey](https://codecs.multimedia.cx/2015/03/some-notes-on-lossless-video-codecs/) describes range coding and tentatively suggests simple spatial prediction. It gives neither the range model nor a frame syntax.

Sourcing rung 2 is the next viable path: the binary is a behavioral oracle, not licensed source code. No compatible source implementation or normative bitstream specification was located. Freeware distribution does not establish an LGPL-compatible source license. No external implementation code or binary is included. The archive listing was located, but the archive itself was not obtained or executed; its integrity and supported modes are not established.

## Observable container contract

These requirements concern opaque packets, not valid Luna pictures. The existing generic container implementation is the intended domain boundary.

- Given an AVI video stream with either exact FourCC, when demuxed, then the stream retains its tag, handler, dimensions, declared depth and complete BITMAPINFOHEADER bytes (including any opaque extension); packet bytes are not interpreted.
- Given such an AVI stream, when remuxed into AVI or the existing Matroska VfW mapping, then the tag, bitmap header and packet bytes survive. The Matroska mapping is the generic V_MS/VFW/FOURCC wrapper, not a native Luna CodecID.
- Given an ISO base media visual sample entry carrying either tag, when demuxed and remuxed with the complete original entry, then its tag and packet bytes survive. This only tests the generic container path; actual Luna QuickTime support and configuration requirements are not established by the sources above.
- Do not synthesize codec configuration, label synthetic payloads as Luna frames, or advertise a decoder or encoder until actual frame semantics are recovered.

## Unknown frame contract

The frame prefix, component order and bit depths, subsampling, prediction and entropy model, model initialization and reset, key/delta semantics, padding, private data interpretation, and malformed-packet behavior are unknown. Neither a generic range coder nor an RGB/YUV guess establishes compatibility. Writing is unsupported for the same reason. There are no independent pixel vectors available from this investigation.

## Required oracle measurements before frame implementation

1. Obtain the vendor archive from the distribution source, record its SHA-256, inspect license and installation metadata, and run in an isolated Windows/VfW environment or Wine. Enumerate the actual registered handlers and negotiated input/output formats.
2. Generate clips for each accepted tag and native pixel format using deterministic flat colors, channel ramps, single changed pixels, alternating patterns, noise and repeated frames. Probe odd, minimum and large dimensions; record exact headers, packet bytes, flags and decoded native pixels.
3. Independently document the complete syntax and state transitions, then write decoder tests against captured packets and expected pixels. Exercise truncated and malformed inputs with explicit bounds.
4. Implement a managed decoder and encoder from the derived specification; compare every decoded frame and have the vendor read the new writer's output. Only then register codec support and update the generated support documentation and missing-format inventory.

No vendor execution, real-sample validation, encoder interoperability or Viewer validation is claimed by this document.
