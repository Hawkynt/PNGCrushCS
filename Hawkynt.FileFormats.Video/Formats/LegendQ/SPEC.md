# Legend Entertainment Q container

Issue #1306. Managed packet demultiplexing and packet-copy multiplexing, not a new game-video encoder.

## Wire contract

The signature is little-endian 0x6839 and version 3, 4, 5 or 7. Version 3 has a 22-byte header and stores pixel dimensions directly; later documented versions have a 26-byte header and store counts of blocks, multiplied by the block dimensions at offsets 8/9. The 16-bit count at offset 10 declares pictures, the 32-bit offset at 12 points to frame data, and byte 16 is frames per second (zero means 5 in the reference reader). Preserve the remaining header bytes, including audio flags and the later versions' audio-size field.

Chunks contain a little-endian 16-bit type and unsigned 32-bit payload length. Types 6 and 7 are method markers with no payload regardless of the stored length; FFFF terminates the stream. Types 1 and 5 carry palette and pattern updates, respectively. Types 2, 3 and 4 complete a picture; type 9 starts an interlaced picture and type 11 completes it. Type 0 is raw audio; type 8 carries a RIFF/WAVE header; type 10 and unrecognised sized chunks are preserved, not interpreted.

The video stream uses the local tag QVID and codec ID q. Each video packet is a sequence of complete chunks ending at the next picture completion; palette, pattern, method and first-field chunks precede the picture in that packet. Non-picture chunks at the end become a duration-zero packet. Picture timestamps advance once per completed picture, starting at zero; only the first picture is marked as a key frame, consistent with the reference demuxer. Audio packets expose only payload bytes; a standard PCM WAVE header supplies rate, channels and depth (8 or 16 bits), and timestamps count sample frames. Without a recognised PCM header, retain audio as opaque QPCM with unknown timing rather than infer a rate.

The original fixed header is stored as stream container-private data. Packet container-private data contains one little-endian 32-bit original absolute chunk offset per chunk; this permits reassembling interleaved audio and video without relocating palette or method updates. The muxer accepts complete Q packet copies with this metadata, verifies contiguous offsets and picture count, and writes a canonical six-byte end marker. No arbitrary video encoding or random-access index is claimed. Trailing bytes after the end marker are outside this contract.

## Behaviour

- Given a valid v3 or later header, opening exposes the correct pixel dimensions, declared frame count and rational frame rate.
- Given palette and method chunks before a picture, reading packets includes them with the picture and does not advance the picture clock early.
- Given interlaced fields and audio between them, the video packet contains both fields and audio remains a separate packet; muxing and demuxing the full packet sequence preserves chunks and metadata.
- Given a PCM header and audio payload, sample timestamps advance by payload size divided by the sample-frame size.
- Given a truncated chunk, complete preceding packets remain available and the packet walk reports InvalidDataException. Never allocate from an unchecked chunk length.
- Given an unknown stream, inconsistent packet offsets, or missing original Q framing metadata, the writer refuses rather than silently discarding data.

## Evidence and limits

MultimediaWiki: https://wiki.multimedia.cx/index.php/Legend_Entertainment_Q ; reverse-engineering notes: https://codecs.multimedia.cx/2021/05/revisiting-legendary-q-format/ . NihAV's older Q demuxer (https://github.com/Pheo/nihav/blob/main/nihav-game/src/demuxers/q.rs) clarifies v3 geometry/header length, zero FPS, PCM and packet grouping. No implementation code is reused: the issue's GPL-3.0 na_game_tool is incompatible with LGPL-3.0, and the mirror is not a licensed reuse source. No compatible Q demuxer was found. Rung 2 behavioural specification, supplemented by published format facts (rungs 3/4).

Public corpus: https://sembiance.com/fileFormatSamples/video/legendEntertainmentQ/ . Oracle: https://nihav.org/game_tool.html (na_game_tool -f q input.q output.avi). Binary download and execution were not available during this change. Synthetic fixtures exercise framing, not independent RGB/PCM conformance. Version 6, undocumented opcode semantics, partial/interlaced picture decoding, real-file interoperability and Viewer playback/conversion remain unverified or unsupported; do not claim these as complete.

## Picture decoding contract

Full-picture chunks (type 2) use four-by-four tiles in raster order and a persistent indexed canvas. Palette chunks replace the leading entries with VGA RGB (six bits per channel, expanded by bit replication); pattern chunks replace leading little-endian 16-bit masks. Returned frames own their palette and pixels. Side-only packets do not produce pictures. Unknown non-picture chunks remain opaque; types 3/4 (partial-picture coordinates) and 9/11 (interlaced fields) are explicitly refused at decode time until their geometry can be verified independently. Version 3 F8 and versions 4/5 F8 are refused; compact F8 is documented for version 7. A failed packet does not commit picture/palette state.

Each ordinary tile is a solid fill or a two-colour bitmask (top bit first). Version 3 uses a full little-endian mask; later versions use a one-byte table index below 128 or an inline little-endian mask otherwise. Version 7 can use a single colour byte before an opcode, and compact mode uses the low nibble for colour zero and high nibble for colour one. Compact tables are introduced/recalled by F8 and reset at tile-row boundaries. F9 repeats/skips the previous tile or continues a preceding relative short-offset motion (later versions). FA is a forward tile offset in v3, absolute tile index later; FB is backward offset in v3, a count of same-type operations in mode 6 or packed raw tiles in mode 7 later. FD/FE use the stored byte plus one as a signed relative tile offset. FC uses the format motion-vector table: v3 nibbles give signed displacements in tiles; later high nibble 0/1 and 8/9 represent +8/+9 and -8/-9, others give signed Y; low nibble is signed X with -1 through -7 in ascending nibble order. Copies read the current canvas (which initially contains the previous picture). FF preserves a tile. Mode 7 raw tiles use 16 literal indices or 2-/3-bit low-bit-first packed indices and 3–8 colours; reserved raw markers leave the tile unchanged. Mode 6 repeats the previous operation kind with new operands. Runs must fit the remaining tiles; references must stay inside the picture. The v7 compact format is accepted only with available table entries; undefined indices fail.

Evidence: https://wiki.multimedia.cx/index.php/Legend_Entertainment_Q and https://codecs.multimedia.cx/2021/05/revisiting-legendary-q-format/ ; behavioral clarifications from https://github.com/Pheo/nihav/blob/main/nihav-game/src/codecs/q.rs (no source reuse). Synthetic vectors exercise the documented operations. Real pixel conformance is not claimed.
