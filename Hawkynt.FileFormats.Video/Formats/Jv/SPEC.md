# Bitmap Brothers JV container

Sources: [MultimediaWiki JV](https://wiki.multimedia.cx/index.php/JV),
[FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/jvdec.c)
and [decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/jvdec.c)
(LGPL-2.1-or-later, Peter Ross). Rung 1, implemented in managed C#.

All integers are little-endian. The 104-byte header begins with JV, two
palette-mode bytes, and the 75-byte copyright signature at offset 4.
At 80, 82, 84 and 86 are unsigned 16-bit width, height, index entry count
and milliseconds per frame. Offset 88 is the 32-bit maximum chunk size;
92 is the sample rate (FFmpeg reads its low 16 bits). The remaining bytes
contain legacy playback flags, including volume/fade hints, retained as
opaque header data rather than interpreted.

Each 16-byte index entry has 32-bit total chunk, audio and video sizes,
a palette-present byte (nonzero means 768 bytes), audio type (0 = mono
unsigned PCM8), video type, and reserved byte. Chunk offsets are cumulative
from the end of the index. Audio precedes the video payload and palette,
then padding. MultimediaWiki lists palette before video, but FFmpeg's
demuxer passes the data verbatim to its decoder, which reads video first.
Follow that oracle contract pending real-file comparison. Video types 0
and 1 are block-coded in FFmpeg, type 2 is a solid colour; block decoding
and pixel encoding are separate codec issue #1203.

Packet contract: audio stream 0, video stream 1. Audio timestamps count
samples; video timestamps count index slots, including empty slots.
Video packet bytes match FFmpeg: four-byte video length, one-byte type,
video bytes, optional palette. A palette-only packet is not omitted.
Video types other than 1 are marked key per FFmpeg; this flag alone does
not guarantee independent palette state. Audio packet private data is
the 32-bit zero-based index slot, enabling exact packet grouping on remux.
The video stream retains the original 104-byte header as container-private
data. Unsupported audio type or malformed sizes are refused by name.
Complete chunks before a truncated chunk remain enumerable; a truncated
index is rejected on opening. No partial chunk is returned. Direct indexed
packet access is available by slot, not a decoded random-access frame.

Muxing copies coded JV and mono PCM8 packets, retaining slot numbers,
header flags and palette bytes, recomputing lengths and maximum size.
It requires integer millisecond frame timing, contiguous audio sample
timestamps, and explicit audio slot data (or audio preceding its video
slot); no arbitrary codec conversion, unknown tracks, or audio variants.
Empty slots are representable via declared frame count and video timestamps.
Padding bytes and reserved index bytes are normalized, not preserved
byte-for-byte. The writer does not encode pixels.

## Observable behaviour

- Given a valid indexed two-stream file, when demuxed, then stream geometry,
  audio sample timing, video slot timing and palette data match the framing.
- Given these packets and streams, when remuxed, then the same packet bytes,
  timestamps, stream geometry and flags are recovered.
- Given a truncated final chunk, when enumerated, then prior complete
  chunks are returned and the damaged chunk raises InvalidDataException.
- Given a changed copyright or magic byte, when probed, then it is rejected.
- Given a solid-colour packet with a six-bit palette, when muxed and read by
  FFmpeg, then the RGB24 frame has the specified colour.

Real game samples and playback/fade semantics are not yet verified.

## Real-sample comparison

Set `JV_SAMPLE_DIR` to the directory containing [E_INTRO.JV](https://samples.ffmpeg.org/game-formats/jv/) (or additional JV films) to enable the opt-in ffprobe packet/stream comparison, FFmpeg frame-hash comparison and PCM comparison. The corpus is not redistributed.

A silent video input is also accepted: its packets may use any nonnegative input stream index and the output declares an empty mono PCM8 stream at 8000 Hz. The canonical JV codec tag is `0x766A` (case-insensitive `jv`), aligned with #1203; the padded spelling `jv  ` is accepted too. Output stream order remains audio 0, video 1.
