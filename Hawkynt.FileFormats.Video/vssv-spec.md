# VSS Codec Light (VSSV): evidence and transport specification

Tracking: [#1503](https://github.com/Hawkynt/PNGCrushCS/issues/1503).

## Evidence and sourcing

VSS Codec Light uses the FourCC `VSSV`. MultimediaWiki identifies the tag but
does not describe the coded frame syntax. MPlayer's codec status table identifies
the vendor's VfW decoder as `vsslight.dll` with BGR24 output. The public sample
archive contains these two AVI files; the checksums below are the archive's
published MD5 values, not measurements made by this package.

| Sample | Published MD5 |
| --- | --- |
| [strv4-vss-150.avi](https://samples.ffmpeg.org/V-codecs/VSSV/strv4-vss-150.avi) | `88fdd07c1115418225708d74f05cba10` |
| [strv4-vss-300.avi](https://samples.ffmpeg.org/V-codecs/VSSV/strv4-vss-300.avi) | `97a11a08e9700407a5ed50ad8268831f` |

Sources:

- [MultimediaWiki: VSS Codec Light](https://wiki.multimedia.cx/index.php/VSS_Codec_Light)
- [MPlayer codec status table](https://www.mplayerhq.hu/DOCS/codecs-status.html)
- [Vendor binary archive](https://samples.ffmpeg.org/drivers32/newcodecpack/)
- [Sample directory](https://samples.ffmpeg.org/V-codecs/VSSV/)
- [Published checksums](https://samples.ffmpeg.org/V-codecs/VSSV/md5sum)

No licence-compatible decoder or encoder was located (sourcing rung 1).
Rung 2 identifies a proprietary binary oracle, not reusable LGPL source.
Its behaviour has not been measured here; no DLL or external implementation
code is distributed with the package. Rung 4 supplies identification but
not a bitstream specification. No frame header, entropy coder, prediction,
transform, bit depth, private-data structure or encoder mode is inferred
from the codec's name, BGR24 output or related VSS codecs.

## Supported contract: opaque AVI transport

The existing AVI reader and writer already implement this container contract.
No VSSV-specific decoder registration or special-case packet processing is needed.

- Given an AVI video stream with `biCompression = VSSV`, when demuxed,
  then its FourCC, dimensions, declared bitmap depth and complete `strf`
  (BITMAPINFOHEADER plus any trailing private bytes) are returned without
  interpreting the coded payload.
- Given this stream descriptor and nonempty coded packets with explicit
  keyframe flags, when muxed to AVI and demuxed again, then the FourCC,
  format bytes, packet order, payload bytes and indexed flags are preserved.
  Odd-length chunks retain their actual payload lengths, not RIFF padding.
- Given a VSSV stream, when decoding or encoding is requested, then
  the registry must report the capability as unavailable and refuse by name.
  Opaque transport is not pixel decoding or encoding.

Tests use synthetic AVI framing and deliberately arbitrary payload bytes.
They are not VSSV bitstreams, and the tests make no claim that a vendor
decoder could render them.

## Unresolved codec contract

Before registering a managed decoder, acquire the vendor DLL and both
samples, check the published sample hashes, and run a 32-bit VfW
`ICDecompress` harness under Wine or Windows. Negotiate the BGR24
output format and record dimensions, stride, orientation, packet sequence,
keyframe flags and frame hashes after normalization. Record the DLL's hash,
version, harness configuration and any errors. Repeat decoding from
indexed keyframes and with empty/truncated packets; vary dimensions and
input/output formats where the binary permits. Derive a clean-room
bitstream specification and independently implement it from that material.

For encoding, determine legal bitstream syntax and modes and require the
same independent decoder to accept the generated packets. Self-roundtrip
alone is insufficient. Verify any MOV or other container mapping with
actual evidence rather than assuming that a FourCC implies support.
Viewer playback, conversion, encoder interoperability and malformed
codec packet behaviour remain unverified. Keep #1503 in the missing
formats ledger until those requirements are satisfied.
