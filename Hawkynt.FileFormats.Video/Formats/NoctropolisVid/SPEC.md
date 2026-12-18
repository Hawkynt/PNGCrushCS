# Flashpoint Noctropolis VID (version 2)

Container with reader, writer and indexed encoder. All multibyte fields are little endian.

Header: 15 bytes; VID followed by NUL, version byte 2, frame count (u16), width (u16), height (u16), regular frame delay (u16, in 1/60-second ticks), and an unidentified u16 preserved verbatim. Width, height and delay must be positive. The Bethesda VID probe in FFmpeg accepts exactly the same signature and version, and Access VID has the same documented header and chunk IDs. There is no established producer-specific discriminator; the probe identifies the version-2 VID family, not the originating game. A compatible file from another producer may be accepted; exclusive identification must remain unverified. The probe also requires a nonzero frame delay, which ScummVM refuses and Bethesda VID permits; the Bethesda VID probe in turn requires its final header word to be 14, so a Bethesda movie with that word is detected as Bethesda VID first.

Chunk boundaries:
- 00: u16 frame delay/sync followed by width × height palette indices.
- 01: u16 delay/sync, delta raster runs, terminated by zero (including after a full raster).
- 02: 768 bytes of RGB DAC palette components; not a picture.
- 03: u16 delay/sync, full raster runs; no terminator.
- 04: same as 01 with a u16 starting row after delay/sync. A starting row equal to the height (seen in C23903.VID) is an empty picture with no runs and no terminator; larger rows are refused.
- 7C: u16 sync, VOC time constant byte, u16 sample count, unsigned mono PCM bytes.
- 7D: u16 sample count and PCM bytes; requires preceding 7C.
- 14: end marker. Physical EOF at a chunk boundary also ends the walk. Two demo movies end with a doubled marker (14 14), so trailing bytes are accepted only when every one of them is 0x14.

Run counts are the low seven bits. Low-bit commands carry that many literal pixels; high-bit commands skip pixels for delta frames or carry one fill value for full RLE frames. Runs cannot exceed the remaining raster. Zero terminates delta frames only. Unknown chunk types and truncated chunks are refused rather than guessed. No on-disk seek index is defined.

Video packets carry complete typed chunks, including palettes, with picture timestamps on a 1/60 time base and nominal duration equal to header delay. Palette packets have no duration or timestamp. Raster independence alone does not guarantee independent color reproduction; key-frame flags are conservative. Nonzero per-frame sync values are retained; their exact timing semantics are not established. Audio packets carry PCM payload only; sample rate is 1000000 / (256 - time constant), timestamps count samples. Audio rate changes are refused. Header frame count is checked against picture chunks. The separate video decoder consumes the typed chunks and retains an indexed canvas and DAC palette. It outputs one indexed image for each picture chunk, with independent snapshots of both arrays; palette chunks update state without producing pictures. Initial pixels and palette are zero. Six-bit RGB is expanded to eight bits by bit replication. Decoder allocation is limited to 64 Mi pixels.

## Real files

The two Noctropolis demos (ScummVM demo page, local only) contain 128×100 movies with sound and a 320×200 EALOGO without sound. All have delay 4 (15 fps). The final header word is 12 in the movies with sound and 14 in EALOGO. Bethesda VID uses 14 and the detector gives Bethesda priority on that value, so the writer defaults to 12. Chunks seen: 02 palette, 03 intra, 01 and 04 deltas, 7C audio with time constant 166 (11111 Hz) and 740-byte chunks, 7D continuations, and 14. The sync word is almost always zero. Every version-2 demo movie re-encodes to the same pictures. The demos also contain five version-1 movies (TITL, BOOTHSM, DRL01), which remain unsupported and are refused by version. BOOTH3.VID (335×376, header word 4, no palette, audio continuations before any audio header) is refused as well; it looks like an overlay movie for a scene the engine supplies.

## Writer and encoder

Rung 2 (ScummVM GPL player as behavioural reference, MultimediaWiki), with FFmpeg's LGPL `bethsoftvid` decoder used as the independent oracle, since it shares chunk types 01–04 and the palette chunk. No code is copied.

`NoctropolisVidWriter` takes one `VID ` video stream and an optional unsigned 8-bit mono PCM stream whose rate equals 1000000 / (256 − tc) for an integer tc. It takes the 15-byte header from the container private data when present, after validating it. Otherwise it needs a 1/60 time base with an integral delay and writes word 12. Each video packet must be exactly one chunk that the reader accepts. Pictures must arrive at n × delay with duration delay. Audio packets keep a 7C/7D chunk prefix from their private data when present; otherwise the writer emits 7C (sync 0, tc) for the first chunk and 7D after that, in chunks of at most 65535 bytes, interleaved by timestamp. Finish appends 14 and patches the frame count. Packet copy of the demo movies is byte-identical.

`NoctropolisVidEncoder` sets delay = round(60 / fps), defaulting to 4. Input may be indexed or RGB. Used palette entries must be six-bit representable, and at most 256 colours may be live at once. Slots unused by the current picture are recycled. A palette chunk precedes any picture whose palette changed. Each picture is then the smallest of: type 03 (fill runs of 3 or more), type 00 (raw), type 01 (delta from row 0), or type 04 (delta from the first changed row). Type 00 and 03 pictures are marked as key frames. An unchanged picture is the four-byte type-01 chunk with only the terminator.

## Observable behavior

Given a version-2 header and all known chunk kinds, when demuxed, then frame count, dimensions, nominal time base, chunk boundaries, palette data and PCM sample positions are preserved. Given invalid signature/version, truncated chunks, raster overruns or unknown types, then probe rejects the signature or the reader refuses the malformed data. Given a palette update, then it does not increment the picture count. Given raw, delta, fill and partial frames, when decoded in order, then unchanged pixels survive and each returned image retains its own palette and indices.

## Evidence

- [Access VID](https://wiki.multimedia.cx/index.php/Access_VID) and [FFmpeg Bethesda VID demuxer](https://sources.debian.org/src/gst-libav1.0/1.10.4-1/gst-libs/ext/libav/libavformat/bethsoftvid.c): overlapping signature and layout; no reliable distinction established. FFmpeg source is LGPL-2.1-or-later; consulted for probe behavior only.

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Noctropolis_VID): layout and run semantics.
- [ScummVM Access player](https://github.com/scummvm/scummvm/blob/master/engines/access/video/movie_decoder.cpp) and [chunk IDs](https://github.com/scummvm/scummvm/blob/master/engines/access/video/movie_decoder.h): GPL-3.0-or-later, behavioral reference only; clarifies 60 Hz delay and end marker. No code copied.
- [ScummVM demos](https://www.scummvm.org/demos/): two Noctropolis demos listed; actual VID files not extracted or tested here.

FFmpeg (`-f bethsoftvid`) decodes encoded movies pixel-exactly, apart from type 00, which it lacks; its test movie avoids type 00. Opt-in real-file test: NOCTROPOLIS_VID_SAMPLES. Not verified: per-frame sync semantics, playback in the original engine, and the meaning of the final header word. Other versions are not supported. Compatibility with other producers is not asserted.
