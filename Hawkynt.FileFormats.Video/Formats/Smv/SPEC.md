# Sigmatel Motion Video (SMV JPEG)

References: [MultimediaWiki SMV](https://wiki.multimedia.cx/index.php/SMV), [FFmpeg WAV demuxer](https://ffmpeg.org/doxygen/trunk/wavdec_8c_source.html), [FFmpeg SMV JPEG decoder](https://ffmpeg.org/doxygen/trunk/mjpegdec_8c_source.html). FFmpeg is LGPL-2.1-or-later; this adapter uses the documented layout and existing managed JPEG implementation, not a second JPEG decoder.

## Wire format

A little-endian RIFF/WAVE prefix contains the audio format and data chunks, with ordinary RIFF word alignment. At a chunk boundary following the audio, the nine bytes `SMV002000` identify version 0200. Unlike a RIFF chunk, its second word is a version, not a length. The following fields are unsigned little-endian 24-bit values:

| Offset from SMV0 | Meaning |
| --- | --- |
| 9 | visible width |
| 12 | visible height |
| 15 | header length in three-byte units (16 in the documented example) |
| 18 | unknown (writer uses 1) |
| 21 | fixed JPEG block size including the three-byte length |
| 24 | integer frames per second |
| 27 | total visible frames |
| 30, 33 | unknown (writer uses 1, 0) |
| 36 | frames per JPEG |

First block offset is SMV0 offset + 3 * header length + 3 (FFmpeg's offset calculation). Each block starts with a three-byte JPEG byte count, then a complete baseline JPEG and padding to the next block. The JPEG contains pictures in temporal order from top to bottom. A final group may contain fewer visible frames; declared count limits output. Full groups have enough rows for every sub-frame. Unknown versions, zero geometry/rate/group size, impossible lengths, and truncated visible pictures are errors.

## Observable behaviour

- Given a RIFF/WAVE file with no SMV header, detection does not claim it; given a version-0200 header after audio, including audio longer than the registry's usual sniff window, the registry identifies SMV.
- Given a group of distinct stacked pictures, decoding yields one picture per logical packet, in vertical order, with frame-ordinal timestamps in a 1/fps time base. Logical packets reference the same JPEG without copying it. A decoder started on a logical packet can select its sub-frame independently by timestamp. The codec private data is a four-byte little-endian group count, matching FFmpeg's extradata.
- Given a final incomplete group, only the declared visible frame count is returned, never invented filler frames.
- Given input pictures of the stated dimensions, the encoder stacks groups in RGB24 through the existing baseline JPEG writer, emits logical packets, and flushes the last group with padded rows. The muxer writes one JPEG per group, sizes all blocks to the largest one, and emits the actual frame count. Default group size is one for interoperability; an explicit codec-private group count enables batching. JPEG is lossy. The writer requires contiguous frame-ordinal timestamps starting at zero when timestamps are supplied; arbitrary discontinuities cannot be represented. Stacked JPEGs are limited to 65,535 rows and 64 Mi pixels before allocation.
- Given an empty or malformed JPEG, invalid geometry, group size or inconsistent packet ordering, the codec or muxer refuses it rather than reading outside a buffer. No implicit repeat frames: this format has no repeat marker.
- The WAV audio stream is exposed separately, with its WAVEFORMATEX and coded data intact; its original RIFF prefix is retained for unchanged remux. Video-only output uses a short silent PCM WAV prefix. Audio transcoding and undocumented SMV header variants are outside the video codec scope. The writer does not fabricate an AVI/MOV/Matroska codec mapping, since no such mapping is documented.
