# Factor 5 VID1 container specification

Scope: read-only, as explicitly stated in #1261. Packet copying to other containers is possible where they accept the codec; writing VID1 is not registered. No picture/audio decoding is performed by this container.

## Evidence

Rung 2: [librempeg vid1.c](https://github.com/librempeg/librempeg/blob/master/libavformat/vid1.c), blob d24b217273143dc4785efbe13709344bda449fd7, GPL-3.0-or-later per current header; used for wire layout only, not copied. [MultimediaWiki](https://wiki.multimedia.cx/index.php/Factor_5_VID1), [codec author's investigation](https://codecs.multimedia.cx/2026/04/quickly-about-factor-5-vid-1/), and [preservation project](https://github.com/niemasd/VID1-Preservation) establish that the video is proprietary MPEG-4 ASP-derived VID1, not MPEG-2 despite librempeg's placeholder codec ID. The [upstream decoder request](https://github.com/librempeg/librempeg/issues/195) confirms this. No redistributable real fixture or working video oracle was found; constructed test vectors are not oracle captures.

## Layout

All offsets below are relative to the containing chunk. FourCC and integer fields use big endian for VID1 and little endian for the reversed 1DIV signature. The first 8 bytes are magic and offset to HEAD. HEAD has a size inclusive of its header, 12-byte prefix, then child chunks with 8-byte tag/size headers; zero terminates padding. VIDH has width/height (u16 at 12/14), frame count (u32 at 16), frame rate numerator/denominator (u16 at 26/28). AUDH has codec tag at 12, sample rate at 16, channels (u8) at 20. PC16 is signed little-endian PCM16, XAPM Xbox IMA, APCM Nintendo DSP (32 bytes of coefficients per channel from offset 22), VAUD Vorbis (sample count at 44, identification and setup packets from 48). Other audio tags are opaque. Preserve raw stream headers separately from codec setup.

FRAM chunks begin after HEAD; their inclusive size covers a 32-byte prefix and child chunks. VIDD has six bytes of private prefix after the child header, then the coded picture. AUDD has four private bytes, a u32 payload length, then that many coded bytes; any remainder is padding. Match each occurrence of a child kind to the corresponding declared stream in header order. SUBT and other unknown frame chunks are refused by name rather than silently discarded. Zero tag terminates the file. No documented random access index is used; packets are enumerated lazily, bounded by enclosing chunk sizes.

VAUD uses a little-endian bit prefix: low four bits encode the number of following size bits minus one, followed by that many size bits; round header size to bytes. Single byte 0x80 represents size one. Header has identification and setup, with no comment; supply an empty standard Vorbis comment in Xiph-laced configuration. AUDD VAUD payload starts with four private bytes then size-prefixed packets; final fewer than four bytes may be padding, as in the reference reader. Audio timing is unknown except PCM sample count; video has duration one frame but no container PTS/DTS (do not fabricate display order for B pictures). Key flag is derived from the documented picture type, not the oracle's unconditional flag.

## Observable behaviour

- Given a valid HEAD and FRAM, when demuxed, then stream geometry, timing and coded payloads are exposed without decoding, with multiple audio streams kept distinct.
- Given reversed magic, when demuxed, then integer fields and chunk tags are interpreted little endian.
- Given a malformed chunk or length crossing its parent, when reached, then reject with InvalidDataException; opening a valid header does not walk frame payloads.
- Given VID1 video, when asked to decode, then the registry refuses VID1 by name until the proprietary codec is implemented; saving as VID1 is unsupported by design.
- Given a known audio tag, when demuxed, then its codec identity and available configuration are retained; unsupported codecs are not misrepresented as MPEG-2.
