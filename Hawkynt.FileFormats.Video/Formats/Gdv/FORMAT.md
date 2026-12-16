# Gremlin Digital Video (GDV)

## Wire contract

All fields are little-endian. The 24-byte header contains magic 0x29111994 (0), size ID (4), declared frame count (6), integer FPS (8), sound flags (10), sample rate (12), image type (14), maximum payload size (16), unknown byte and lossiness (18–19), width (20), height (22). Fields after magic are 16-bit except the two individual bytes. Zero dimensions use the size-ID table. Preserve the original header as container-private data.

Sound flags: bit 0 present, bit 1 stereo, bit 2 16-bit, bit 3 Gremlin DPCM. Each frame interval contains floor(rate / FPS) * channels * bytes per sample, halved for DPCM. PCM uses WAVE tag 1; DPCM uses GDPC. Video uses GDV with the numeric signature as tag. Image types 1–4 mean 8, 15, 16, 24 bits respectively. FFmpeg reads a 768-byte initial palette for odd image types; the documented palette applies to 8-bit video. Preserve raw palette bytes in codec private data.

Each interval starts with its fixed-length audio block (if present), then the video marker 0x1305, a 16-bit payload length excluding the four-byte coding flags, followed by those flags and payload. The codec packet includes the four-byte flags, not the marker or length. Methods, scaling, skip counts and palette changes remain opaque. Video timestamps count intervals, audio timestamps count samples per channel. First video packet is a key packet as in FFmpeg; subsequent packets use the explicit key bit. No index is defined. Walk sequentially; reject incomplete chunks at enumeration without discarding earlier complete packets.

A zero maximum payload field denotes audio-only according to the format description (FFmpeg does not distinguish it). Support audio-only with the documented layout; do not infer missing streams. Reject unsupported image types and zero FPS, invalid audio geometry or unknown size IDs when needed. The packet-copy writer preserves header fields and palette where supplied, updates count, accepts only the native stream types in audio-then-video order and rejects incomplete intervals, oversized payloads and mismatched audio lengths. No picture re-encoding is implied.

## Observable behavior

- Given a valid header and two intervals, when demuxed, then stream geometry, timing, palette and packet bytes match the wire fields.
- Given complete packets and their original stream descriptions, when remuxed, then the same packets and header metadata are recovered.
- Given a valid prefix followed by a truncated frame, when enumerated, then complete preceding packets are returned and the incomplete packet raises InvalidDataException.
- Given invalid magic, when probed, then GDV is not claimed.
- Given a palette-only frame, when demuxed and muxed, then its coding flags and palette bytes survive unchanged.

## Provenance and limits

Rung 1: [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/gdv.c), LGPL-2.1-or-later, copyright 2017 Paul B Mahol. [MultimediaWiki](https://wiki.multimedia.cx/index.php/Gremlin_Digital_Video) describes the format but is incomplete. [Samples](https://samples.ffmpeg.org/game-formats/gdv/) and ffprobe/ffmpeg are the independent interoperability target. The separate picture codec (#1272), audio decoding and viewer integration (#512) are not established by container packet copying. High-colour and audio-only layouts need real-file validation; no oracle result is claimed until run.
