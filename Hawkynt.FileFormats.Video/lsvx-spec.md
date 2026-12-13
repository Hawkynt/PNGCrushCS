# Vianet Lightning Strike (LSVX / LSVM): documented subset

Issue [#1498](https://github.com/Hawkynt/PNGCrushCS/issues/1498).

## Evidence and scope

The published reverse-engineering description by Kostya (2022-11-29) and the
MultimediaWiki entry identify a proprietary packet envelope around an H.263
family picture stream, with a separate wavelet intra-picture mode. This is
not simply H.263 with a different FourCC.

- [Kostya, Looking again at LSVX](https://codecs.multimedia.cx/2022/11/looking-again-at-lsvx/)
- [MultimediaWiki, Lightning Strike Video Codec](https://wiki.multimedia.cx/index.php/Lightning_Strike_Video_Codec)
- [ITU-T H.263](https://www.itu.int/rec/T-REC-H.263)
- [MPlayer codec declarations](https://fossies.org/linux/MPlayer/etc/codecs.conf)
- [Sample and vendor decoder archive](https://samples.ffmpeg.org/V-codecs/LSV/)

No reusable source implementation was identified (rung 1). The proprietary
lsvxdec.dll is the rung-2 oracle, not redistributable implementation code.
Its output could not be captured here. The documented subset below is an
independent implementation from rung-4 descriptions and the existing
normative H.263 implementation (rung 3). No external code is incorporated.

AVI/ASF carry the literal FourCC and BITMAPINFOHEADER through the existing
container readers. MOV carries the sample entry's literal FourCC. No
container-specific packet transformation is warranted by the available
evidence. The meaning of proprietary extradata is not established.

## Packet envelope

Offsets are in bytes from the packet start.

| Offset | Meaning |
| --- | --- |
| 0 | Prefix byte; 0x78 together with type 0x01 indicates an extended envelope |
| 1 | Packet type: 0x01, 0x08, 0x09 picture; 0x05 skipped picture |
| 2–4 | Unspecified for ordinary envelopes |
| 2 (extended only) | Starting scanline |
| 3 (extended only) | Fill colour |
| 5–12 (extended only) | Eight-byte version field |
| 5 or 13 | Start of the H.263-family picture |

For a picture packet, require a complete envelope and a byte-aligned H.263
picture start code. For extended envelopes, refuse nonzero starting scanlines
until the fill and reference reconstruction rules are established. Treat the
eight version bytes as opaque. An empty packet supplies no picture and does
not alter the reference. Type 0x05 with only the ordinary envelope repeats
the last reconstructed picture; without a reference it is invalid. Reject
unknown packet types and truncated headers. Reject extra data in skip
packets rather than silently treating it as a valid repeat.

## Picture reconstruction

Use the repository's existing H.263 header, macroblock and colour-conversion
implementation for the conventional I/P-picture syntax it already supports.
The output is RGB24 in the repository's pixel order, not a claim that the
vendor's BGR24 conversion is bit-exact. Require a decoded intra picture
before prediction. A new conventional intra picture resets the reference;
a predicted picture must retain its reference geometry. Refuse H.263+
picture code 7 (the proprietary wavelet mode), bidirectional pictures, and
any optional syntax the existing H.263 parser refuses. Invalidate the
reference after a malformed/unsupported nonempty packet so a later delta
cannot silently reconstruct from a stale picture.

The published wavelet description identifies a four-level decomposition
and a binary entropy coder with context-dependent probabilities, but does
not establish all the details needed for bit-exact reconstruction here.
In particular, the normal high-frequency band context selection and initial
model state values, quantiser interpretation and exact inverse transform
are not fully specified. The probability and transition tables alone are
insufficient to reconstruct a picture. The described H.263++ syntax and
possible motion-vector modifications are also not established as equivalent
to the shared decoder's syntax by a real-file comparison.
Motion-vector differences from H.263, scanline fill semantics, private
configuration, vendor RGB rounding, LSVC, and other vendor-specific modes
are not verified. Do not write an encoder or claim a verified decoder until
vendor-oracle comparisons establish the actual bitstream behavior.

## Observable behavior

- Given an LSVX or LSVM video stream, when its codec is selected, then both
  tags are recognized case-insensitively; unrelated tags and audio are not.
- Given a synthetic conventional H.263 I-picture in a five-byte or
  thirteen-byte envelope, when decoded, then its pixels equal the existing
  H.263 decoder's result.
- Given a decoded intra picture followed by a conventional skipped-macroblock
  P-picture and then a type-0x05 packet, when decoded, then both reproduce
  the reference picture. A new decoder cannot decode the delta or repeat.
- Given an unknown type, incomplete envelope, absent picture start code,
  extended nonzero start line or wavelet picture code, when decoded, then
  the decoder refuses it rather than inventing pixels.
- Given a failure followed by a delta or repeat, when decoded, then no stale
  reference is used; an independent intra picture can establish a new one.

- Given a synthetic AVI, ASF or QuickTime movie carrying either literal
  FourCC and conventional pictures, when demuxed and passed through the
  generated registry, then the stream retains its tag and geometry, its
  payload bytes are unchanged, and decoding returns the original picture
  followed by its repeat. An unclaimed FourCC remains unclaimed.

Synthetic tests establish this limited contract only. They are not vendor
conformance vectors. The three archive films and lsvxdec.dll still need to
be obtained, decoded in an independent VfW harness, and compared frame by
frame before enabling claims beyond this subset.
