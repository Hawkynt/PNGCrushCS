# Vivo Active (`.viv`)

Streaming format of Vivo Software's VivoActive (1996-1998): text header records, then small typed
records carrying H.263-family video and G.723.1 or Siren sound. Demuxed by `VivoContainer`, muxed by
`VivoWriter`.

## Sources

- FFmpeg `libavformat/vivo.c` (Daniel Verkamp, LGPL-2.1-or-later) — **rung 1**, converted. It is the
  only open demuxer; the reader follows it exactly, including its packet-joining rule, so packet
  boundaries match FFmpeg's.
- FFmpeg `libavutil/rational.c` `av_reduce`/`av_d2q` (LGPL-2.1-or-later) — rung 1, converted, so a
  header that states only `FPS:` gets FFmpeg's time base.
- MultimediaWiki [Vivo](https://wiki.multimedia.cx/index.php/Vivo) — rung 4, agrees on the record header.
- NihAV `nihav-vivo` (AGPL-3.0) — rung 2; not used for code. It holds the only Vivo/2 video decoder.

## Layout

Every record: optional `0x82` byte (a length follows even for a fixed-length type), one byte with
type in the high nibble and a sequence number in the low nibble, an optional length, the payload.
A length is one byte of seven bits, or two when the first byte's high bit is set (14 bits, at most
16383); a third continuation is refused.

| Type | Payload | Length |
| --- | --- | --- |
| 0 | header text | stated |
| 1 | video | 128 |
| 2 | video | stated |
| 3 | sound | 40 |
| 4 | sound | 24 |
| 5-15 | — | refused (`InvalidDataException`) |

The header is every leading type-0 record with sequence number 0. Its text is CRLF-terminated
`Key:Value` lines (a NUL ends a record early, records over 1024 bytes are skipped). Keys read:
`Version` (`Vivo/<major>.`, required form), `FPS`, `TimeUnitNumerator` (divided by 1000) and
`TimeUnitDenominator` (picture duration = numerator/denominator, overriding `FPS`), `Width`, `Height`,
`SamplingFrequency` (default 8000), `Duration` (ms), `Length`, `NominalBitrate`. Integers are read the
way C's `strtol` reads them and must consume the whole value; all other lines are kept as text
metadata (a repeated key keeps its last value), so `Title`, `Author`, `Copyright`, `Producer`,
`Buffer`, `RecordType` etc. appear as FFmpeg's tags do. Without a usable rate the time base is 1/25.

Signature (FFmpeg's `vivo_probe`): first record type 0 / sequence 0, length 21..1024 in one or two
bytes, two bytes, then `Version:Vivo/` and a digit `0`..`2`.

## Packets

A packet is a record plus every directly following record with the same sequence number and the same
kind (types 1/2 = video, 3/4 = sound). As in FFmpeg, a packet whose walk started on a mid-stream text
record is never joined with what follows it. Mid-stream text records are skipped.

| Stream | Codec tag | Timestamps |
| --- | --- | --- |
| 0 video, Vivo/1 | `H263` (decoded by `H263VideoDecoder`) | pts = dts = picture index, duration 1 |
| 0 video, Vivo/0 and /2 | `VIV2` — no decoder here; refused at decode by the registry | same |
| 1 sound, Vivo/1 | `g723` (ITU-T G.723.1) | none (FFmpeg reports none either) |
| 1 sound, Vivo/0 and /2 | `sirn` (Siren) | pts = 320 × packet index, duration 320 (FFmpeg's) |

Both streams are always declared, as FFmpeg declares them. Sound packets are flagged key frames (as
FFmpeg flags them). Vivo states no key frames; for H.263 the reader marks a picture as key when its
own PTYPE (or PLUSPTYPE MPPTYPE) says intra. FFmpeg flags no video packet; this is the one place the
flags differ from `ffprobe -show_packets`.

## Damage

Every packet lying wholly in the file is returned; then a record whose header or payload runs past
the end, or whose type is not 0..4, ends the walk with an `InvalidDataException` naming the byte
offset. (FFmpeg instead hands out the cut-off part of the last packet.) Nothing is allocated beyond a
joined packet's own bytes, which are bounded by the file.

## Writer

Writes Vivo/1 (H.263 and/or G.723.1) or Vivo/2 (`VIV2` and/or Siren); mixing generations, other
codecs, more than one stream of a kind and header text with line breaks or non-Latin-1 characters are
refused. Header: a first record with `Version`, `FPS`, `Duration`, `Length` (the file's own size),
`Width`, `Height` as nine-digit numbers plus the metadata lines, further records if it exceeds 1024
bytes; a `RecordType:2` record with exact `TimeUnitNumerator`/`TimeUnitDenominator`; a
`RecordType:03` record with `SamplingFrequency` when Vivo/2 sound is present or the rate is not 8000.
Pictures are written as 128-byte type-1 records plus one type-2 remainder; sound as 24-byte type-4
(Vivo/1) or 40-byte type-3 (Vivo/2) records where the length is a multiple, otherwise as
`0x82`-prefixed records with a stated length. Each stream numbers packets modulo 16. Timestamps are
not stored (the format has none).

## Verification

- Corpus (samples.ffmpeg.org/vivo, not committed; `VIVO_SAMPLES`): 13 files (8 Vivo/1, 5 Vivo/2,
  GB1 and 5TH_1 cut at 3 MB, coap truncated at the source). Per packet: stream, pts, size and MD5 equal to FFmpeg n9.1
  `ffprobe -show_packets -show_data_hash md5`, counts captured in `VivoCorpusTests`. Packet copies of
  three files are read back by ffprobe packet for packet.
- FFmpeg decodes a Vivo/1 file written here from the H.263 encoder exactly as it decodes the same
  packets as a raw `.h263` stream (`VivoContainerTests`).
- Vivo/1 pictures through `H263VideoDecoder` vs FFmpeg (explicit test, 50 dB PSNR floor): **not yet
  passing, and not a container matter.** Five of the eight Vivo/1 recordings (adalogo, bush, dean1,
  hustle2, trail28) set H.263 Annex D (unrestricted vectors) in PTYPE, which the H.263 picture
  parser refuses by name; coap matches FFmpeg for its first ten pictures and then drifts; gr_al and
  sep2098v fall below the floor from the first picture. The H.263 packets themselves are FFmpeg's
  byte for byte, so this is left to the H.263 decoder.

## Not done / refused

- Vivo/2 video decoding: no licence-compatible source (only NihAV, AGPL) — demuxed as `VIV2` only.
- G.723.1 and Siren sound decoding: no decoders in this package; packets are carried and remuxed.
- No seek index exists in the format; random access is by walking.
