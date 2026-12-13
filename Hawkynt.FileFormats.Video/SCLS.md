# MSU Screen Capture Lossless Codec (SCLS)

## Evidence and scope

The [vendor's release history](https://videoprocessing.ai/codecs/screen-capture-lossless-codec.html)
documents versions 1.0 (March 2006), 1.1 (April 2006) and 1.2 (February 2007).
Version 1.1 adds forced keyframes and explicitly names RGB24 and RGB32;
version 1.2 adds 16-bit video. The vendor requires an even picture width.
These are input capabilities, not a description of coded pixel layout or alpha preservation.
The [MultimediaWiki entry](https://wiki.multimedia.cx/index.php/Screen_Capture_Lossless_Codec)
identifies FourCC `SCLS` but does not describe the bitstream.
The [sample archive](https://samples.ffmpeg.org/V-codecs/SCLS/) lists
`somewins.avi` (approximately 150 KB). The vendor describes the corresponding
640×480, 214-frame screen recording. Neither listing establishes its decoded bytes.

Sourcing: rung 2 of AGENTS.md is the prospective path. No compatible source was
located; the vendor distributes a proprietary binary, free for non-commercial
use. No implementation code or binary is redistributed. The vendor's page is
rung 3 evidence for the constraints above, not for compression syntax.
SCLS is not the MSU Lossless Video Codec or its successor ScreenPressor.

## Transport contract

AVI stores the FourCC in the video stream's BITMAPINFOHEADER compression field.
The existing generic AVI reader and writer must retain the tag, declared
dimensions, bit count, opaque stream-format bytes and packet bytes. Index
keyframe flags are container metadata, not proof of the payload's coding.
No codec-specific AVI parser is required for this transport operation.

- Given an AVI stream tagged SCLS with a declared depth of 16, 24 or 32,
  when its packets are muxed and demuxed, then its identity, stream-format
  bytes, packet payloads and index keyframe flags survive.
- Given an SCLS AVI with opaque packets, when pixels are requested, then
  the registry must refuse the unsupported codec by FourCC, not treat the
  payload as raw RGB or substitute another screen codec.

Constructed transport fixtures are deliberately not valid SCLS pictures.
These behaviours do not establish that the vendor decoder accepts the
constructed data. No MOV sample entry or other container mapping is claimed
without evidence of such a mapping.

## Blocked codec specification

Frame headers, key/delta syntax, prediction, entropy coding, colour transforms,
16-bit packing, alpha handling, codec-private extensions, reset and dropped-frame
semantics, and malformed-packet behaviour remain unknown. Decode and encode
are not implemented; no encoder is registered and no oracle verification is
claimed. Viewer playback, saving and conversion therefore remain unsupported.

To complete the specification, obtain a licensed vendor VfW binary and capture
its BGR24 output for every frame of the published AVI. Generate controlled
keyframe and delta sequences (including repeated frames, colour ramps,
single-pixel changes, minimum even widths, odd heights and large images) at
each documented depth/version. Recover the packet grammar and test malformed
inputs with the oracle before implementing a managed decoder and writer.
Record independent expected pixels and packet provenance, then verify the
writer against the vendor decoder. The proprietary binary must not become a
package dependency. Until this evidence is available, issue #1526 remains open.
