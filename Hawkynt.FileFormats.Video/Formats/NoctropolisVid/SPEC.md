# Flashpoint Noctropolis VID (version 2)

Read-only container, as specified in #1264. All multibyte fields are little endian.

Header: 15 bytes; VID followed by NUL, version byte 2, frame count (u16), width (u16), height (u16), regular frame delay (u16, in 1/60-second ticks), and an unidentified u16 preserved verbatim. Width, height and delay must be positive. The Bethesda VID probe in FFmpeg accepts exactly the same signature and version, and Access VID has the same documented header and chunk IDs. There is no established producer-specific discriminator; the probe identifies the version-2 VID family, not the originating game. A compatible file from another producer may be accepted; exclusive identification must remain unverified. The probe also requires a nonzero frame delay, which ScummVM refuses and Bethesda VID permits; the Bethesda VID probe in turn requires its final header word to be 14, so a Bethesda movie with that word is detected as Bethesda VID first.

Chunk boundaries:
- 00: u16 frame delay/sync followed by width × height palette indices.
- 01: u16 delay/sync, delta raster runs, terminated by zero (including after a full raster).
- 02: 768 bytes of RGB DAC palette components; not a picture.
- 03: u16 delay/sync, full raster runs; no terminator.
- 04: same as 01 with a u16 starting row after delay/sync.
- 7C: u16 sync, VOC time constant byte, u16 sample count, unsigned mono PCM bytes.
- 7D: u16 sample count and PCM bytes; requires preceding 7C.
- 14: end marker. Physical EOF at a chunk boundary also ends the walk.

Run counts are the low seven bits. Low-bit commands carry that many literal pixels; high-bit commands skip pixels for delta frames or carry one fill value for full RLE frames. Runs cannot exceed the remaining raster. Zero terminates delta frames only. Unknown chunk types and truncated chunks are refused rather than guessed. No on-disk seek index is defined.

Video packets carry complete typed chunks, including palettes, with picture timestamps on a 1/60 time base and nominal duration equal to header delay. Palette packets have no duration or timestamp. Raster independence alone does not guarantee independent color reproduction; key-frame flags are conservative. Nonzero per-frame sync values are retained; their exact timing semantics are not established. Audio packets carry PCM payload only; sample rate is 1000000 / (256 - time constant), timestamps count samples. Audio rate changes are refused. Header frame count is checked against picture chunks. The separate video decoder consumes the typed chunks and retains an indexed canvas and DAC palette. It outputs one indexed image for each picture chunk, with independent snapshots of both arrays; palette chunks update state without producing pictures. Initial pixels and palette are zero. Six-bit RGB is expanded to eight bits by bit replication. Decoder allocation is limited to 64 Mi pixels.

## Observable behavior

Given a version-2 header and all known chunk kinds, when demuxed, then frame count, dimensions, nominal time base, chunk boundaries, palette data and PCM sample positions are preserved. Given invalid signature/version, truncated chunks, raster overruns or unknown types, then probe rejects the signature or the reader refuses the malformed data. Given a palette update, then it does not increment the picture count. Given raw, delta, fill and partial frames, when decoded in order, then unchanged pixels survive and each returned image retains its own palette and indices.

## Evidence

- [Access VID](https://wiki.multimedia.cx/index.php/Access_VID) and [FFmpeg Bethesda VID demuxer](https://sources.debian.org/src/gst-libav1.0/1.10.4-1/gst-libs/ext/libav/libavformat/bethsoftvid.c): overlapping signature and layout; no reliable distinction established. FFmpeg source is LGPL-2.1-or-later; consulted for probe behavior only.

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Noctropolis_VID): layout and run semantics.
- [ScummVM Access player](https://github.com/scummvm/scummvm/blob/master/engines/access/video/movie_decoder.cpp) and [chunk IDs](https://github.com/scummvm/scummvm/blob/master/engines/access/video/movie_decoder.h): GPL-3.0-or-later, behavioral reference only; clarifies 60 Hz delay and end marker. No code copied.
- [ScummVM demos](https://www.scummvm.org/demos/): two Noctropolis demos listed; actual VID files not extracted or tested here.

Constructed fixtures are specification-derived, not captured oracle output. Real-file and independent playback validation remain open. Other versions and muxing (explicitly read-only scope) are not supported by this container. Compatibility with other producers is not asserted.
