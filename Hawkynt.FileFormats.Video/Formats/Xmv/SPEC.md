# Microsoft Xbox XMV

## Evidence and scope

The layout below is converted from [FFmpeg's XMV demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/xmv.c) (LGPL-2.1-or-later, Sven Hesse and Matthew Hoops 2011; source blob `57b229b1ee13745ca5479f26daacd56a20f8f442`), sourcing rung 1. No primary specification exists; the [MultimediaWiki page](https://wiki.multimedia.cx/index.php/XMV) has a partial header table. xoreos' GPL-3.0 `src/video/xmv.cpp` was not used. Real files: [samples.ffmpeg.org/game-formats/xmv](https://samples.ffmpeg.org/game-formats/xmv/) (Monopoly `.xmv` version 2, Thrillville `.fmv` and Xiaolin Showdown `.pss` version 4) and dexvert's [xboxXMV](https://sembiance.com/fileFormatSamples/video/xboxXMV/) logos (version 4, PCM audio).

## Wire layout

All integers are unsigned little-endian.

### File header

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | Size of the packet after the first (repeats the first packet's own field) |
| 4 | 4 | Size of the header plus the first packet |
| 8 | 4 | Largest packet size |
| 12 | 4 | `xobX` |
| 16 | 4 | File version, 1 to 4 (2 and 4 seen) |
| 20 | 4 | Picture width |
| 24 | 4 | Picture height |
| 28 | 4 | Duration in milliseconds |
| 32 | 2 | Audio track count |
| 34 | 2 | Unknown |
| 36 | 12 each | Audio track descriptors |

Detection is `xobX` at 12 and a version of 1 to 4 at 16, which is FFmpeg's probe; games also use `.fmv` and `.pss`, so the extension decides nothing.

Track descriptor: WAVE format tag (2; `0x0069` Xbox IMA ADPCM, `0x0001` PCM), channels (2), sample rate (4, signed, positive), bits per sample (2), flags (2: bits 0, 1, 2 mark the front left/right, centre/LFE and rear left/right part of a 5.1 sound stored as three stereo tracks). A track with no channels, a non-positive rate or `channels >= 65535 / 36` is refused.

### Packets

The first packet starts after the descriptors and is `header[4] - headerSize` bytes long; every packet starts with the size of the next, and a size of 0 ends the file.

| Offset | Size | Field |
| --- | --- | --- |
| 0 | 4 | Size of the next packet |
| 4 | 4 | Bits 0–22 video size; bits 23–30 frame count; bit 31 a coding-tool word follows |
| 8 | 4 | Unknown |
| 12 | 4 each | Per track: bits 0–22 audio size |

The stated video size is four bytes larger per audio track than the video data; FFmpeg subtracts them from the video, and the audio offsets then line up. A later track stated as 0 bytes takes the previous track's size. Video data follows the header, then each track's audio in order.

A frame count of 0 means one frame's worth of audio and no picture when there are audio tracks; with none, one picture is still read. Each track's audio is cut into `frameCount` slices of `size / frameCount` bytes rounded down to a whole `36 × channels` block (for every codec, as FFmpeg does); the last frame takes the rest. In each frame the picture comes first, then one slice per track.

### Video

If bit 31 is set and there is video, the first four bytes are the coding-tool word: bits 0–5 are quarter-sample motion, loop filter, adaptive transform, J-frames (IntraX8), top-left vector predictor and per-macroblock tables; bits 6–8 the slice count. Written as a WMV2 extension header (big-endian 32 bits), these flags go to bits 15 down to 10 and the slice count to bits 9–7; the frame rate and bit rate bits (31–16) stay 0. Only the first packet of the real files carries the word.

Each frame: a 4-byte header, `(header & 0x1FFFF) × 4 + 4` payload bytes, the picture's time as `header >> 17` milliseconds after the previous picture. The payload is WMV2 stored as little-endian 32-bit words; turning each word around gives WMV2's bitstream. A picture is a key frame when the top bit of its first byte (after the swap) is clear, i.e. a WMV2 intra picture.

## Mapping

- Stream 0: codec `WMV2`, the header's size, time base 1/1000, codec private data = a 40-byte `BITMAPINFOHEADER` (size 44, compression `WMV2`, 24 bits) followed by the rewritten 4-byte extension header from the first packet that carries one: the description AVI and Matroska keep for WMV2, which the existing WMV2 decoder reads and other muxers carry across. A later packet's word does not change the stream, matching FFmpeg, whose decoder reads its extension header once.
- Streams 1…n: one per track, codec = the numeric WAVE tag, time base 1/sample rate, codec private data = an 18-byte WAVEFORMATEX built from the descriptor (block align 36 × channels for ADPCM), name for 5.1 parts. ADPCM slices carry sample timestamps at 64 samples per block; PCM at bytes / (channels × bytes per sample); other tags carry none.
- Audio is not decoded: the package has no audio decoder contract, and nothing here decodes Xbox IMA ADPCM. The three 5.1 tracks are not interleaved (FFmpeg does not either).

## Damage

- Short header, missing signature, an impossible picture size, descriptors past the end, a bad track or a first packet ending inside the header: refused on open.
- A packet smaller than its header, or stating less video than its tracks' overhead or than its coding-tool word: refused when walked.
- A frame larger than the video left in its packet abandons the rest of that packet, and the walk goes on with the next one, as FFmpeg reads it (`logos2p.fmv` has one).
- A file cut short ends with the last complete frame or slice before the cut.

## Writer

`XmvWriter` writes version 4 with one WMV2 stream and at most one Xbox ADPCM or PCM track: each picture in a packet of its own (frame count 1), with the audio handed in after it until the next picture; the coding-tool word in the first picture's packet; pictures zero-padded to whole words and swapped. Timestamps are converted to milliseconds; a gap of more than 32767 ms, a picture over 512 KiB, more than one track (a later track stated empty would read as the previous track's size), and codecs other than WMV2 and WAVE tags `0x0069`/`0x0001` are refused. A WMV2 stream needs its extension header, which this package's encoder states.

## Validation

- Synthetic packets of several frames, audio slicing, audio-only packets, the repeated track size, the bit mapping, damage, writer round trips; FFmpeg decodes what the writer writes to the same pictures as this package's WMV2 decoder.
- Opt-in `XMV_SAMPLES`: every packet of every stream against `ffprobe -fflags +noparse+nofillin` (size, SHA-256, video timestamp and key flag) and every picture against FFmpeg's `yuv420p`. Measured with FFmpeg n9.1 on 16 public films (the three directories above plus the three dexvert logos): 7,841 packets and 3,728 pictures, all identical.
- Not verified: 5.1 ADPCM, WMA or other audio tags, versions 1 and 3, and playback on an Xbox of what the writer writes.
