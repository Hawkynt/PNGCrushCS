# Wing Commander III films (Origin MVE, Xan pictures)

Sources: FFmpeg [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/wc3movie.c) and [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/xan.c) (The FFmpeg project, 2003; decoder by Mario Brito and Mike Melanson; LGPL-2.1-or-later; sourcing rung 1), MultimediaWiki on the [container](https://wiki.multimedia.cx/index.php/Wing_Commander_III_MVE) and the [pictures](https://wiki.multimedia.cx/index.php/Wing_Commander_III_MVE_Video_Codec), [sample corpus](https://samples.ffmpeg.org/game-formats/wc3-mve/). Interplay MVE has the same extension and nothing else in common; the content decides.

## Container

An IFF `FORM` of type `MOVE`. Chunks are a name of four letters, a big-endian u32 size and the data, filled up with a zero to an even length. Numbers inside the data are little-endian.

```mermaid
flowchart LR
  F[FORM size MOVE] --> C[_PC_] --> S[SOND] --> P[PALT ...] --> I[INDX] --> B[BRCH] --> H[SHOT] --> V[VGA] --> A[AUDI]
  A -- next picture --> V
  A -- next shot --> H
  A -- next branch --> B
```

| Chunk | Bytes | Meaning |
| --- | --- | --- |
| `_PC_` | 12 | 1, 0, number of palettes, each u32 |
| `SOND` | 4 | 3 in every known film; meaning unknown |
| `BNAM` | any | name of the film; optional, seen behind `INDX` |
| `SIZE` | 8 | width and height, each u32; optional, otherwise 320x165 |
| `PALT` | 768 | a palette, see below |
| `INDX` | 4 for each branch | where in the file each `BRCH` is |
| `BRCH` | 0 | a branch begins, which the game may jump to |
| `SHOT` | 4 | u32 number of the palette for the pictures that follow |
| `VGA ` | any | a picture |
| `AUDI` | 2940 | 1,470 samples of sound, 16 bits, mono, 22,050 Hz; some films have a few shorter ones |
| `TEXT` | any | subtitle in English, German and French: for each a byte with the length, then the text in the DOS code page with a zero |

Pictures and sound alternate, 15 a second. No known film has `SIZE`; FFmpeg reads it as above, the wiki calls it big-endian. The variant for the 3DO console (`3DO_` in place of `_PC_`) is refused by name.

| Stream | Packet | Time base |
| --- | --- | --- |
| 0, pictures | the `SHOT` chunk, if one comes before the picture, and the `VGA ` chunk | 1/15 |
| 1, sound | the data of `AUDI`; number *n* begins with picture *n* | 1/22050 |
| next, subtitles | the data of `TEXT` | 1/15 |

The palettes are the codec configuration, 768 bytes each. FFmpeg puts them into the first packet instead; the decoder here takes `PALT` chunks there too, and the writer moves them to the header.

- Given a complete film, when its packets are written again, then the same file comes back. Branches are kept with the packet behind them.
- Given a silent film, when writing, then the sound is silence: FFmpeg counts time by `AUDI` chunks.
- Given sound in packets of another size, when writing, then it is cut anew; it has to follow on without gaps. What is longer than the pictures stays behind them.
- Given another rate than 15 pictures a second, more than 256 palettes or other sound, when writing, then the film is refused.
- Given a file that is cut off or has an unknown chunk, when reading, then everything before that place is read and the rest refused.

## Palettes

Each byte of a palette is a color component rotated right by two bits; rotated back, it goes through a gamma curve of about `256 * (v / 256) ^ 0.8`, ending at 253. The table is that of the decoder. Components of other pictures go to the nearest of its 233 values.

## Pictures

A picture starts with four u16 offsets from its own start: codes, sizes, vectors, colors. An offset of 0 says that the picture has none of these.

**Codes.** A byte *N*, 22 in every film, then a table of 2*N* bytes, then bits, the lowest of each byte first. A node *n* goes to `table[n - 23]` on 0 and to `table[n - 23 + N]` on 1; the root is *N* + 22. Values below 22 are codes, 22 ends the picture, and higher ones are nodes.

| Code | Pixels | What they are |
| --- | --- | --- |
| 0 | none | the next run is of the other kind |
| 1-8 | 1-8 | unchanged from the picture before, or new from the colors |
| 9, 10, 11 | u8, u16, u24 of the sizes, big-endian | the same |
| 12-18 | 2-8 | moved from the picture before, by the next vector |
| 19, 20, 21 | u8, u16, u24 of the sizes, big-endian | the same |

Runs go through the picture line after line. Unchanged and new runs take turns, starting with unchanged; after a moved run the next one is unchanged again. A vector is a byte: the signed high half counts pixels to the right, the signed low half lines down. It says where the run starts in the picture before; the run may go on over the end of a line.

**Colors.** A first byte of 2 says that the rest is packed; otherwise the rest is the palette indices themselves.

| First byte | Further bytes | First copied from the input | Then repeated from the output |
| --- | --- | --- | --- |
| `0ddlllcc` | `dddddddd` | c | l + 3, from d + 1 back |
| `10llllll` | `ccdddddd dddddddd` | c | l + 4, from d + 1 back |
| `110dllcc` | `dddddddd dddddddd llllllll` | c | l + 5, from d + 1 back |
| `111ccccc`, up to `FB` | | 4c + 4 | |
| `111111cc` | | c | end |

Given the first picture of a shot, then it has new pixels only, in every known film; it is a key picture. Given a vector that leaves the picture before, a run past the end, codes that end too early or pixels that are missing, when decoding, then the picture is refused. FFmpeg passes over some of these and shows what its buffer holds.

**Encoding.** Runs are chosen by their estimated cost over the whole picture, among unchanged, moved by any vector, and new. A picture keeps its indices where a palette already in use shows its colors exactly. Otherwise the palette in use takes up the colors it lacks, if it has room for all of them. If not, the picture starts a shot with a palette of its own, unless an older palette comes within twice the error of that one. After 256 palettes the closest is used.

## Checked

With FFmpeg n9.1, pictures, times and sound of every film:

| Real film | Pictures | Shots | Here and by FFmpeg | Written again |
| --- | --- | --- | --- | --- |
| `SC_32-part.MVE` | 35 | 1 | equal | same packets; the sample is the start of a longer film |
| `wc3-ffmpeg-regression-sample.mve` | 2 | 1 | equal | same packets; likewise |
| `wc3-arrest.mve` | 1,022 | 11 | equal | same bytes |
| `wc3-chewed-out.mve` | 972 | 15 | equal | same bytes |
| `wc3-successful-mission.mve` | 713 | 11 | equal | same bytes |
| `wc3-wingman-select.mve` | 651 | 10 | equal | same bytes |
| `wc3promo.mve` | 2,451 | 40 | equal | same bytes |

The first 250 pictures of each, encoded again over the palettes of the film or from plain RGB, look the same here and in FFmpeg and take 8 to 31 % less room than in the film. Not checked: `SIZE` against a film of the game, and whether the game itself plays films written here.

Set `WC3_MVE_SAMPLES` to the directory of the films to repeat the comparison.
