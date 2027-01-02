# Emblaze EV2

This profile covers the version-2 container with video alone or
alternating video and GSM audio. The original Emblaze player and a
video-only sample are in the [Emblaze archive](https://samples.ffmpeg.org/internets/emblaze/).
The older audio-only EA format is a separate file format.

## Header

The checked producer uses a fixed 44-byte header.

| Offset | Size | Meaning |
| ---: | ---: | --- |
| 0 | 28 | ASCII `GEO INTERACTIVE MEDIA GROUP` followed by `1A`. |
| 28 | 4 | Little-endian version value 2. |
| 32 | 1 | Audio presence. The player reads zero as absent and any nonzero byte as present. Use `00` or `01` for new files. |
| 33 | 1 | Whole number of frames per second. |
| 34 | 1 | Decimal fractional part of frames per second. |
| 35 | 1 | Preserve on a remux. The archived headers use `02`. The tested player also accepts zero. |
| 36 | 4 | Total video payload bytes, excluding all packet prefixes. |
| 40 | 4 | Total audio payload bytes, excluding all packet prefixes. Zero for video-only files. |

Write the two payload totals as 24-bit values in little-endian order
followed by zero, within the fields at offsets 36 and 40. The player
uses them to allocate buffers. Its fourth-byte multiplier is 4096
instead of the usual little-endian multiplier. No checked producer
file has a nonzero fourth byte in either total. A new compatible file
should keep each total at or below 16,777,215 bytes until higher totals
have native evidence.

A fraction byte of zero or 10–99 gives the same rate in the archived
player and the current demuxer. The player forms a decimal string from
the two unpadded integers, so byte `05` after whole value 12 gives
12.5 fps there. The current demuxer gives 12.05 fps. Keep the raw
bytes for a structural remux. A new common profile can represent
12.50 fps with `0C 32`. Wire zero rate is invalid in the current
reader. A fresh exact rate whose fractional hundredths are 01–09
needs an explicit playback compatibility choice.

## Packet stream

From byte 44, write four bytes of prefix followed by the declared
payload. In the verified profile use a u16 little-endian payload length,
a zero third byte, and a fourth byte of `80` for a video keyframe or
`00` otherwise. Packet lengths through 65,535 have the same decoding
in both readers. The current managed demuxer interprets the full low
31 bits as a little-endian length. The archived player instead assigns
the byte weights 1, 256, 4096 and 65,536, after clearing bit 7 of the
fourth byte. Larger packets need an explicit dialect selection and
additional samples. The native sample's largest packet is 7,165 bytes.

In a file with audio, start with video and alternate video and audio.
For video alone concatenate the video records. Preserve packet order
and individual payload boundaries in a remux. The archived player
builds its video seek table when it encounters a flagged video packet.
For the paired audio stream it records the starting audio byte offset
of the audio block following that keyframe. There is no separate index
in the checked profile. Ending on a complete packet needs no terminator.

The native audio decoder consumes ordinary 33-byte GSM 6.10 frames
of 160 samples each, at 8,000 Hz mono. For authored audio use complete
GSM frames in each packet. Set audio times from the cumulative GSM
sample count. At 25 fps, two GSM frames per video packet give exact
40 ms groups. At other rates, place whole frames to approximate the
video cadence without changing their duration. The current demuxer
returns audio timestamps as unknown and gives each video packet one
tick of the header's reciprocal time base.

## Native video payload

The archived player concatenates the video payloads before looking for
picture start codes. In `darpavid1.ev2`, packet zero begins with the
picture start code. For every other picture the first zero byte of
its prefix is the last byte of the preceding video packet. Keep this
ordering when remuxing original files. Inserting a new video-only
keyframe seek target should account for the original player's lookback
of one byte in the concatenated stream.

The native video payload is an Emblaze H.263 derivative. Its single-file
picture header starts with the 22-bit H.263 picture start code, then a
20-bit temporal value and five PTYPE flag bits. Three source-format
bits follow. The original sample uses source format 4, followed by
13-bit visible height then 13-bit visible width, both MSB first. The
applicable padded dimensions round each value up to a multiple of 16.
The sample is 219 × 146 visible and 224 × 160 padded. The following
picture type bit is zero on all eight marked keyframes and one on the
other 138. All temporal values in this file equal eight times the
picture ordinal. The managed demuxer currently leaves this geometry
unknown. Standard H.263 carries different picture header fields, so
a transport-compatible file with standard H.263 payloads does not
establish native video playback compatibility.

## Verification

- The [silent DARPA sample](https://samples.ffmpeg.org/internets/emblaze/www.glacierbay.com/darpavid1.ev2)
  has 146 video packets, eight keyframes, and 305,471 video payload
  bytes. It reserializes byte for byte. The original player and the
  managed demuxer recover the same video payload. All packet lengths,
  decoded ordinals and key flags agree with the wire values.
- Four fresh streams use eight generated QCIF H.263 packets, with and
  without silent GSM blocks. The actual archived player recovers all
  video and audio bytes and the expected seek entries. Its GSM decoder
  accepts all sixteen authored audio frames. The managed demuxer recovers the exact packet lengths, key flags, bytes and
  timestamps it exposes. FFmpeg reads all eight standard H.263 frames
  from the extracted payloads. These fixtures verify transport. The
  original picture parser verified all 146 DARPA headers, including
  the visible geometry, padded geometry, temporal values and type.
- Headers with `19 00`, `0C 32` and `0C 05` in the rate fields
  exercise common 25 and 12.50 fps and the distinct 12.05/12.5 fps
  reader behavior. Both zero and `02` are accepted in the reserved
  byte. Byte ranges from other [archived headers](https://samples.ffmpeg.org/internets/emblaze/)
  confirm the observed `02` and both audio presence values.

Writer registration, native encoding of the H.263 derivative, and
other producer revisions remain separate work. The original
format notes are in the [MultimediaWiki Emblaze article](https://wiki.multimedia.cx/index.php?title=Emblaze&oldid=15537).
