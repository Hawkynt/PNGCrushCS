# Discworld II BMV container

## Contract

Discworld II BMV is a headerless stream of records. Type 0 is padding (one byte), type 1 is end (one byte). Frame types have low two bits 2 (inter) or 3 (intra), followed by an unsigned 24-bit little-endian payload length and that many bytes. Flags 04 (scroll), 08 (RGB palette), 10 (command), 20 (audio), 40 (extended), 80 (print) remain in the video packet. No magic, index, explicit timestamps, or global metadata exists; detection is by extension only, never by a guessed byte signature. Discworld III BMVi is a different format.

The FFmpeg-compatible stream description is video 640×429, pal8, 12 Hz and stereo audio at 22050 Hz. The video packet is the type byte followed by the entire payload, including any embedded audio; this is the layout consumed by the FFmpeg video decoder. If flag 20 is set, the first payload byte counts 65-byte audio blocks (32 stereo sample pairs per block); expose that prefix as stream 1 before the enclosing video packet on stream 0. Audio timestamps count sample pairs; video timestamps count frames. Intra type alone is not evidence of an independent palette, so do not mark a packet key solely on this basis.

Given a framed inter/intra packet with a counted audio prefix, when demuxed, then both packets retain their bytes and implicit timestamps. Given these packets in demux order, when remuxed, then audio must exactly match the embedded prefix; the writer emits a single record, not duplicate audio. Given a truncated header, payload or audio prefix, when enumerated, then complete preceding packets survive and the invalid record raises InvalidDataException. Given an unsupported stream, inconsistent audio or nonrepresentable timing, when muxed, then refuse rather than silently dropping it. Padding is normalized away; the writer appends an end marker. No random access index is defined.

Only the counted audio layout supported by FFmpeg's Discworld II demuxer is covered; the older fixed-size audio variant mentioned by MultimediaWiki is not verified. Commands and palette bytes are preserved opaquely; game resource text is not resolved. Pixel and PCM decoding/encoding are separate codec concerns (video issue #1243); the 41-byte ADPCM layout described in the issue belongs to Discworld III, not II.

## Evidence

- https://wiki.multimedia.cx/index.php/BMV
- https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/bmv.c (rung 1, LGPL-2.1-or-later, Konstantin Shishkov, 2011)
- https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/bmvvideo.c
- https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/bmvaudio.c
- https://samples.ffmpeg.org/game-formats/bmv/ (listed corpus; not yet measured).
