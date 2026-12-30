# Ingenient raw MJPEG (.cgi)

## Wire format

A recording is a sequence of 48-byte little-endian headers followed by JPEG payloads.

| Offset | Bytes | Meaning |
| --- | --- | --- |
| 0 | 4 | ASCII MJPG |
| 4 | 4 | Unsigned payload length, excluding header |
| 8 | 2 | Width |
| 10 | 2 | Height |
| 12 | 4 | Observed zero; interpretation unknown |
| 16 | 4 | Secondary size, possibly padded; interpretation unknown |
| 20 | 2 | Unknown |
| 22 | 2 | Possible bitrate |
| 24 | 2 | Possible target bitrate |
| 26 | 19 | Camera wall-clock text (YYYY-MM-DD HH:MM:SS), no zone or subsecond precision |
| 45 | 3 | Observed zero |

JPEG SOI follows at offset 48. The length at offset 4 governs packet framing. The secondary size is not used. All 48 header bytes are retained as packet-local container data; no guessed meaning is assigned to unknown fields. The optional camera APP2 marker is part of the JPEG, not the container.

## Observable behaviour

- Given a header with MJPG and SOI at the documented offsets, when probed, then identify Ingenient; an arbitrary renamed .cgi is not a signature match.
- Given consecutive complete JPEG records, when opened, then declare one MJPG video stream with the first header's dimensions and lazily return each original payload and header in storage order, with every frame independently decodable.
- Given no reliable subsecond clock or frame rate, when reporting packet timing, then use FFmpeg's raw-video default of 25 frames/s and time base 1/1200000 (48000 ticks per frame). This is a playback convention, not a measured camera rate. Keep wall-clock bytes unchanged and expose a valid camera timestamp as an unspecified-kind DateTime through GetCaptureTime; invalid or missing clock text returns null. Do not invent a time zone or absolute creation instant.
- Given damaged framing or an incomplete JPEG, when walking, then skip invalid records and scan for the next plausible header with a complete JPEG. Never allocate using an unchecked length. Payload corruption that leaves JPEG framing valid is not detectable reliably; this format has no checksum. Reject a missing opening signature, but do not require a complete opening payload.
- Given an unknown stream index, return no packets. No audio, subtitle, global duration or persisted index is defined. A caller may seek via the key-frame packet walk.
## Evidence

Rung 1: [FFmpeg ingenientdec.c](https://ffmpeg.org/doxygen/trunk/ingenientdec_8c_source.html), copyright 2005 Alex Beregszaszi, LGPL-2.1-or-later; [raw video defaults](https://ffmpeg.org/doxygen/trunk/libavformat_2rawdec_8c_source.html). Original [camera format notes](https://multimedia.cx/ingenient.txt) document the header and Sony SNC-M1 origin. No camera recording or vendor writer specification was located; constructed JPEG records and an FFmpeg comparison cover the known layout.


## Writing JPEG frame records

For new frames, write the 48-byte header and a complete JPEG, with no
padding between records. Store the exact JPEG byte length at offset 4.
Use the JPEG's visible width and height in the header. The optional clock
is an unspecified local wall time, stored in the 19-byte format above.
A zero-filled clock denotes absence in this profile. Use zero bytes for
unprovided optional header values. For remuxing retain the original
clock and unparsed header words, and update the payload length and
geometry when replacing a picture. Preserve the JPEG's own markers as
part of the JPEG. Native authoring of auxiliary size and rate fields
requires camera evidence.

Using FFmpeg 9.1, encode three JPEGs from
`testsrc2=size=32x24:rate=25` with `-threads 1 -c:v mjpeg -f mjpeg`.
Wrap the payloads with width 32, height 24, and values `0`, the second
JPEG's exact length, and `4096` in the secondary length field. Set
words at offsets 22 and 24 to `0x1234` and `0x5678`. Use clocks
`2024-02-29 12:34:56`, `2024-02-29 12:34:57` and 19 zero bytes.
The 2,670-byte sequence has SHA-256
`d6d55515e6f927d34b91430f3ae1053aab44d6616edb4235eb48e36deedd532d`.
FFmpeg returns three packets with exactly the original JPEG payload
hashes. The decoded pictures equal decoding those JPEGs directly.

Given the three records above, when demuxed by FFmpeg, then the coded
payloads and picture order match the input independent of the secondary
size. Given original frame-local bytes, when remuxed, then the writer
retains them. The original recorder's rules for deriving side fields
and native replay acceptance remain unverified.
