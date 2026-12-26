# Flashpoint Noctropolis VID

Container with reader and writer for versions 1 and 2, and an indexed encoder that writes version 2. All multibyte fields are little endian. The rules for version 1 and palette-less overlays are below; the reader follows them and matches their regression vectors.

Header: 15 bytes; VID followed by NUL, version byte 1 or 2, frame count (u16), width (u16), height (u16), regular frame delay (u16, in 1/60-second ticks), and an unidentified u16 preserved verbatim. Width, height and delay must be positive. The Bethesda VID probe in FFmpeg accepts exactly the same signature and version, and Access VID has the same documented header and chunk IDs. There is no established producer-specific discriminator; the probe identifies the version-2 VID family, not the originating game. A compatible file from another producer may be accepted; exclusive identification must remain unverified. The probe also requires a nonzero frame delay, which ScummVM refuses and Bethesda VID permits; the Bethesda VID probe in turn requires its final header word to be 14, so a Bethesda movie with that word is detected as Bethesda VID first.

Chunk boundaries:
- 00: u16 frame delay/sync followed by width × height palette indices.
- 01: u16 delay/sync, delta raster runs, terminated by zero (including after a full raster).
- 02: 768 bytes of RGB DAC palette components; not a picture.
- 03: u16 delay/sync, full raster runs; no terminator.
- 04: same as 01 with a u16 starting row after delay/sync. A starting row equal to the height (seen in C23903.VID) is an empty picture with no runs and no terminator; larger rows are refused.
- 7C: u16 sync, VOC time constant byte, u16 sample count, unsigned mono PCM bytes.
- 7D: u16 sample count and PCM bytes. It may precede the first 7C (BOOTH3.VID), but a file with 7D chunks needs some 7C to state the rate.
- 14: end marker. Physical EOF at a chunk boundary also ends the walk. Some demo movies end with a doubled marker (14 14), so trailing bytes are accepted only when every one of them is 0x14.

Run counts are the low seven bits. Low-bit commands carry that many literal pixels; high-bit commands skip pixels for delta frames or carry one fill value for full RLE frames. Runs cannot exceed the remaining raster. Zero terminates delta frames only. Unknown chunk types and truncated chunks are refused rather than guessed. No on-disk seek index is defined.

Video packets carry complete typed chunks, including palettes, with picture timestamps on a 1/60 time base and nominal duration equal to header delay. Palette packets have no duration or timestamp. Raster independence alone does not guarantee independent color reproduction; key-frame flags are conservative. Nonzero per-frame sync values are retained; their exact timing semantics are not established. Audio packets carry PCM payload only; sample rate is 1000000 / (256 - time constant), timestamps count samples. Audio rate changes are refused. Header frame count is checked against picture chunks. The separate video decoder consumes the typed chunks and retains an indexed canvas and DAC palette. It outputs one indexed image for each picture chunk, with independent snapshots of both arrays; palette chunks update state without producing pictures. Initial pixels and palette are zero. Six-bit RGB is expanded to eight bits by bit replication. Decoder allocation is limited to 64 Mi pixels.

## Real files

The demos contain 128×100 movies with sound and a 320×200 EALOGO without sound. These use delay 4 (15 fps) and final header words 12 and 14, respectively. Bethesda VID uses 14 and the detector gives Bethesda priority on that value, so the writer defaults to 12. The larger scene overlays also use word 4. The reader takes the five version-1 clips and `BOOTH3.VID`'s leading audio continuations; all 131 demo movies are read and remux byte for byte.

## Writer and encoder

Rung 2 (ScummVM GPL player as behavioural reference, MultimediaWiki), with FFmpeg's LGPL `bethsoftvid` decoder used as the independent oracle, since it shares chunk types 01–04 and the palette chunk. No code is copied.

