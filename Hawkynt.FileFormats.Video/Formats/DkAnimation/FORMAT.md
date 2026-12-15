# DK Animation (.ani)

## Evidence and scope

- [MultimediaWiki](https://wiki.multimedia.cx/index.php/DK_Animation): background-dependent indexed dirty rectangles, PCM, chunk cadence and image lead-in.
- [Librempeg demuxer](https://github.com/librempeg/librempeg/blob/master/libavformat/dkanim.c): GPL-3.0-or-later, rung 2, behavioral specification only; no source translated.
- [NihAV game tool](https://nihav.org/game_tool.html): independent playback oracle, not executed.
- [Public ANI sample directory](https://sembiance.com/fileFormatSamples/video/dkAnimation/): 15 listed files; bytes and matching backgrounds not retrieved.
- [ADPCM variant report](https://reshax.com/topic/978-dk-animation-ani-dk-childrens-encyclopedia/): longer WAVE format header, potentially inaccurate declared chunk count.

No license-compatible implementation was found. All numeric fields are little-endian.

## Wire layout

File preamble: 16-bit marker 1 at 0, declared chunk count at 2, reserved word at 4, chunk rate at 6, image offset multiplier at 8, WAVE format length at 10 (16-bit, followed by reserved word at 12). WAVE format starts at 14 and is at least 16 bytes: format tag, channels, sample rate, average byte rate, block alignment, coded bits, optional extension bytes. Tags 1 and 2 denote PCM and Microsoft ADPCM. First chunk starts at 14 plus format length.

Each chunk is 28 header bytes, followed by audio then compressed rectangle bytes. Marker 1 at 0; audio byte count (32-bit) at 2; four 16-bit rectangle coordinates at 6; two 32-bit image sizes at 14 and 18; six ASCII bytes funky! at 22. The Librempeg packet walk and ADPCM extraction report use the field at 18 as the stored payload size, contrary to the Wiki's labels. Adopt that interpretation pending real-file checks. No chunk padding or index. Probe the computed first chunk signature rather than assuming offset 52 (PCM only).

## Demux contract

- Given a valid preamble, expose video stream 0 (dkanim, tag DKAN) and audio stream 1 (WAVE tag retained as codec tag and full WAVE format bytes as codec private data). Canvas dimensions are unknown without the background; no inferred dimensions from dirty rectangles.
- Given a complete chunk, yield non-empty audio bytes then the video rectangle bytes, including an empty video packet for a hold tick. Preserve the 12-byte rectangle and first image size as video packet container private data. No payload decoding. Both timestamps use the physical chunk clock (1/chunk rate); this is not a claim of playback synchronization. Retain the image lead-in multiplier in the file header private data. ADPCM chunks may end within a block; no padding or invented PCM sample counts.
- Given a bad signature or truncated chunk, reject it with InvalidDataException; yield earlier complete chunks unchanged. Walk to physical EOF rather than trusting the count. No allocation based on declared payload size.
- Given an explicitly supplied background, retain its bytes as video codec private data; ANI alone cannot supply its palette or dimensions. Automatic background lookup, palette expansion and RLE decoding are not part of this demux implementation.
- No production muxer: issue #1246 explicitly identifies the game format as read-only. The test fixture constructs only minimal structural examples. No oracle verification claimed. Mid-stream palette chunks are not documented by the sources; the external background supplies the palette.

## Outstanding verification

Run na_game_tool on the listed samples and associated background images; confirm image size ordering, chunk count discrepancy, codec-specific audio block handling and the lead-in timing. Compare RGB24 frames and PCM, validate real background lookup and viewer integration (#512). No full conformance claim until then.
