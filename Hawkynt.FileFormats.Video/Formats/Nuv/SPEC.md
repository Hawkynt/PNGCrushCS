# NuppelVideo / MythTV NUV

## Wire contract

The 72-byte little-endian file header starts with either 12-byte NUL-terminated signature.
Offsets 12–16 contain the version, 20/24 coded width/height, 28/32 desired width/height,
36 scan mode, 40 display aspect and 48 FPS (IEEE binary64), 56/60/64 signed video/audio/text
packet counts (zero absent, minus one unknown), 68 keyframe distance.
Every record has 12 bytes: type, compression, keyframe distance (zero is key), filter flags,
unsigned millisecond timestamp and length (low 24 bits). R seek markers occupy exactly
12 bytes regardless of the apparent length. Never allocate from a declared length: as FFmpeg's
nuv_packet does, a cut-off final record ends the walk, its payload truncated to the bytes present.

D/R carries RTjpeg quantizers; D/F may carry other video codec configuration. The first D/R or D/F
record before the media, found past any navigation records as FFmpeg's get_codec_data does, is
stream codec private data. MythTV X is 512 bytes, with version, video FourCC,
audio FourCC, sample rate, bits/sample and channels at consecutive four-byte offsets starting
at zero; seek-table and keyframe-adjust offsets are at 60 and 68. Without X the defaults
are native NUV (mapped to NUV-space in the registry) and 44100 Hz stereo 16-bit PCM. RJPG identifies the MythTV secondary frame header variant. X tags RAWA and LAME identify PCM and MP3.
Unknown FourCCs are kept opaque. The NUV1 tag is accepted as a native codec alias. Native NUV V packets retain the complete 12-byte header
as required by the NUV codec (raw, RTjpeg, LZO, black and repeat frames); later D/R packets
are delivered to that codec as well; other compressor records are skipped, as FFmpeg does. Other video, audio and text packets retain the frame
prefix as container-private data and expose the payload alone. Audio is key; text is opaque. A native repeat picture or any picture after a midstream quantizer update is not advertised as a cold restart point, even when its wire key byte is zero. The muxer retains that byte verbatim.
S sync records and R markers are navigational; Q/K are optional indexes, which are not
trusted for packet traversal. Unknown record types, and records of an undeclared stream, are
skipped as FFmpeg skips them.

The reader exposes header fields and a lazy, repeatable packet walk with millisecond time
base, stream order video/audio/text, and a validated, cached keyframe lookup. The file header and
initial X are retained on the first stream for NUV-to-NUV muxing. The muxer regenerates counts,
replaces stale Q/K offsets, writes D and X where needed, and copies payloads without decoding. At safe video keyframes it emits R and S/V synchronization records; MythTV output also includes a Q table for restart points whose frame ordinal is divisible by the declared keyframe distance. The Q offset points to S/V immediately after R, and the keyframe number is the ordinal divided by that distance. Sparse Q tables are valid; no invented K adjustments are emitted. A VFW BITMAPINFOHEADER supplied by the existing MPEG-4 encoder is stripped from D/F; the VOP packets already contain their VOL configuration.
It accepts native NUV and MythTV MPEG-4 Part 2, PCM and MP3, and opaque NUV text. New
recordings use MythTV when an extended header is needed. Original native packets cannot be promoted to MythTV RJPG without adding the codec's secondary frame headers; such a mux is refused. Timestamps are rounded to the nearest
millisecond and must fit a signed 32-bit field (FFmpeg reads it with 32-bit wrap-around, and real recordings start their audio a few milliseconds below zero); a native record without a timestamp keeps the one in its frame header. Reordered DTS/PTS and unsupported streams are refused.
Source sync/index records are regenerated, not copied. S/M signals an in-stream file-header change; it is refused by name, because the fixed stream description cannot represent changing aspect or geometry. Other S records are navigational and are not exposed as timed media. A MythTV Q table contains 12-byte entries (signed 64-bit file offset, signed 32-bit keyframe number); K contains 8-byte adjustment entries (signed 32-bit adjustment, signed 32-bit keyframe number). Q offsets refer to a seek marker, a following S/V sync record, or the V record itself. On the first seek, validate offsets against actual record boundaries, monotonic keyframe numbers and safe video restart points. The keyframe cache includes any safe V records not covered by Q. A malformed table falls back to the same scan-built index; subsequent seeks binary-search actual packet millisecond timestamps, so K corrections to frame ordinals cannot distort timestamp lookup. Native decoder state updates remain non-seekable.
RTjpeg, LZO and raw pixel decoding/encoding belong to the codec; see
[RTJPEG.md](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Nuv/RTJPEG.md).

## Observable behaviour

- Given either signature and a valid header, when opening, then declared streams and timing
  are exposed without decoding.
- Given native and MPEG-4 video records, when walking packets, then only native NUV retains
  its codec-required header; PCM, MP3 and text keep their payload and millisecond timecodes.
- Given a seek marker or bad index, when walking, then actual packet boundaries are used.
- Given a Q table pointing to real sync records, when seeking, then its offsets resolve to actual V records; given a bogus offset, fall back to the scan-built keyframe cache.
- Given a MythTV mux, when seeking, then its regenerated Q offsets refer to actual safe restart points rather than the original file.
- Given valid packets, when muxing and opening, then data, stream descriptions, timestamps
  and key flags survive packet copy; unsupported streams and out-of-range timestamps fail.
- Given an incomplete final record, when walking, then the walk ends with the bytes present.

## Provenance and verification

Rung 1: FFmpeg libavformat/nuv.c, copyright 2006 Reimar Doeffinger, LGPL-2.1-or-later,
https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/nuv.c (header and packet semantics).
Also consulted https://wiki.multimedia.cx/index.php/Nuppelvideo and VLC's GPL demuxer
(https://github.com/videolan/vlc/blob/master/modules/demux/nuv.c) for wire facts only;
no VLC implementation code is reused. MythTV fixes/0.22 format.h and NuppelVideoRecorder.cpp establish the Q/K structures and sync-record offsets; GPL implementation code is not reused. Independent fixtures are still needed from
https://samples.ffmpeg.org/nuv/. No external conformance claim until measured.

The opt-in NUV_SAMPLES corpus test compares raw ffprobe packet boundaries, timing, wire flags and SHA-256 payload hashes with parsing disabled; text is round-tripped separately since FFmpeg omits it. The generated PCM test asks FFmpeg to decode audio-only NUV to signed little-endian 16-bit samples and compares every byte.
