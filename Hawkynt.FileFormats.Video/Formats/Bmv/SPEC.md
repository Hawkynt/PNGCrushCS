# Discworld II BMV container

## Contract

Discworld II BMV is a headerless stream of records. Type 0 is padding (one byte), type 1 is end (one byte). Frame types have low two bits 2 (inter) or 3 (intra), followed by an unsigned 24-bit little-endian payload length and that many bytes. Flags 04 (scroll), 08 (RGB palette), 10 (command), 20 (audio), 40 (extended), 80 (print) remain in the video packet. No magic, index, explicit timestamps, or global metadata exists; detection is by extension only, never by a guessed byte signature. Discworld III BMVi is a different format.

The FFmpeg-compatible stream description is video 640×429, pal8, 12 Hz and stereo audio at 22050 Hz. The video packet is the type byte followed by the entire payload, including any embedded audio; this is the layout consumed by the FFmpeg video decoder. If flag 20 is set, the first payload byte counts 65-byte audio blocks (32 stereo sample pairs per block); expose that prefix as stream 1 before the enclosing video packet on stream 0. Audio timestamps count sample pairs; video timestamps count frames. Intra type alone is not evidence of an independent palette. An intra frame with a full palette and no explicit scroll is independently decodable, so marks a key frame; other pictures conservatively do not.

Given a framed inter/intra packet with a counted audio prefix, when demuxed, then both packets retain their bytes and implicit timestamps. Given these packets in demux order, when remuxed, then audio must exactly match the embedded prefix; the writer emits a single record, not duplicate audio. Given newly coded video without an embedded audio flag and a counted audio packet immediately preceding it, the writer sets the flag and inserts the audio prefix itself. Given a truncated header, payload or audio prefix, when enumerated, then complete preceding packets survive and the invalid record raises InvalidDataException. Given an unsupported stream, inconsistent embedded audio or nonrepresentable timing, when muxed, then refuse rather than silently dropping it. Padding is normalized away; the writer appends an end marker. No random access index is defined. Given a file whose content has no registered signature but whose extension names a video container, the viewer uses that registered container for stream inspection and packet enumeration; a decoder must still exist before opening it as pictures. A known signature always takes priority.

Only the counted audio layout supported by FFmpeg's Discworld II demuxer is covered; the older fixed-size audio variant mentioned by MultimediaWiki is not verified. ScummVM distinguishes that variant using an externally selected mode, not a byte signature in the record. The counted mode must not be presented as a verified reader for that variant. Commands and palette bytes are preserved opaquely; game resource text is not resolved. Pixel and PCM decoding/encoding are separate codec concerns (video issue #1243); the 41-byte ADPCM layout described in the issue belongs to Discworld III, not II.

Real-sample conformance is opt-in via BMV_SAMPLES, pointing to the Discworld II files in the FFmpeg corpus. The corpus test compares packet hashes and stream metadata against ffprobe and compares FFmpeg's RGB frame and PCM hashes before and after remuxing.

## Evidence

- https://wiki.multimedia.cx/index.php/BMV
- https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/bmv.c (rung 1, LGPL-2.1-or-later, Konstantin Shishkov, 2011)
- https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/bmvvideo.c
- https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/bmvaudio.c
- https://github.com/scummvm/scummvm/blob/master/engines/tinsel/bmv.cpp (GPL reference consulted for the older audio mode discriminator only; no code copied)
- https://samples.ffmpeg.org/game-formats/bmv/ (listed corpus; not yet measured).