`NoctropolisVidWriter` keeps a source header of version 1 or 2 and checks picture chunks by that version's rules. It takes one `VID ` video stream and an optional unsigned 8-bit mono PCM stream whose rate equals 1000000 / (256 − tc) for an integer tc. It takes the 15-byte header from the container private data when present, after validating it. Otherwise it needs a 1/60 time base with an integral delay and writes word 12. Each video packet must be exactly one chunk that the reader accepts. Pictures must arrive at n × delay with duration delay. Audio packets keep a 7C/7D chunk prefix from their private data when present; otherwise the writer emits 7C (sync 0, tc) for the first chunk and 7D after that, in chunks of at most 65535 bytes, interleaved by timestamp. Finish appends 14 and patches the frame count. Packet copy of the demo movies is byte-identical.

`NoctropolisVidEncoder` sets delay = round(60 / fps), defaulting to 4. Input may be indexed or RGB. Used palette entries must be six-bit representable, and at most 256 colours may be live at once. Slots unused by the current picture are recycled. A palette chunk precedes any picture whose palette changed. Each picture is then the smallest of: type 03 (fill runs of 3 or more), type 00 (raw), type 01 (delta from row 0), or type 04 (delta from the first changed row). Type 00 and 03 pictures are marked as key frames. An unchanged picture is the four-byte type-01 chunk with only the terminator.

## Observable behavior

Given a version-2 header and all known chunk kinds, when demuxed, then frame count, dimensions, nominal time base, chunk boundaries, palette data and PCM sample positions are preserved. Given invalid signature/version, truncated chunks, raster overruns or unknown types, then probe rejects the signature or the reader refuses the malformed data. Given a version-1 delta whose last run passes the raster's end, then only the remaining pixels are taken and no terminator follows; version 2 refuses the same bytes. Given 7D chunks before the first 7C, then they are kept in order; given 7D chunks and no 7C, then the file is refused. Given the demo movies of the regression table, then pictures, PCM and digests match and packet copy reproduces each file. Given a palette update, then it does not increment the picture count. Given raw, delta, fill and partial frames, when decoded in order, then unchanged pixels survive and each returned image retains its own palette and indices.

## Evidence

