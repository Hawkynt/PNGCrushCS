# Ecco the Dolphin LMS

References: [MultimediaWiki LMS](https://wiki.multimedia.cx/index.php/LMS),
[oracle author's May 2025 description](https://codecs.multimedia.cx/category/game-video/page/2/),
[NihAV Game Tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only), and
[public sample directory](https://samples.mplayerhq.hu/game-formats/segacd/ecco-lms/).
The two samples are live1.lms and live2.lms; no sample bytes are kept in this repository.

The documented Sega CD variant has no magic, global header, palette, or index.
A group is 122,880 bytes (60 CD sectors of 2,048 bytes). The pictures come
first, as na_game_tool reads them and as the first group of live1.lms shows
(nibble-packed tiles from offset 0, PCM near 0x80 from 98,304); the MultimediaWiki
page lists the audio first, which is wrong for the public samples:

| Offset | Bytes | Meaning |
| ---: | ---: | --- |
| 0 | 98304 | Twelve consecutive 8192-byte intra frames |
| 98304 | 2048 | Undocumented left prefix |
| 100352 | 8820 | Left PCM bytes |
| 109172 | 1420 | Left padding |
| 110592 | 2048 | Undocumented right prefix |
| 112640 | 8820 | Right PCM bytes |
| 121460 | 1420 | Right padding |

Each frame is 128 × 128, composed of four horizontal strips of 16 × 4
8 × 8 tiles. In each strip tiles are in column-major order; within each tile
pixels are in row-major order, high nibble first. For display, expand each
index to full-range grey by multiplying by 17; this is a display convention,
not a recovered game palette. na_game_tool uses its own guess, a 15-bit grey
ladder of levels 0 to 15 out of 31 (index 15 is 123 in eight bits), so the two
agree on indices, not on brightness. No compression or reference frames are defined.

The public descriptions do not establish audio sample representation or playback
clock. Until the oracle can be consulted, keep the two planar PCM byte sequences
opaque (LMSA), in one stereo packet per group, with no claimed sample depth or
rate. Keep the four framing regions in packet-private data, in file order.
The audio packet follows the group's twelve pictures in storage order. Use
frame ordinals for video and the group's first frame ordinal for audio;
time bases remain unknown, so no absolute duration is asserted.

Given a group, when demuxed, then twelve independently decodable video
packets and the audio packet are returned in storage order, with all bytes retained.
Given a partial group, when walked, then all complete preceding frames are
returned, followed by InvalidDataException; never yield a partial packet.
Given the same packets and descriptions, when muxed, then reproduce all bytes;
a constructed fixture may use zero-filled framing bytes. Reject other codecs,
missing or extra streams, out-of-order packets, incomplete groups, and
incompatible dimensions. No claim is made that newly constructed files play
in the game. There is no general picture encoder or palette recovery.

Given arbitrary bytes, when probed without an extension, then LMS must not
claim a match: there is no signature byte to flip. A named .lms file is
opened through the extension fallback and structural validation. No byte-only
identification is possible.

Oracle: na_game_tool 0.6.0 (`-ifmt lms`) reads a muxed fixture back with every
picture's indices in place (`LmsWriterIsDecodedByNihavWhenInstalled`).

Pending: full-sample comparison, actual PCM representation
and playback clock, any PC-specific variant, and game playback.
