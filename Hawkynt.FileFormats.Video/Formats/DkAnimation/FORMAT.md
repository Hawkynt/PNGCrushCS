# DK Animation (.ani)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/DK_Animation): background-dependent indexed dirty rectangles, PCM, chunk cadence and image lead-in.
- [Librempeg demuxer](https://github.com/librempeg/librempeg/blob/master/libavformat/dkanim.c): GPL-3.0-or-later, rung 2, behavioral specification only; no source translated.
- [NihAV game tool](https://nihav.org/game_tool.html): independent GPL-3.0 playback oracle used for the fresh fixtures below.
- [Public ANI sample directory](https://sembiance.com/fileFormatSamples/video/dkAnimation/): 15 listed files; bytes and matching backgrounds not retrieved.
- [ADPCM variant report](https://reshax.com/topic/978-dk-animation-ani-dk-childrens-encyclopedia/): longer WAVE format header, potentially inaccurate declared chunk count.

No license-compatible implementation was found. All numeric fields are little-endian.

## Wire layout

File preamble: 16-bit marker 1 at 0, declared chunk count at 2, reserved word at 4, chunk rate at 6, image offset multiplier at 8, WAVE format length at 10 (16-bit, followed by reserved word at 12). WAVE format starts at 14 and is at least 16 bytes: format tag, channels, sample rate, average byte rate, block alignment, coded bits, optional extension bytes. Tags 1 and 2 denote PCM and Microsoft ADPCM. First chunk starts at 14 plus format length.

Each chunk is 28 header bytes, followed by audio then compressed rectangle bytes. Marker 1 at 0; audio byte count (32-bit) at 2; four 16-bit rectangle coordinates at 6; two 32-bit image sizes at 14 and 18; six ASCII bytes funky! at 22. The LE u32 at 14 is the decoded rectangle size including the odd-width pad byte on each row. The LE u32 at 18 is the stored video payload size, as demonstrated by NihAV decoding and the Librempeg packet walk. No chunk padding or index. Probe the computed first chunk signature rather than assuming offset 52 (PCM only).

## Demux contract

- Given a valid preamble, expose video stream 0 (dkanim, tag DKAN) and audio stream 1 (WAVE tag retained as codec tag and full WAVE format bytes as codec private data). Canvas dimensions are unknown without the background; no inferred dimensions from dirty rectangles.
- Given a complete chunk, yield non-empty audio bytes then the video rectangle bytes, including an empty video packet for a hold tick. Preserve the 12-byte rectangle and first image size as video packet container private data. No payload decoding. Both timestamps use the physical chunk clock (1/chunk rate); this is not a claim of playback synchronization. Retain the image lead-in multiplier in the file header private data. ADPCM chunks may end within a block; no padding or invented PCM sample counts.
- Given a bad signature or truncated chunk, reject it with InvalidDataException; yield earlier complete chunks unchanged. Walk to physical EOF rather than trusting the count. No allocation based on declared payload size.
- Given an explicitly supplied background, retain its bytes as video codec private data; ANI alone cannot supply its palette or dimensions. Automatic background lookup, palette expansion and RLE decoding are not part of this demux implementation.
- No production muxer: issue #1246 explicitly identifies the game format as read-only. The test fixture constructs only minimal structural examples. Fresh-file oracle verification is documented below. The external background supplies the palette. No in-band palette records have been identified.

## Fresh authoring profile

The animation and the background image form one presentation. Use one palette across the sequence, initialize the canvas from the chosen background, and compute each changed rectangle against the preceding displayed canvas. Coordinates are top-left inclusive and bottom-right exclusive. Preserve pixels outside the rectangle. Use four zero coordinates and two zero image sizes to hold the picture. The tested reader also accepts a flagged hold with bit 14 in the left coordinate and the same zero sizes.

Each coded row contains the dirty width rounded up to an even byte count. Repeat the last visible sample for the extra column when the width is odd. Flatten these padded rows in raster order and scan the block for literal and repeating runs. A control byte from 1 to 127 repeats its following index that many times. A control byte from 129 to 255 copies its low seven bits' worth of following literal indices. Runs can cross rows and consume the pad positions. Split at 127 elements and omit zero-length runs. Write the actual token byte count at chunk offset 18 and the full pad-inclusive decoded length at 14. Audio bytes directly precede the token stream. A complete chunk has no external alignment pad.

For independent playback with NihAV 0.6.0, use a same-stem `.dib` or `.bmp` file with a BMP file header, 40-byte BITMAPINFOHEADER and positive dimensions. The tested background is 8-bit BI_RLE8, whose rows are bottom up. Its palette entries are B,G,R,reserved. The reader bounds the background to 1024 × 768. Other companions, including PNG and GIF, are reported in original material and require native verification. Keep the companion filename and exact palette on a native repack.

Use preamble marker 1, an accurate physical chunk count, reserved words zero, and chunk rate from 1 through 60 for the NihAV profile. The multiplier is a separate timing field. The source description gives an authored image lead-in of `chunk rate * multiplier` ticks, with audio-only chunks preceding the first picture and image-only chunks after the audio ends. NihAV decodes picture updates by physical chunk order, independently of this field. Variants with multipliers 0, 2 and 5 produced the same pictures in the oracle. Preserve the existing multiplier, chunk order, declared count and unknown header bytes when repacking. Full original-player scheduling requires a native playback comparison.

### Audio choices

- Video-only uses a 16-byte all-zero WAVE format and zero audio lengths. NihAV exposes just the pictures. Librempeg's header reader requires positive audio format parameters, so use PCM when targeting it.
- PCM tag 1 uses a 16-byte WAVE format, one or two channels, and unsigned 8-bit or signed little-endian 16-bit samples. Set block alignment to bytes per interleaved sample frame and average byte rate to sample rate times block alignment. For synchronous fresh audio, distribute whole sample frames across chunks using differences of `floor(tick * sampleRate / chunkRate)`. For the native lead-in profile preserve the independent audio and picture schedules.
- Microsoft ADPCM tag 2 uses 4 coded bits per sample and a Microsoft ADPCM WAVE extension. The extension begins with u16 size, u16 samples per block, u16 coefficient-pair count, and signed LE i16 coefficient pairs. Set extension size to `4 + 4*pairCount` and the enclosing WAVE length to `18 + extensionSize`. The usual seven pairs are `(256,0), (512,-256), (0,0), (192,64), (240,0), (460,-208), (392,-232)`. The block header stores one predictor byte per channel, then LE delta, newer seed and older seed, grouping each field by channel. Mono packs consecutive residual nibbles high then low, and stereo packs left high and right low. Split blocks at audio chunk starts. NihAV decoded a short last block containing a complete header and fewer residual bytes without padding or carrying bytes into the next chunk. Preserve such boundaries during remux.

## Independent fixtures

Use an 8 × 4 background with top-down rows filled with indices 10, 11, 12 and 13, respectively. Palette entry i is `(i, 3*i mod 256, 255-i)`. Encode the bottom-up BMP rows with one encoded run per row and an end-of-line escape. Add an end-of-bitmap escape. Use a zero-resolution BITMAPINFOHEADER with 256 used colors and zero important colors. The companion DIB SHA-256 is `6ddc07cb377c06f25767bdd2424422c127da7726d6c2ad67d999f21af0fabf20`.

Use three chunks at 25 ticks/s and multiplier 2. The first draws rectangle (1,1,6,3) with padded size 12 and token bytes `04 33 84 44 44 51 52 04 53`. The second holds with rectangle (0x4000,0,0,0) and both image sizes zero. The third draws (0,0,2,1) with size 2 and tokens `82 81 82`. Put silent audio in the first two chunks. For PCM use 320 sample frames per chunk at 8000 Hz with the appropriate 128 or 0 silence value. For ADPCM use block alignment `7*channels + 4`, `2 + 8/channels` samples per block, and 8000 Hz, with average bytes per second rounded downward. Use predictor index zero, delta 16, both seeds zero, and zero residual bytes. The first chunk has two four-byte residual payloads and the second has four-byte and one-byte residual payloads.

| Audio | ANI bytes | ANI SHA-256 | Decoded sample frames |
| --- | ---: | --- | ---: |
| PCM mono 8-bit | 766 | `f0ba8d458c99ed70cf79d1844d44407b37e80132975cc2c6da0dc779496b86f3` | 640 |
| PCM stereo 8-bit | 1406 | `a577b8acbc89371fa332b848c3fc1d8d50b0db01bca060be75fa0edc32e238f1` | 640 |
| PCM mono 16-bit | 1406 | `03d920bb5d7cf52bd467ba1d32dc028ddafadace3b832666a1db39e94168f8a1` | 640 |
| PCM stereo 16-bit | 2686 | `d2535ffd788f0b115c9f0b69f2995a4ca8e154b3161802f4a4a4d15d01a9b3df` | 640 |
| MS ADPCM mono | 201 | `e89072ed84e9bbf8d9126b6bafb1e7754272f5327a1a7be06cfeee3b188d7773` | 34 |
| MS ADPCM stereo | 229 | `0d12784bbdf2b4e75cde8ba02226def0e827e97451f408c85c2f25fcb7b5d817` | 21 |
| Video-only | 126 | `58f08442d880f70613bb5c02c90e4a26f2de3640918cf97e04e0a958803e9034` | 0 |

All seven fixtures produced the same three RGB24 pictures, independently calculated before decoding. The concatenated raster SHA-256 is `67269786e8e87dceb5bbf7500da888a540b1899815fa5199a3203206c0916dc4`. NihAV WAV output matched the independently expected silent sample values and per-channel counts. Use `na_game_tool -ifmt dkanim input.ani -ofmt imgseq frame-%02d.ppm` and `-ofmt wav audio.wav`. Rates 1 and 60 were accepted and 61 rejected. Interchanging the two rectangle-size words prevented decoding. An underreported chunk count of two still yielded the three physical chunks. Confirm those tolerance cases in original readers before using them for new files.

Original-player timing, companion PNG/GIF compatibility, title-specific metadata and exact audio playback of original assets remain unverified.
