# IBM PhotoMotion films, also known as American Laser Games MM

Sources: FFmpeg [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mm.c) and [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mmvideo.c) (Peter Ross, 2006 and 2008; LGPL-2.1-or-later; sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/IBM_PhotoMotion), [films of the games](https://samples.ffmpeg.org/game-formats/alg-mm/), films of 1991 on the discs [*Time Man of the Year*](https://archive.org/details/Time_Man_of_the_Year_Compact_Publishing_3YX-Disc-1_Compact_Publishing_1993) and [IBM *ACD 101*](https://archive.org/details/ibmultimediacd-roms).

Numbers are little-endian. A film is a row of chunks: u16 type, u32 length of the data, data.

```mermaid
flowchart LR
  H[header 0x00] --> S[a few sound chunks] --> P[palette 0x31] --> V[pictures and sound in turn]
  V -. joined films .-> H
```

## Chunks

| Type | Data | Seen in real films |
| --- | --- | --- |
| 0x00 | header | yes |
| 0x02 | picture, raw | yes |
| 0x04 | picture, one mask | no |
| 0x05 | picture, strips | yes |
| 0x08, 0x0C, 0x0E | picture, runs: full, half width, half size | yes |
| 0x0D, 0x0F | picture, strips: half width, half size | yes |
| 0x10-0x13 | other sound; coding not established | no |
| 0x14 | Digispeech sound beside that of 0x15; coding not established | yes |
| 0x15 | sound: mono unsigned 8-bit samples, 8000 Hz | yes |
| 0x16 | sound: the same, 11025 Hz | no |
| 0x30 | palette of 256 colors | no |
| 0x31 | u16 first index, u16 count, colors | yes |

A color is red, green, blue, six bits each; eight-bit values are four times as much, as in FFmpeg. Colors nobody set are black.

| Header | Type | Meaning | Films of 1991 | Later films |
| --- | --- | --- | --- | --- |
| 0 | u16 | | 18 or 20 | number of pictures |
| 2 | u16 | pictures per second | 10 | 10 |
| 4 | u16 | VGA mode | 0x13 | 0x13 |
| 6 | 2 × u16 | width and height, even | 144, 90 | 256, 160 or 298, 186 |
| 10 | u16 each | the chunk types of the film, up to the end | 0x14, 0x15, 0, 2, 32, 32, 32, 5 | 2, 5, 0x0C, 0x0D, 0x0E, 0x0F, 0x15 |

The header has 22 bytes, or 24 or 26 with sound. A film may be several joined ones: later headers change nothing, only the palette behind them counts.

## Pictures

All but the raw one are drawn over the picture before. A cell is a pixel, two side by side at half width, or two by two at half size; it takes one color.

- **Raw**: width × height indices, row by row.
- **Runs**: cells from left to right, row by row. A byte from 0x80 on is the color of one cell. A lower one plus 2 is the length of a run, whose color follows; color 0 leaves what was there. A run ends within its row. What the data does not reach stays.
- **Strips**: u16 length of the list, the list, then the colors. An entry of the list is a byte with the number of mask bytes, 0 to 127, and a byte with the position in pixels; bit 7 of the first adds 256 to the second. The mask bytes follow, high bit first: each bit set takes the next color. Then the next row of cells begins. Without mask bytes the second byte is a number of pixel rows to skip. Bits past the right edge take no color.
- **One mask**: a bit for each pixel, every row starting a new byte; then the colors of the bits set.

FFmpeg does not read types 0x04, 0x16 and 0x30, and takes only 16 bits of a chunk's length.

## Packets

Given a film, when it is read, then a picture packet is the palettes before it and the picture, both with type and length, and a sound packet is the samples alone. Chunks without a meaning here, Digispeech and later headers among them, stay with the packet they precede, and with the stream behind the last one; written again, every known film comes back byte for byte. Saving as another format leaves them out.

Given a cut film, when it is read, then everything whole before the cut comes out and the cut is reported.

Key frames are the first picture and raw pictures with a palette of their own. Runs are none: color 0 shows the picture before.

Given pictures from elsewhere, when a film is written, then the later header is used, sound goes into chunks of at most 1024 bytes, and each picture takes the shortest coding that says it exactly. Refused are pictures beyond 320x200 or with odd sides, other than 1 to 60 whole pictures a second, and sound that is not mono, 8 bits, 8000 or 11025 Hz. Pictures of more than 256 colors, or with colors that six bits do not hold, are approximated.
