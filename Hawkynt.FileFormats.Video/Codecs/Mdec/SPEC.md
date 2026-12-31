# Sony PlayStation MDEC

Pictures for the console's motion decoder: MPEG-1-like intra pictures without any prediction. They come in
`.str` films (CD-XA sectors, codec `MDEC`) and in `mTCD` chunks of Electronic Arts films (`.dct`).

## Sources

* FFmpeg `libavcodec/mdec.c` (LGPL-2.1-or-later): versions 1 to 3, converted (rung 1).
* Michael Sabin, *PlayStation 1 STR format* 1.20 (MIT): version 0, IKI, the camera data and the word that counts the codes.
* ISO/IEC 11172-2 Tables B.12, B.13 and B.14: the codewords.
* jPSXdec was run as an oracle only; nothing of it is in the code.

## Picture

```mermaid
flowchart LR
  H[header, 8 bytes] --> M1[macroblock 0,0] --> M2[macroblock 0,1] --> D[… down each column, then the next column] --> E[end of picture]
  M1 --- B[Cr, Cb, Y top left, Y top right, Y bottom left, Y bottom right]
  B --- C[DC · run and level … · end of block]
```

| Offset | Size | Versions 1 to 3 | Lain (version 0) | IKI |
| ---: | ---: | --- | --- | --- |
| 0 | 2 | codes for the motion decoder, in words of 32 bits, up to a multiple of 32 | luma scale, chroma scale (one byte each) | number of codes |
| 2 | 2 | `0x3800` | `0x3800`, or the picture's number | `0x3800` |
| 4 | 2 | quantiser scale, 0 to 63 | number of codes | width |
| 6 | 2 | version | 0 | height |
| 8 | | bitstream | bitstream | size *n* of the block starts (2 bytes), block starts, bitstream |

* Numbers are little-endian. The bitstream is read from little-endian 16-bit words, most significant bit first; Lain's is read byte by byte.
* 4:2:0, full-range BT.601. Sizes that are no multiple of 16 are cut from the next larger one; the size is the container's.
* Version 1 is version 2 under another number.
* Some films of *Final Fantasy VII* have 40 bytes in front of the header. They are skipped where `0x3800` stands at 42 and not at 2.

## DC

* Versions 0, 1 and 2: ten bits, signed.
* Version 3: the difference to the last block of the same component (Cr, Cb, Y), starting at 0, in units of four. Tables B.12 (luma) and B.13 (chroma) give its number of bits.
* IKI: a 16-bit word for each block, quantiser scale in the upper six bits and DC in the lower ten. All high bytes come first, then all low bytes, packed: a flag byte says for eight items, lowest bit first, whether each is a byte (0) or a copy (1). A copy is a length less three, then a distance less one in seven bits, or in fifteen if the top bit is set.

## AC

* Versions 1 to 3 and IKI: the codewords of Table B.14, sign behind them; `10` ends the block. The escape `000001` is followed by six bits of run and ten bits of signed level.
* Lain: the same codewords stand for other runs and levels (`MdecTables.cs`). An escaped level has eight bits, or sixteen as MPEG-1 writes it.
* An escape may state a level of zero, which takes a place and nothing else. FFmpeg makes it −1 there.
* A block that runs past 64 coefficients, an unknown codeword and a bitstream that ends early are refused.

## Reconstruction

* DC: `2 × DC + 1024`. AC: `level × scale × matrix / 8`, cut towards zero, with the MPEG-1 intra matrix, in zigzag order.
* FFmpeg makes the value of an escaped level odd (`(v − 1) | 1`), and so does this decoder; the console does not. The difference is one eighth of a sample at most.
* Inverse transform: FFmpeg's `simple_idct`.

## Encoder

* Version 2. Every block states DC and codewords, an escape where no codeword exists; behind the last block come `0111111111` and zeros up to a multiple of four bytes. DC 511 is that end mark and is never written.
* A picture up to 640x512 gets the finest scale that fits seven eighths of what the drive delivers at double speed (150 sectors a second, 2016 bytes each); the last eighth is left for sound. A picture too busy for it is written at scale 63.
* A larger picture, which no console plays, is written at scale 2.

## STR container

* Sectors count as video by `0x80010160` alone; the fields behind the picture size may be empty (*Final Fantasy VII*).
* IKI sectors count through the CD-XA channels and are read as one film. They are told by the picture size stated twice.
* No field states the frame rate. It is the drive's speed divided by the sectors a picture takes: the fraction with the smallest denominator that is right to one sector over the whole film. The speed is 150 sectors a second, or 75 where the distance of the sound sectors says so. FFmpeg gives every film 15 a second.
* A repeated picture number does not stop time: the timestamp goes on by one.
* The writer fills up with empty sectors so that the film plays at its rate, for pauses of up to ten seconds.

## Verification (2026-12-31)

| Films | Oracle | Result |
| --- | --- | --- |
| 7 `.str` of versions 2 and 3 (3,339 pictures), 3 `.dct` of *Need for Speed II* (1,848) | FFmpeg n9.1 | every sample equal |
| 4 `.str` of versions 2 and 3, *Lain*, *Final Fantasy VII*, an IKI film (3,019 pictures) | jPSXdec 2.1, codes for the motion decoder | every code equal |
| 6 of these encoded anew (749 pictures), as `.str` and `.dct` | FFmpeg n9.1 | every sample as decoded here |

FFmpeg reads neither Lain, IKI nor the pictures with 40 bytes in front. No other film of *Lain* was at hand, so
the pictures that have their number in place of `0x3800` are read as described and not verified.
