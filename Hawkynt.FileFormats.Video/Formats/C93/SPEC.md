# Interplay C93 container

Films of *Cyberia* (Interplay, 1994). Sources: [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/c93.c) and
[VOC packet reader](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/voc_packet.c) (LGPL-2.1-or-later), MultimediaWiki on
[C93](https://wiki.multimedia.cx/index.php/C93) and [Creative Voice](https://wiki.multimedia.cx/index.php/Creative_Voice).
The coding of the pictures is in [C93.md](../../Codecs/C93.md).

## Layout

```mermaid
flowchart LR
  I["Index<br/>512 records, 2,048 bytes"] --> B1["Block 1"] --> B2["Block 2"] --> Bn["..."]
  B1 --- T["32 offsets"] --> P["Pictures"]
  P --- F["video · palette · sound"]
```

All integers are little endian. A sector is 2,048 bytes.

| Part | Field | Type | Meaning |
| --- | --- | --- | --- |
| Index record | sector | u16 | where the block begins; the first is 1, and each follows the one before |
| | sectors | u8 | length of the block; 0 ends the index |
| | pictures | u8 | 1 to 32 |
| Block | offsets | 32 × u32 | start of each picture, from the start of the block; increasing, 128 or more; unused ones have no meaning |
| Picture | video | u16 length, bytes | coded tiles; bytes may be left over behind the last tile |
| | palette | u16 length, bytes | nothing, or 768 bytes, 256 RGB colours of 8 bits |
| | sound | u16 length, bytes | nothing, or a complete Creative Voice file |

The rest of a block's last sector has no meaning. Pictures are 320×192 indexed pixels at 25/2 a second.
The palette belongs to its own picture and stays until the next one.

## Packets

- Video packets are a flag byte (1: has a palette, 2: first picture), the video field, and the palette. Only the first picture stands alone.
- Sound is 8 or 16-bit PCM where every sound field holds one and the same format. The Voice blocks for sound (1), continuation (2),
  marker (4), text (5), extended (8) and new sound (9) are read, and the samples of one field are joined. The packet keeps the whole
  field as container-private data.
- If any field holds something else (silence, repeat loops, compressed sound, a change of format), the whole stream is given as `VOC ` files.

## Behaviour

- Given a cut or damaged film, pictures before the damage are read, and then `InvalidDataException` is thrown.
- Given packets of a C93 film, the writer keeps every field. A block holds eleven pictures and ends early before a picture with sound
  if it has eight. This gives the blocks of the game's films again. Longer blocks are used only if the film needs more than 512.
- Given other PCM, the writer cuts it to the blocks and stores it with the first picture of each. If that exceeds 65,535 bytes, every picture
  carries its own. Voice block 1 is used where it can state the format (8 bits, mono, 1,000,000 / n Hz), else block 9.
- Given sound that lasts over 0.88 s longer or shorter than the pictures, or a film over 512 blocks or 65,535 sectors, the writer refuses.

## Checked

- 12 real films with 8,574 pictures, two of them variants of `finmus.c93`: pictures and sound as FFmpeg n9.1 decodes them.
- In `finmus.c93` and its variants 208 pictures have left-over bytes behind the last tile, three of them with a palette. FFmpeg reads those palettes from the
  left-over bytes, so 208 pictures get wrong colours there. Without the bytes FFmpeg shows all pictures as this reader does.
- 11 films have the same index when written again; `map7d.c93` has one unused sector, which is not written.
- FFmpeg recognises a film only from four blocks on. Shorter ones need `-f c93`.
- Not known: whether the game plays films written here.
