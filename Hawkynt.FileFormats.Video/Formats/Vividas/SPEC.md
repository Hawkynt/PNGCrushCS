# Vividas VIV

Source: FFmpeg's `libavformat/vividas.c` and `libavcodec/vorbis_parser.c` (LGPL-2.1-or-later, rung 1, see THIRD-PARTY-NOTICE.FFmpeg-Vividas.txt). There is no published specification. Fields FFmpeg skips were copied from real files (casinoroyale_210, TheSecretTrailer_low, SP3_700, 5029_paramount_en_720).

## Numbers and obfuscation

Variable-length numbers are 7 bits per byte, most significant first, continuation in the top bit. A 187-byte key block in the file header yields a 32-bit key through FFmpeg's bit table. Blocks are XORed with a keystream whose n-th 32-bit word is `key × (n + 1)` (little endian), a run counting bytes from its start.

## Layout

`vividas03`, varlen header length, track count (1), zero-terminated name, the key block, u32 "extra" (bytes of the track header and index blocks), then header blocks (type 22 gives a description key and size; type 15 is skipped). The encrypted track header and index follow (one keystream run, the index continuing the track header's position), each a varlen size plus body:

- track header: groups, a `2` block with one video track (frame time, time base, frame count, width, height), a `4` block with zero or one audio track (codec bytes, channels, rate, a name, and optionally a `19` block with the three Vorbis headers);
- index: `0x0C`, block count, then per sample block its size and packet count.

Sample blocks (`SB`, each its own keystream run): varlen size, `0x01`, varlen first packet number, an entry table, `0` and `0x00`, the entries. An entry with flag 1 is a picture (varlen size, data). An entry with flag 0 is a picture plus sound: varlen picture size, varlen sound length, the picture, then (start, PCM bytes) pairs ending at a zero start, then the sound bytes split at the starts.

## Reading

Video: `VP62` (bottom-up VP6), PTS = first packet of the block + entry, key when bit 7 of the first byte is clear. Audio: Vorbis, laced headers as codec private data, PTS = running sample count, duration = PCM bytes / 2 / channels. Seeking goes by sample block.

## Writing

One VP60/61/62 video (VP6F is refused: it is coded top-down) and an optional Vorbis audio. Video timestamps must count pictures. A sample block opens at each VP6 key picture (at most 250 entries); each sound goes with the latest picture, at most 98 per entry. Fixed keys (0x9E3779B9 for the file, 0x7F4A7C15 for the description) keep output reproducible; the key block is filler with the key planted. No type-15 block is written.

## Verification

`VividasContainerTests.VerifyWriterWithFFmpeg` writes VP62 from the VP6 encoder with libvorbis sound and checks FFmpeg demuxes the same video packets (pts, size, key) and audio packet sizes and decodes every picture. Locally (`VIVIDAS_SAMPLES`) the four real files above were compared with ffprobe.
