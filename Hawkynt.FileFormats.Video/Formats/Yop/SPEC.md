# Psygnosis YOP films

Sources: FFmpeg [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/yop.c) and [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/yop.c) (Mohamed Naufal Basheer, 2010; Thomas P. Higdon, 2009; LGPL-2.1-or-later; sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Psygnosis_YOP), [sample corpus](https://samples.ffmpeg.org/game-formats/yop/). The films belong to *The City of Lost Children*.

## Container

A header sector of 2048 bytes, then blocks of one size, one for each picture. Numbers are little-endian.

| Header | Type | Meaning | Real films |
| --- | --- | --- | --- |
| 0 | 2 bytes | `YO` | |
| 2 | 2 × u8 | perhaps a version; below 10 | 1, 0 |
| 4 | u16 | pictures | |
| 6 | u8 | pictures per second | 12 |
| 7 | u8 | sectors of 2048 bytes in a block | 22 |
| 8 | 2 × u16 | width and height, both even | 580, 174 |
| 12 | u8 | colors each picture brings | 120 |
| 13 | u8 | first index of pictures 0, 2, 4 … | 16 |
| 14 | u8 | first index of pictures 1, 3, 5 … | 136 |
| 15 | 3 bytes | unused | 0 |
| 18 | u16 | size of a sound block, 920 or more | 1024 |
| 20 | u16 | bytes of it that are played | 920 |
| 22 | | zero up to 2048 | |

```mermaid
flowchart LR
  L[u32: bytes of the picture] --> P[palette: colors x 3 bytes, six bits each] --> S[sound block] --> V[picture] --> F[0xFF up to the end of the block]
```

What the sound block holds past the played bytes is unknown; it is kept with the sound packet. FFmpeg shows the pictures twice as high as they are stored (pixel aspect 1:2); the header does not say so, and the reader does not either.

A picture packet is the palette and the picture, without sound and padding. Its first four bytes are 0 or 1 for an even or odd picture and three zeros, in place of the length; FFmpeg's packets have the same parity byte.

Given a real film, when its packets are written again, then the same file comes back. Given pictures without sound, when writing, then the sound blocks are zero and the field at 20 is 0; given that 0, when reading, then no sound stream is offered. FFmpeg ignores the field and plays silence. Given a picture longer than the blocks of the header, all blocks grow; beyond 255 sectors the film is refused. Refused as well: frame rates that are not 1 to 255 whole pictures a second, odd sizes, a film that starts with an odd picture, and sound that is missing for some picture.

Given a file that ends within a block, when reading, then the pictures before it are read and the cut one is refused.

## Pictures

Blocks of 2x2 palette indices from left to right and top to bottom. Each starts with a tag of four bits. Tags take the high half of a byte first and then the low half of the same byte, while the colors, whole bytes, follow in between.

| Tag | Pixels | Tag | Pixels | Tag | Pixels | Tag | Pixels |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 0 | `abcd` | 4 | `abac` | 8 | `aabc` | 12 | `aaab` |
| 1 | `abca` | 5 | `abaa` | 9 | `aaba` | 13 | `aaaa` |
| 2 | `abcb` | 6 | `abab` | 10 | `abba` | 14 | `abbb` |
| 3 | `abcc` | 7 | `abbc` | 11 | `aabb` | 15 | copy |

The pixels are top left, top right, bottom left, bottom right; as many colors follow as the tag has different letters. After tag 15 another tag says where in the same picture the block is copied from, in pixels to the right and down:

| 0-3 | 4-7 | 8-11 | 12-15 |
| --- | --- | --- | --- |
| -4,-4 · -2,-4 · 0,-4 · 2,-4 | -4,-2 · -4,0 · -3,-3 · -1,-3 | 1,-3 · 3,-3 · -3,-1 · -2,-2 | 0,-2 · 2,-2 · 4,-2 · -2,0 |

Every picture stands for itself, apart from the palette: it sets only its own range, and the rest stays as it was, black at the start. In the real films pictures use their own range and index 0 only. Six bits become eight by repeating the high ones, as in FFmpeg. A copy from outside the picture is refused; FFmpeg refuses it only above the first line.

Given the configuration of a film, when its pictures are encoded, then the index ranges stay and the film's own pictures come back byte for byte. Given none, each picture gets up to 255 colors from index 1 on; pictures with more colors, or with colors that six bits do not hold, are approximated. Whether the game itself plays such a film is not known.

## Sound

Mono IMA ADPCM of 22050 Hz, high nibble first, without headers; predictor and step index start at 0 and run through the whole film. The 1840 samples of a block last a little longer than a picture at 12 per second. `YopAdpcmCodec` decodes and encodes it.

## Checked

With FFmpeg n9.1 on the three complete films:

| Real film | Pictures | Pictures and sound here and by FFmpeg | Encoded again over its own configuration | Written again |
| --- | --- | --- | --- | --- |
| `CIMOVI00.YOP` | 50 | equal | same bytes | same bytes |
| `CIMOVI01.YOP` | 96 | equal | same bytes | same bytes |
| `CIMOVI03.YOP` | 199 | equal | same bytes | same bytes |

The reference film `CIMOVI01.avi` beside them has the same pictures without the two low bits of each color, and leaves two pictures out; its sound is the same for the first seven blocks and then differs from FFmpeg's. Set `YOP_SAMPLES` to the directory of the samples to repeat the comparison.
