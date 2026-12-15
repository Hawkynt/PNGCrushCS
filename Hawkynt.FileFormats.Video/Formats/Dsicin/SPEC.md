# Delphine CIN container (#1236)

References: [FFmpeg demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/dsicin.c) (LGPL-2.1-or-later, sourcing rung 1), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Delphine_CIN).

All fields are little endian. The 20-byte file header contains magic 0x55AA0000, u32 maximum video bytes, u16 width and height, u32 sample rate (22050), u8 decoded sample bits (16), u8 stereo flag (0), u16 maximum audio bytes. FFmpeg only accepts mono; reject other audio configurations explicitly. Maximum sizes are advisory, not allocation instructions.

Each record has a 16-byte header: u8 bitmap coding, u8 audio type, signed i16 palette count, u32 bitmap size, u32 audio size, u32 marker 0xAA55AA55. Positive palette counts carry consecutive BGR triples, negative counts carry indexed BGR quadruples. Sequential palettes have at most 256 entries; indexed updates may repeat indices. Palette, bitmap, then audio follow without padding. EOF at a record boundary terminates the stream; incomplete records raise InvalidDataException. No index or frame count exists.

Video stream 0 uses codec tag DSIV and ID dsicinvideo, time base 1/12 and frame rate 12/1. Its packets use FFmpeg's codec input layout: one byte palette type (0 or 1), u16 absolute palette count, one byte bitmap coding, followed by palette and coded bitmap. All codings (9, 34–39) are carried without transformation. Audio stream 1 uses tag DSIA and ID dsicinaudio, mono 22050 Hz, 16-bit decoded samples, time base 1/22050; packets contain the original DPCM bytes. The first audio packet contains a two-byte seed yielding one sample, so its duration is byte count minus one; subsequent durations equal byte count. Preserve audio type in video packet container-private data even when audio is absent. Video timestamps increment by one; audio timestamps accumulate sample durations. A video packet is independently seekable only when it has an intra coding and a full sequential palette; there is no index.

Packet-copy muxing is supported for the same two stream descriptions, using video/audio packet pairs (audio optional per record). Reconstruct signed palette count and frame sizes; preserve the two advisory size fields verbatim via stream container-private data (four video bytes and two audio bytes). For new streams without these fields, compute maxima; an audio record above 65535 bytes requires an explicit advisory value. Reject unrelated streams, unsupported geometry, malformed packet headers, and timing that cannot be represented. No codec encoding or decoding is supplied by this container; video codec work is tracked in #1235. Audio decoding and viewer playback require separate integration. New RGB/PCM encoding is not claimed.

## Behaviour

- Given a valid header and both palette forms, when demuxed, then stream geometry, packet bytes and timestamps follow the reference framing.
- Given a packet walk, when remuxed and read again, then packets and their container-private audio type survive.
- Given a bad signature or truncated record, when probed or walked, then it is rejected without using declared sizes to allocate.
- Given id Cinematic data, when probed, then Delphine CIN does not claim it.
- Given a minimal RLE fixture, when FFmpeg reads a muxed file, then the intended palette-expanded pixels are returned.
