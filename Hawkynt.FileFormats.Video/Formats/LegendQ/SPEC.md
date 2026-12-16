# Legend Entertainment Q container

Issue #1306. Managed packet demultiplexing and packet-copy multiplexing, not a new game-video encoder.

## Wire contract

The signature is little-endian 0x6839 and version 3, 4, 5 or 7. Version 3 has a 22-byte header and stores pixel dimensions directly; later documented versions have a 26-byte header and store counts of blocks, multiplied by the block dimensions at offsets 8/9. The 16-bit count at offset 10 declares pictures, the 32-bit offset at 12 points to frame data, and byte 16 is frames per second (zero means 5 in the reference reader). Preserve the remaining header bytes, including audio flags and the later versions' audio-size field.

Chunks contain a little-endian 16-bit type and unsigned 32-bit payload length. Types 6 and 7 are method markers with no payload regardless of the stored length; FFFF terminates the stream. Types 1 and 5 carry palette and pattern updates, respectively. Types 2, 3 and 4 complete a picture; type 9 starts an interlaced picture and type 11 completes it. Type 0 is raw audio; type 8 carries a RIFF/WAVE header; type 10 and unrecognised sized chunks are preserved, not interpreted.

The video stream uses the local tag QVID and codec ID q. Each video packet is a sequence of complete chunks ending at the next picture completion; palette, pattern, method and first-field chunks precede the picture in that packet. Non-picture chunks at the end become a duration-zero packet. Picture timestamps advance once per completed picture, starting at zero; only the first picture is marked as a key frame, consistent with the reference demuxer. Audio packets expose only payload bytes; a standard PCM WAVE header supplies rate, channels and depth (8 or 16 bits), and timestamps count sample frames. Without a recognised PCM header, retain audio as opaque QPCM with unknown timing rather than infer a rate.

The original fixed header is stored as stream container-private data. Packet container-private data contains one little-endian 32-bit original absolute chunk offset per chunk; this permits reassembling interleaved audio and video without relocating palette or method updates. The muxer accepts complete Q packet copies with this metadata, verifies contiguous offsets and picture count, and writes a canonical six-byte end marker. No arbitrary video encoding, random-access index, or decoder is claimed. Trailing bytes after the end marker are outside this contract.

## Behaviour

- Given a valid v3 or later header, opening exposes the correct pixel dimensions, declared frame count and rational frame rate.
- Given palette and method chunks before a picture, reading packets includes them with the picture and does not advance the picture clock early.
- Given interlaced fields and audio between them, the video packet contains both fields and audio remains a separate packet; muxing and demuxing the full packet sequence preserves chunks and metadata.
- Given a PCM header and audio payload, sample timestamps advance by payload size divided by the sample-frame size.
- Given a truncated chunk, complete preceding packets remain available and the packet walk reports InvalidDataException. Never allocate from an unchecked chunk length.
- Given an unknown stream, inconsistent packet offsets, or missing original Q framing metadata, the writer refuses rather than silently discarding data.

## Evidence and limits

MultimediaWiki: https://wiki.multimedia.cx/index.php/Legend_Entertainment_Q ; reverse-engineering notes: https://codecs.multimedia.cx/2021/05/revisiting-legendary-q-format/ . NihAV's older Q demuxer (https://github.com/Pheo/nihav/blob/main/nihav-game/src/demuxers/q.rs) clarifies v3 geometry/header length, zero FPS, PCM and packet grouping. No implementation code is reused: the issue's GPL-3.0 na_game_tool is incompatible with LGPL-3.0, and the mirror is not a licensed reuse source. No compatible Q demuxer was found. Rung 2 behavioural specification, supplemented by published format facts (rungs 3/4).

Public corpus: https://sembiance.com/fileFormatSamples/video/legendEntertainmentQ/ . Oracle: https://nihav.org/game_tool.html (na_game_tool -f q input.q output.avi). Binary download and execution were not available during this change. Synthetic fixtures exercise framing, not independent RGB/PCM conformance. Version 6, undocumented opcode semantics, full video decoding, real-file interoperability and Viewer playback/conversion remain unverified or unsupported; do not claim these as complete.
