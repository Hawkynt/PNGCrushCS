# Emblaze EV2

Source: [MultimediaWiki Emblaze](https://wiki.multimedia.cx/index.php?title=Emblaze&oldid=15537).
Historical files and original Java playback binaries are archived at
https://samples.ffmpeg.org/internets/emblaze/. No compatible demuxer source or
normative specification was located. This specification describes the documented
subset, not the older audio-only EA format.

## Header and packets

All multibyte integers are little-endian.

| Offset | Size | Meaning |
| ---: | ---: | --- |
| 0 | 28 | ASCII GEO INTERACTIVE MEDIA GROUP followed by 0x1A |
| 28 | 4 | EV2 version marker, 2 |
| 32 | 1 | Audio present (zero means absent, nonzero means present) |
| 33 | 1 | Frames per second, whole part |
| 34 | 1 | Frames per second, hundredths (0–99) |
| 35 | 1 | Unknown/reserved; retained without interpreting |
| 36 | 4 | Declared video buffer size |
| 40 | 4 | Declared audio buffer size |

Frame rate is exactly (100 * whole + hundredths)/100; zero or an out-of-range
fraction is invalid. The two buffer sizes are retained as declarations, not
allocation requests or packet boundaries; their precise semantics are not verified.

Starting at offset 44, each packet has a four-byte unsigned length word and
that many payload bytes; bit 31 is the key-frame flag, not part of the size.
Video-only files contain video packets; audio-present files alternate video and
audio, starting with video. Payloads are returned verbatim as H.263 and GSM 6.10,
respectively. Video timestamps are derived from packet ordinal in a time base
reciprocal to the declared rate. Audio timestamps and duration remain unknown
because the number of GSM samples per container buffer is not documented.
Geometry is not stated by the container. For stream descriptions and conversion,
read the first H.263 picture header using the existing codec header parser where
possible; leave geometry unknown if the header is absent or not understood.
Do not decode pictures or reject opaque payloads to obtain geometry.
No explicit index or metadata blocks are described.

## Observable behaviour

- Given a valid signature and version, when probed, the registry selects Emblaze.
  A damaged signature does not match.
- Given a 12.50 fps header and video-only packets, demux exposes H.263 at 1250/100
  fps, preserves bytes and the key flag, and assigns successive video ticks.
- Given an audio-present header, demux exposes a second GSM stream and preserves
  alternating packet order and stream filtering, without claiming audio decoding.
- Given a truncated header, unsupported version, malformed rate, short packet
  prefix or payload exceeding remaining bytes, reading refuses the file (packet
  truncation is detected lazily). EOF at a packet boundary is accepted; no
  packet count is declared, so a missing final complete packet is undetectable.
- Given a request to save EV2, the registry offers no writer: issue #1436
  explicitly designates this historical format read-only. There is no mux oracle.

Real-file packet layout, reserved values, buffer declarations, GSM packing and
frame-exact H.263 comparison with FFmpeg remain unverified until the archived
binary samples can be obtained. Constructed tests exercise the documented layout.
