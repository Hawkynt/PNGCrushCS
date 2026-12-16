# Ecco the Dolphin LMS

References: [MultimediaWiki LMS](https://wiki.multimedia.cx/index.php/LMS),
[oracle author's May 2025 description](https://codecs.multimedia.cx/category/game-video/page/2/),
[NihAV Game Tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only), and
[public sample directory](https://samples.mplayerhq.hu/game-formats/segacd/ecco-lms/).
The two samples are live1.lms and live2.lms; no sample bytes or oracle output have been captured.

The documented Sega CD variant has no magic, global header, palette, or index.
A group is 122,880 bytes (60 CD sectors of 2,048 bytes):

| Offset | Bytes | Meaning |
| ---: | ---: | --- |
| 0 | 2048 | Undocumented left prefix |
| 2048 | 8820 | Left PCM bytes |
| 10868 | 1420 | Left padding |
| 12288 | 2048 | Undocumented right prefix |
| 14336 | 8820 | Right PCM bytes |
| 23156 | 1420 | Right padding |
| 24576 | 98304 | Twelve consecutive 8192-byte intra frames |

Each frame is 128 × 128, composed of four horizontal strips of 16 × 4
8 × 8 tiles. In each strip tiles are in column-major order; within each tile
pixels are in row-major order, high nibble first. For display, expand each
index to full-range grey by multiplying by 17; this is a display convention,
not a recovered game palette. No compression or reference frames are defined.

The public descriptions do not establish audio sample representation or playback
clock. Until the oracle can be consulted, keep the two planar PCM byte sequences
opaque (LMSA), in one stereo packet per group, with no claimed sample depth or
rate. Keep the four framing regions in packet-private data, in file order.
Use frame ordinals for video and the group's first frame ordinal for audio;
time bases remain unknown, so no absolute duration is asserted.

Given a group, when demuxed, then the audio packet and twelve independently
decodable video packets are returned in storage order, with all bytes retained.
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

Pending: independent sample/fixture verification, actual PCM representation
and playback clock, any PC-specific variant, and game playback.
