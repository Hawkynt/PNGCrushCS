# Tiertex SEQ films

Sources: FFmpeg [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/tiertexseq.c) and [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/tiertexseqv.c) (Gregory Montoir, 2006; LGPL-2.1-or-later; sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/SEQ), [sample corpus](https://samples.ffmpeg.org/game-formats/tiertex_seq/). The films belong to the CD version of *Flashback*.

## Container

Chunks of 6144 bytes, 25 a second. Numbers are little-endian. Nothing names the format: the first chunk holds 256 zero bytes, then up to 30 u16 sizes of picture buffers, ended by a zero, then zeros.

| Chunk | Content |
| --- | --- |
| 0 | buffer sizes |
| 1 to 100 | lead-in: picture data only, nothing is shown or heard |
| 101 and up | 1/25 s each: sound, and perhaps a palette and picture data |

Every chunk but the first starts with 16 bytes:

| Offset | Type | Meaning | Real films |
| --- | --- | --- | --- |
| 0 | u16 | where the sound starts; 0 in the lead-in and, later, at the end of the film | 16 |
| 2 | u16 | where the palette starts; 0: none | 1780 with each picture |
| 4 | u8 | buffer shown in this chunk; 255: none | |
| 5 | 3 × u8 | buffers that the three pieces of picture data are added to; 255: none | |
| 8 | 3 × u16 | where the pieces start; 0: none | |
| 14 | u16 | where the last piece ends | |

```mermaid
flowchart LR
  S[slices in several chunks] --> B[buffer 0 to 29] --> P[picture, when a chunk shows the buffer] --> E[buffer empty again]
```

A piece ends where the next one starts. Pieces are added before the buffer is shown. Sound is 882 samples of signed 16-bit big-endian PCM, mono, 22050 Hz. The palette is 256 x 3 bytes of six bits.

A picture packet is, as in FFmpeg, a byte of flags (1: palette, 2: picture data), the palette and the picture data. The number of its buffer stays beside the packet, since the rule by which the game's own tool picked it is not known.

Given a real film, when its packets are written again, then the same file comes back: picture data lies as late as it can, filled from the last picture backward, and where a chunk holds pieces of two pictures, that of the later one comes first.

Given pictures at any times, when writing, then each is shown in the chunk nearest to its time, as the game's films do with pictures every 3 or 4 chunks. Two pictures in one chunk, so more than 25 a second, are refused. Refused too: more picture data than the chunks before it can bring, and sound that is not mono 16-bit PCM of 22050 Hz. Given no sound, the sound is silence, because FFmpeg ends a film at the first chunk without sound.

Given a damaged or cut chunk, when reading, then everything before it is read and the chunk is refused. A picture shown in the lead-in is refused; FFmpeg drops it.

## Pictures

Always 256x128 palette indices in blocks of 8x8, left to right and top to bottom. The data starts with 128 bytes of two-bit methods, lowest bits first, then the blocks follow:

| Method | Block |
| --- | --- |
| 0 | unchanged |
| 1 | first byte n below 128: n colors, then 64 indices into them, lowest bits first, each of 1 bit for n up to 2, 2 up to 4, 3 up to 8, 4 up to 16 and so on |
| 1 | first byte 129: runs by rows; 130: runs by columns |
| 2 | 64 colors |
| 3 | pairs of position (x + 8y, bit 7: last pair) and color |

Runs are signed nibbles, low one first, until 64 pixels are reached, filled up to a whole byte. Then their colors follow: one color for -n, which repeats n times, and n colors for n.

Six bits become eight by repeating the high ones. The picture before the first is color 0 throughout. Other first bytes above 127 are refused; FFmpeg leaves the block as it was, and no real film has them.

## Encoding

A chunk with sound and palette has 3596 bytes left for pictures. Given pictures that fit, when encoding, then they come back index for index, each block by its shortest method. Given more, blocks lose detail where it is seen least, until the picture fits what the chunks up to it can still bring. Its data starts after the 28th picture before it is shown, so fewer than 30 buffers are in use, and at most 177,591 bytes wait to be shown, as much as the buffers of `Intro.seq` hold. The two films above pass through the encoder without loss.

## Checked

With FFmpeg n9.1:

| Real film | Pictures | Pictures and sound here and by FFmpeg | Written again |
| --- | --- | --- | --- |
| `Intro.seq` | 328 | equal | same bytes |
| `Gameover.seq` | 21 | equal | same bytes |

Set `TIERTEX_SEQ_SAMPLES` to the directory of the samples to repeat the comparison. Films of other games by Tiertex were not at hand, nor was the game itself, so how it plays films written here is not known.
