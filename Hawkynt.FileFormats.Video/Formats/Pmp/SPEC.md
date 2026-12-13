# PlayStation Portable PMP v1

Sources: [FFmpeg pmpdec.c](https://ffmpeg.org/doxygen/trunk/pmpdec_8c_source.html) (LGPL-2.1-or-later), [MultimediaWiki PMP](https://wiki.multimedia.cx/index.php/PMP), and the original [PMP Mod headers](https://github.com/PSP-Archive/PMP-Mod/blob/master/pmpmod/mod/pmp_file.h) (GPL-2.0-or-later; factual layout only).

All integers are little-endian. The 56-byte header consists of ASCII pmpm, then thirteen unsigned 32-bit words: version (1), video codec (0 MPEG-4 Part 2, 1 AVC), frame count, width, height, video scale, video rate, audio codec (0 MP3, 1 AAC), audio stream count, maximum audio frames per group, audio scale (samples per coded audio frame), audio sample rate, stereo flag (0 mono, 1 stereo). The frame interval is scale/rate. Audio streams share codec and geometry.

The index immediately follows, one 32-bit entry per video frame, with bit zero indicating random access and the remaining bits representing the entire group length in bytes (shift right one). Groups follow consecutively. Each group contains one byte giving the number of audio frames per track, two signed 32-bit playback delays, then one 32-bit length for video and one for each audio frame, track-major. Video bytes follow, then audio bytes in table order. Zero-sized audio entries represent empty slots. AAC is raw (without ADTS); AVC is Annex B. Playback delay words are preserved as packet-local metadata; audio header fields are preserved as stream-private metadata. No arbitrary text or subtitle tracks are defined.

## Observable behaviour

- Given a valid signature and index, opening exposes the video and every audio track without decoding; walking returns opaque payloads in storage order, with frame ordinal for video and sample ordinal for audio. Audio durations use the header's scale; empty slots advance the clock.
- Given a complete indexed group, its key flag and playback delays are available; an indexed video frame can be read independently by ordinal.
- Given a truncated or inconsistent group, all preceding complete groups remain enumerable, then the reader throws InvalidDataException. Index and length arithmetic is bounded by the input.
- Given contiguous fixed-rate video and equal per-group audio packet counts for each track, the writer emits a version-one header, index and groups; reading them back preserves payloads, key flags, geometry, time bases and private framing. Video-only groups use a nonzero count byte for FFmpeg compatibility.
- Given unsupported codecs, stream types, discontinuous timestamps or unequal per-group audio counts, the writer refuses rather than dropping packets. Input order is group-major (video then each audio track); AVC configuration must be in-band or convertible from avcC. No distinct reordered presentation timestamps are representable.

No redistributable real PMP corpus was located. Constructed groups and an external FFmpeg writer-output test are required; real hardware playback and AAC decoding (FFmpeg itself warns that support is incomplete) remain unverified.
