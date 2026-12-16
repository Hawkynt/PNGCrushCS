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

WRLE, explicit FRAM types, audio effect scheduling/mixing, TOIL execution and newly encoded CUP remain unsupported. NihAV comparisons, real sample compatibility and fixture output have not been verified. In particular the documented BLOK hierarchy must be checked against the real corpus; no oracle claim is made.


## Picture decoding contract

A decoder owns a zero-initialized indexed canvas and 256 RGB entries, initialized from the optional header palette. Every BLOK produces a snapshot; later palette changes affect the current snapshot and subsequent ones, never earlier snapshots.

- FRAM flag 0x80 enables drawing; bit 0 signals an explicit format byte (unsupported), bit 1 signals inclusive rectangle coordinates x0,y0,x1,y1 (four LE u16). Implicit-format TRLE requires a valid rectangle. Rows start with LE u16 encoded byte count; zero means unchanged. Odd control bytes skip control/2 pixels; even bytes draw (control/4)+1 pixels, repeating the next byte when bit 1 is set, otherwise copying literals. Reject non-progress and row overrun.
- SRLE starts with an inclusive rectangle, 32 palette-index lookup bytes and LE u32 decoded linear canvas extent. The extent starts at canvas origin, not rectangle origin; the rectangle describes the screen update. Odd codes skip code/2 positions, or 1+LE u16 if the shifted value is zero. Codes divisible by 4 skip 1+code/4. Codes ending in binary 010 place lookup[code/8]. Codes ending in binary 110 repeat the next color code/8 times, or 1+next byte if the shifted value is zero. Reject extent overruns.
- LZSS wraps LZHD (type 0x2000, LE u32 exact output size) and DATA (two LE u32 offsets relative to the DATA payload start). The flags stream begins at offset 8, literal and reference streams begin at the two offsets. Flags are consumed least-significant bit first; one copies a literal, zero reads LE u16: low 12 bits are an absolute offset into a zero-filled 4096-byte ring, high 4 bits plus two are the length. Initial write position is 1; wrap at 4096, including overlapping copies. Reference offset zero terminates. The result must exactly match the announced size and consist of one complete playback command. Nested LZSS is refused; RATE inside LZSS affects packet duration as direct RATE does. Bound output size to 64 MiB.
- Unknown rendering or game commands must be refused by name rather than silently yielding incorrect images; SNDE and RATE do not affect pixel values. TOIL with zero commands is a no-op; other TOIL actions are not executed.

Given consecutive TRLE/SRLE blocks, when decoded, then untouched pixels persist and new palettes apply without modifying previous snapshots. Given a Tri-LZ wrapper around an RGBS or FRAM chunk, when decoded, then it behaves like its direct equivalent. Given invalid row or compressed lengths, then decoding fails with InvalidDataException.

## Sound bank access

Expose the sound-effect bank as a list of numbered source samples without flattening the file into a fictitious continuous audio track. The SFXB payload contains WRAP, whose first child is OFFS; the LE u32 entries are relative to the beginning of OFFS (including its header). Each points to a DATA chunk; offset duplicates are permitted. Plain DATA payloads are unsigned 8-bit mono PCM at 11025 Hz (ScummVM playback default). DATA beginning with TALK contains exactly one HSHD (16 payload bytes, rate at payload offset 6) and SDAT (unsigned 8-bit PCM); honor that rate. Validate offsets, lengths and positive rates. Preserve the bank and playback commands byte-for-byte on remux; this API does not mix voices or execute SNDE/TOIL. Given a bank containing both raw and TALK effects, when enumerated, then the original PCM bytes, rates and one-based numbers are returned; given an out-of-range offset, refuse without allocating a sample buffer.
