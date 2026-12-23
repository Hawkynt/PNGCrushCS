# RAD Bink / Bink 2 container

## Layout

All fields little-endian.

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | signature: `BIK` + revision `b`,`f`,`g`,`h`,`i`,`k` (Bink 1) or `KB2` + `a`..`n` (Bink 2) |
| 4 | 4 | file size minus 8 |
| 8 | 4 | frame count, 1..1,000,000 |
| 12 | 4 | largest frame in bytes (not larger than the file) |
| 16 | 4 | a second frame-count word; usually equal to the first, not always (one real file states 7511 for 189 frames) — carried, not interpreted |
| 20 | 4 | width, 1..7680 |
| 24 | 4 | height, 1..4800 |
| 28 | 4 | frame-rate dividend, non-zero |
| 32 | 4 | frame-rate divisor, non-zero |
| 36 | 4 | video flags: 0x00100000 alpha plane, 0x00020000 grayscale, bits 28..31 display scaling; Bink 2 also uses the low two bits for its slice count |
| 40 | 4 | audio track count, 0..256 |
| 44 | 4 | extra word, only in `BIKk` and `KB2i` and later (e.g. `0x02040700`, `0x87E70800`) — carried, not interpreted |
| … | 4 × tracks | per track: largest decoded audio size |
| … | 4 × tracks | per track: sample rate (u16) and flags (u16: 0x1000 DCT rather than RDFT, 0x2000 stereo, 0x4000 16-bit) |
| … | 4 × tracks | per track: track id |
| … | 4 × (frames + 1) | frame offsets; bit 0 marks a key frame; the last entry, and for the last frame the header's file size, ends the previous frame |

A frame is, for each audio track in order, a 32-bit byte count and that many bytes (a packet when the
count is at least 4; its first 32-bit word is the decoded byte count, which advances the track's
timestamp by `bytes / (2 × channels)` samples), followed by the video packet filling the rest of the
frame. RAD's files pad every frame to an even length. The first frame is a key frame whatever its bit
says. Some executables wrap the file in 512-byte `SMUS` blocks; whole blocks are skipped until one opens
with `BIK`.

## Streams

Stream 0 is video (`CodecTag` = the signature, `CodecId` `binkvideo` or `binkvideo2`); its
`CodecPrivateData` is the four bytes of video flags, its `ContainerPrivateData` the second frame-count
word followed by the extra word when present. Streams 1.. are audio, `BKAD` (DCT) or `BKAR` (RDFT), with
sample rate, channels and 16 bits a sample; `CodecPrivateData` is the four-byte signature (the audio
decoder needs the revision), `ContainerPrivateData` the track's 12 bytes of header words. Bink Audio is
carried as packets; this package has no Bink Audio decoder.

## Muxer

`BinkWriter` writes the same layout from packets: stream 0 Bink video, streams 1.. Bink audio. Each
video packet closes a frame together with the audio packets that arrived since the previous one (an
absent track gets an empty chunk); frames are padded to an even length. Header words are taken from the
streams' private data where it is present (so a remux is byte-identical) and otherwise derived: second
frame count = frame count, extra word 0, track words from sample rate, channels and codec, largest
decoded size from the packets.

## Refused

- A signature or revision outside the lists above, a zero frame count or frame rate, or a picture larger
  than 7680x4800 — not claimed by detection, refused by the reader.
- More than 1,000,000 frames, more than 256 tracks, a largest frame larger than the file, and track or
  index tables that run past the file — refused before any table is allocated.
- A frame index that does not increase; an audio chunk longer than its frame.
- A truncated file is read up to its last whole frame (`IsTruncated`).

## Verification

- Synthetic fixtures for every field and refusal (`BinkContainerTests`), a byte-identical remux for
  Bink 1 and Bink 2 headers with and without the extra word, and a flipped-bit sweep.
- FFprobe (FFmpeg 9.0) reads what the muxer writes with the same packets.
- Opt-in (`BINK_SAMPLES`): seventeen real files (13 Bink 1: revisions b, f, i; 4 Bink 2: KB2a, f, g, i,
  three of them truncated) split into exactly the packets FFprobe reports, and the complete ones remux to
  identical packets — byte-identical files for all but one, `necrovision_credits.bik`, whose index starts
  the first frame 29,289 bytes after the end of the tables; the gap is not reproduced.

## Sources

- FFmpeg `libavformat/bink.c` (LGPL-2.1-or-later, rung 1) — converted, see
  `THIRD-PARTY-NOTICE.FFmpeg-Bink.txt`.
- mobipeg `libavformat/binkenc.c` (LGPL-2.1-or-later, rung 1) — the muxer's extra-word placement checked
  against it.
- https://wiki.multimedia.cx/index.php/Bink_Container
