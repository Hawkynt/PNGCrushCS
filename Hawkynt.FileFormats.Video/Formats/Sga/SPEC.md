# Digital Pictures SGA container

Sources: [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/sga.c) (Paul B Mahol, 2021, LGPL-2.1-or-later; sourcing rung 1), [MultimediaWiki SGA](https://wiki.multimedia.cx/index.php/SGA), [Double Switch sample corpus](https://samples.mplayerhq.hu/game-formats/segacd/sga/doubleswitch/). The latter lists gameover.sga and switcht.sga; neither has yet been measured.

## Framing and packet contract

- Big-endian chunk header: type (byte), branch/stream (byte), payload length (16 bits, excluding the four-byte header). Video and audio have eight more header bytes: four timecode bytes, then four type-specific bytes. Video dimensions are bytes 10 and 11 in units of eight pixels, in the order used by FFmpeg. The entire video chunk, including palette and coding headers, is passed to the SGA video codec unchanged.
- Audio A1/A2/A3/AA: mono 8-bit PCM SGA (sign/magnitude), sample clock at bytes 8–9, channel count at byte 10. Sample rate is the nearest integer to clock * 12500000 / 786432. Packet data excludes the 12-byte header; that header is retained in packet container-private data.
- Sectorless files concatenate chunks; zero padding may occur between chunks. Classic CD storage begins with 2048 data bytes; subsequent 2048-byte sectors have a two-byte continuation length when continuing a chunk, or start with a new chunk header. Zero continuation sectors are padding. Do not copy entire movies during demux; reassemble only a chunk that crosses a sector.
- Recognize FFmpeg video types C1/C6/C7/C8/C9/CB/CD/E7, and retain documented additional video types 81/C2/C4/CA/D1/D4/E8/E9 as opaque coded packets, not decoded pictures. Refuse undocumented metadata/container types F0/F1/F2 and overlapping indexed sectors explicitly until their framing is independently validated. Branching streams and changing audio clocks must not silently collapse into one track.
- Streams are discovered in storage order. Video time base follows FFmpeg's first audio payload length (including its eight metadata bytes) divided by sample rate, or 1/15 without audio. Video timestamps count packets, audio timestamps count samples, duration is one frame or the number of samples. Only known intra C1 and E8 video chunks are designated keyframes conservatively; other video key flags require oracle validation.
- There is no global index or magic. A probe requires a plausible known first media chunk and its metadata; it cannot guarantee uniqueness or reject every conceivable single-bit corruption. Unknown types fail by name. Truncated chunks report InvalidDataException during enumeration, after yielding complete preceding chunks.
- Writing is limited to packet-copy fixtures in sectorless form; never invent encoded picture data. Preserve original audio headers and video chunks. Reject unsupported stream types, absent audio headers, nonrepresentable clocks, timing/metadata not represented by the format. No claim of independent writer verification until an oracle runs.

## Observable behaviour

Given a sectorless C1 frame followed by A1 audio, when demuxed, then the video packet contains its complete chunk, the audio packet contains only PCM bytes, the original audio header is retained, and the stream geometry and sample rate reflect the header.

Given a video chunk crossing a 2048-byte sector boundary, when demuxed, then its continuation header is removed and the reconstructed packet is identical to the logical chunk.

Given a complete packet followed by a truncated chunk, when enumerated, then the complete packet is returned before an InvalidDataException.

Given a supported packet-copy clip, when remuxed and read back, then its coded bytes and stream metadata match. Pixel/audio oracle comparison, branching and overlapping layouts, and viewer playback require further validation.
