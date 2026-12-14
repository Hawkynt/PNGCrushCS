# Toponoky (LCKK) — evidence and container contract

Scope: [#1547](https://github.com/Hawkynt/PNGCrushCS/issues/1547).

## Established identity

- FourCC: case-sensitive byte sequence `LCKK` as listed by MultimediaWiki.
- Author: Dmitriy Kovalev, VideoSoft.org. The vendor distributes a VfW installer.
- The vendor's 1.0 Beta changelog lists RGB32 input and lossless plus lossy
  high/medium/low quality settings. RGB32 input does not establish decoded
  pixel layout, alpha semantics, or the compressed frame structure.
- No licence-compatible implementation or normative bitstream description was
  located. The downloadable binary is an oracle candidate, not reusable source;
  its redistribution and source-reuse rights have not been established.

Sources:

- [MultimediaWiki identity and binary link](https://wiki.multimedia.cx/index.php/Toponoky)
- [Vendor download page](https://videosoft.org/codecs/toponoky/)
- [Vendor changelog](https://github.com/dmitriykovalev/videosoft.org/blob/ed45d13a57791aea32d86dbea9c261ad7226e836/codecs/toponoky/changelog/index.md)
- [Independent investigation (2015)](https://codecs.multimedia.cx/2015/03/some-notes-on-lossless-video-codecs/)
- [Vendor's lecture listing (no linked codec lecture notes)](https://github.com/dmitriykovalev/nsu.videosoft.org/blob/247e04c63a7e679be40b2d482765c1e6bce57cdc/2008-2009/index.md)

## Observable container behaviour

- Given an AVI video stream whose BITMAPINFOHEADER compression and stream
  handler are LCKK, when the AVI reader opens it, then the stream retains
  the FourCC, dimensions, declared depth and complete opaque stream-format
  bytes; packet contents are returned unchanged in order.
- Given an ISO base media visual sample entry named LCKK, when the reader
  opens that constructed container, then the tag, complete sample entry,
  packet payloads and container sync flags are preserved. This establishes
  generic sample-entry handling only; it is not evidence that the vendor
  shipped a QuickTime codec or produced such files.
- Given a packet carrying this code with no registered codec, when pixels
  are requested, then the existing registry refuses decoding by name.
  Encoding must not be advertised without a documented, interoperable
  bitstream. Opaque container packets are not decoded images.

## Unknown and intentionally not implemented

Frame headers, prediction, entropy coding, compression modes, key/delta
semantics, repeat frames, private-data structure, output pixel layouts,
legal dimensions, and malformed compressed-frame handling are not known.
Do not infer them from FastCodec or from the container header, and do not
write a synthetic compression format under LCKK. No codec is registered and
the missing-format inventory must retain the entry.

## Evidence required for completion

1. Obtain the vendor installer from its published source; record version and
   SHA-256. Run it in an isolated compatible Windows/Wine environment.
2. Generate AVI samples from known RGB32 patterns (constant colours, ramps,
   single-pixel changes, repeated frames, odd and large dimensions) for each
   accepted compression mode; retain the stream headers and packets.
3. Capture vendor-decoded BGR24 and any other accepted output layouts.
   Record rejected dimensions, depths, truncated packets and seek behaviour.
4. Derive a bitstream specification from the binary and captured data,
   independently implement it in managed code, and compare against those
   outputs. Verify encoded packets with the vendor decoder before claiming
   encoder interoperability.

The synthetic container tests are not vendor samples, do not exercise a
compressed frame, and are not an oracle comparison. Viewer playback, saving,
and conversion remain unverified and unsupported for this codec.
