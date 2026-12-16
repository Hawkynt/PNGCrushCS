# Humongous Entertainment CUP (#1281)

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Humongous_CUP), [ScummVM CUP player](https://github.com/scummvm/scummvm/blob/master/engines/scumm/he/cup_player_he.cpp) (GPL-3.0-or-later, behaviour only), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, intended oracle), [sample corpus](https://samples.ffmpeg.org/game-formats/cup/). No compatible implementation was located. No source code is reused.

## Container contract

- Chunk headers consist of four ASCII bytes and a big-endian unsigned 32-bit total length, including the eight-byte header. All child boundaries must fit their parent; there is no implicit alignment.
- BEAN wraps the file. HEAD is the first child, with six little-endian bytes: frame period in milliseconds, width and height (all unsigned 16-bit). The initial RGBS palette, when present, contains 768 RGB bytes. DATA holds BLOK records; BLOK payloads contain the ordered playback commands for one display interval. RATE changes the interval in milliseconds (signed 16-bit, clamped to 1–4000).
- Video stream 0 uses codec ID cup and tag CUP-space, with a millisecond time base and initial nominal frame rate. Each BLOK payload is an opaque coded packet retaining all its inner chunk headers, including RGBS, FRAM (TRLE), SRLE, WRLE, LZSS, RATE, SNDE and TOIL. Do not mark predictive blocks as independently seekable. No index is defined. The initial palette is codec private data.
- SFXB is a sound-effect bank (WRAP/OFFS and DATA, sometimes TALK/HSHD/SDAT). SNDE commands trigger effects by index, can stop/restart/loop them; this is not a continuous PCM track. Expose the intact bank as opaque audio stream 1 (SFXB), without fabricating a sample count or timestamps. Preserve header order and raw bytes in stream 0 container private data.
- The packet-copy writer accepts CUP stream descriptions from the reader and validates the bank against the original header; it reconstructs BEAN and DATA lengths without changing the block bytes. Reject other codecs, missing bank packets, and incompatible timestamps. No new frame encoding or game scripting is provided.
- Given complete HEAD and DATA headers but a truncated later BLOK, enumeration yields the earlier complete blocks and then reports InvalidDataException; malformed child lengths are rejected before slicing or allocating. Unknown block commands are retained verbatim, not interpreted.

## Behaviour and verification

Given a constructed BEAN with HEAD, RGBS, SFXB and DATA/BLOK records, when demuxed, then stream geometry, bank, palette commands, rate-dependent packet times and opaque bytes survive a packet-copy remux. Given a damaged signature, detection does not claim CUP. Given a truncated final block, preceding blocks remain available and the next read fails.

Coded picture decoding (TRLE/SRLE/WRLE/Tri-LZ), audio effect scheduling/mixing, TOIL execution, newly encoded CUP, viewer playback and conversion requiring decoded pictures are not implemented by this container change. NihAV comparisons, real sample compatibility and fixture output have not been verified. In particular the documented BLOK hierarchy must be checked against the real corpus; no oracle claim is made.
