# RL2 films

Sources: FFmpeg [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/rl2.c) and [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/rl2.c) (Sascha Sommer, 2008, LGPL-2.1-or-later; sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/RL2), [sample corpus](https://samples.ffmpeg.org/game-formats/voyeur-rl2/).

The 804-byte fixed header starts with FORM, followed by little-endian background length, RLV2 or RLV3, big-endian size of bytes after offset 16, little-endian frame count, method, sound flag, sample rate, channels and default audio samples per frame. The final 774 bytes are the decoder configuration: initial drawing offset (u16), color count (u32), and 768 RGB bytes. Only RLV3 includes the indicated compressed background immediately afterward. Three consecutive arrays of frame-count little-endian u32 values contain total chunk sizes, absolute offsets and audio sizes (low 16 bits). Audio precedes the coded picture. The upper audio-size bits are retained as opaque packet framing, not interpreted.

Given either signature, when probing, both FORM and the variant must match. Given a valid index, when walking it, expose 320x200 RL2 video (synthetic tag RL2V, id rl2) and optional unsigned 8-bit PCM (WAVE tag 1, id pcm_u8), without decoding. Video timestamps are frame ordinals, time base default samples / sample rate with audio, or 1103/11025 otherwise. Audio timestamps count samples per channel. Pictures are independently seekable because their background is fixed; a direct indexed frame read does not scan earlier payloads. Given a truncated payload, complete preceding packets remain available and an InvalidDataException identifies the bad packet. Invalid table extents or overlapping/backward chunks are rejected, without allocating from untrusted sizes.

Given supported streams and coded packets, when remuxing, retain the decoder configuration, variant, fixed header fields and audio table high bits, regenerate the chunk index and preserve payloads and implicit timestamps. Writer accepts one video and optional audio stream, audio packet immediately preceding its corresponding picture; unsupported timing, stream geometry or extra streams are rejected. The documented format has only a header palette, no separate palette-update chunks. CD-i format is undocumented.

Given a silent film at another rate than 11025/1103, when writing, state the rate in the sound fields: sound flag 1, one channel, sample rate and samples per frame in the ratio of the frame rate, and every audio size zero. Given sound fields but no audio at all, when reading, take the frame rate from them and expose no audio stream. FFmpeg shows such a film at the stated rate; whether the game plays it is not known. A rate whose reduced terms exceed 16 bits is refused.

## Pictures

320x200 palette indices, run-length coded; every picture stands for itself. The background is coded like a picture without a background, from offset 0.

```mermaid
flowchart TD
  A[start at the drawing offset] --> B[byte b]
  B -->|b < 0x80| C[one pixel of b]
  B -->|b >= 0x80| D[length n]
  D -->|n = 0| E[end of the picture]
  D -->|n > 0| F[n pixels of b AND 0x7F]
  C --> B
  F --> B
```

| | code 0 | codes 1-127 | pixels not reached |
| --- | --- | --- | --- |
| without a background | index 0 | index 1-127 | index 0 |
| over a background | the background stays | index 129-255 | the background stays |

Index 128 cannot be painted. Runs go on over line ends. Two of the three real films draw 1216 pixels past the last one; what lies past it is dropped. The color count is 128 in films without a background and 256 in the one with; it is not needed for decoding.

Given a picture that stops before its end code and before the last pixel, or a run without a length, when decoding, refuse it (FFmpeg shows what was drawn). Given an empty packet, show no picture. Given pictures of another size than 320x200, a configuration shorter than 774 bytes or a drawing offset of 64000 and more, refuse the stream.

Given a stream that brings its RL2 configuration, when encoding, keep it: the indices of its own pictures come back. Given no configuration, make the first picture the background, its 128 most frequent colors first, and give out the indices 129-255 as later pictures need them. No color is ever changed: more than 255 colors in the first picture, or more than 127 painted ones, are refused. Three equal pixels and more make a run, as in the real films. A film with a real background holds up to 255 colors; once it went through another format, the background is not told apart from what moves over it, and encoding it may be refused.

## Checked

| Real film | Pictures | Decoded here and by FFmpeg | Encoded again over its own configuration |
| --- | --- | --- | --- |
| `A1100100.RL2` | 53 | equal | same bytes up to the last pixel |
| `A2050100.RL2` | 913 | equal | same indices |
| `Z4915300.RL2` (background) | 108 | equal | same bytes up to the last pixel |

The reference film `Z4915300.avi` beside the samples leaves the rows above the drawing offset black, where FFmpeg and the wiki copy the background; the rows below are equal. Set `RL2_SAMPLES` to the directory of the samples to repeat the comparison.