- [Access VID](https://wiki.multimedia.cx/index.php/Access_VID) and [FFmpeg Bethesda VID demuxer](https://sources.debian.org/src/gst-libav1.0/1.10.4-1/gst-libs/ext/libav/libavformat/bethsoftvid.c): overlapping signature and layout; no reliable distinction established. FFmpeg source is LGPL-2.1-or-later; consulted for probe behavior only.

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Noctropolis_VID): layout and run semantics.
- [ScummVM Access player](https://github.com/scummvm/scummvm/blob/master/engines/access/video/movie_decoder.cpp) and [chunk IDs](https://github.com/scummvm/scummvm/blob/master/engines/access/video/movie_decoder.h): GPL-3.0-or-later, behavioral reference only; clarifies 60 Hz delay and end marker. No code copied.
- [ScummVM demos](https://www.scummvm.org/demos/): the September 24 and 26 demo archives used for the samples below.

FFmpeg (`-f bethsoftvid`) decodes encoded movies pixel-exactly for the tested chunk types. The test movie avoids raw type 00, which the FFmpeg decoder lacks. The existing opt-in real-file test reads `NOCTROPOLIS_VID_SAMPLES`.

## Version 1 and scene overlays

These are format requirements for [#1925](https://github.com/Hawkynt/PNGCrushCS/issues/1925). The original DOS playback code and the demo files establish the following rules.

### Header and raster boundaries

Version 1 uses the same 15-byte header with byte 4 set to 1. The u16 fields at offsets 5, 7, 9, 11 and 13 are picture count, width, height, regular frame delay and playback flags. The DOS player adds each picture's u16 delay to the regular delay before resetting its frame timer. ScummVM's Access player interprets the delay unit as 1/60 second. The final header word's low bit controls whether the DOS player takes its normal file-close path during teardown. Preserve the word as supplied. The remaining flags are unassigned here.

For `01` and `04`, a zero opcode ends the picture early and preserves the remaining pixels. A delta can also reach the end of the raster. In **version 1**, the next byte belongs to the next chunk. In **version 2**, a full delta consumes one more byte, which is zero in the observed files. `04` starts at the given scanline. A scanline equal to the height returns an unchanged picture immediately, with no run data or extra byte. `80` advances zero pixels and carries no following byte.

When a version-1 delta's final literal or skip run extends beyond the last raster position, process only the remaining pixels. For a literal, consume only that many source bytes. Given a 2×1 canvas initially containing `07 07`, the delta in `01 00 00 03 09 0A 14` produces `09 0A` and leaves `14` as the stream terminator. Keep the existing stricter version-2 validation for unexplained overruns.

### Palette-less pictures and sound blocks

The game draws deltas into the existing scene. A first delta can therefore require both the scene's existing pixel indices and its DAC palette. A standalone indexed decode can use a zero-filled canvas for reproducible inspection. Pixel indices written by a clip are meaningful, but the colors and the pixels left untouched by a scene overlay depend on its caller. The file supplies no separate transparency key for this behavior. When a palette is present, chunk `02` supplies exactly 768 RGB DAC bytes and applies independently of picture count.

`7D` has its own u16 byte count and can be walked before a `7C` has initialized audio. Preserve those prefix bytes and their chunk boundaries. `BOOTH3.VID` opens with two 1,480-byte `7D` blocks. The first `7C` follows 2,960 PCM bytes and establishes a time constant of 166, which gives 11,111 Hz. Four later `7C` blocks use the same constant. The compressed video structure and PCM byte sequence can be recovered independently of the precise sound-start behavior. FFmpeg exposes all the PCM bytes. The DOS `7C` branch resets playback state, so FFmpeg's output alone cannot establish when or whether the DOS game played the prefix. For packet-copy output, retain the original ordering and retain each `7C` initializer.

### Regression vectors

The frame digest hashes the concatenation of the complete row-major index planes, starting with a zero-filled canvas and omitting palettes. PCM counts include leading `7D` payloads. Given a real file below, when read through the last picture and audio chunk, then the counts and frame digest match this table.

| File in demo archive | Version | Size | Pictures | PCM bytes | Index SHA-256 |
| --- | ---: | --- | ---: | ---: | --- |
| `DEMO/TITL.VID` | 1 | 416×51 | 98 | 0 | `98acee04edaea395530bfef3b7146cdd3eee2635be9708d7ad334a5c60d0c465` |
| `VID1/BOOTHSM.VID` | 1 | 271×247 | 88 | 76,257 | `49775a01b09d0ed3d531e2c95ca8d115d8b8056c2decc8769ad448d021336961` |
| `VID1/DRL01.VID` (September 26) | 1 | 216×197 | 70 | 99,160 | `02e293ee659f32d954edcfabb2b68693472d46cfe389b66dd40b709ee45c7d19` |
| `VID1/BOOTH3.VID` | 2 | 335×376 | 77 | 100,001 | `b38c8318e2670453d84a4f662435bb86ef5638ebec49d264ff85189808cbbabf` |

The probe walked 106 distinct clips across the two demos, comprising 15,917 declared pictures. FFmpeg n9.1 reproduced the same index planes for 105 clips and 15,864 pictures, including all four above. The exception is `VID2/C23903.VID`, where the probe walks 53 pictures and FFmpeg returns 51 after rejecting the empty last-row sentinel. FFmpeg can also log a demux error after delivering every declared picture. Check frame counts and output bytes even when its exit code is zero. Its copied PCM for `BOOTH3.VID` has SHA-256 `e4f4af0405895e5f993388f26f53d998ae03b2bda3ab44176e932d15f55e398d`.

The DOS evidence comes from September 24 `DARKRUN.EXE` (SHA-256 `3c387954d9ca525c6e102d7178278ff7e5552dd5a96f820c7ebe556143e4ea19`). The inner MZ begins at file offset `0x532`. REA identifies that inner image as DOS MZ (evidence `ev_b1ce72af87a4609b293e363c5cb86ec10758f8bd3008717d232a2829e5fd1ce1`). Headless Ghidra 12.1.4 with 32-bit x86 decoding confirms the raster-end branches at inner offsets `0xeb08`, `0xeb8d`, `0xf11b` and `0xf15c`, the delay at `0xf364`, and audio initial/continuation handling at `0xf404` and `0xf482`. The original game was examined statically. Individual scene palettes and runtime playback synchronization remain outside these vectors.
