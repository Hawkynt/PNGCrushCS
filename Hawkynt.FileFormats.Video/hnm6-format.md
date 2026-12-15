# Cryo HNM6 container

## Wire contract

All integers are little-endian. The 64-byte header starts with HNM6; bytes 4–5 are reserved, byte 6 carries sound flags, byte 7 is pixel depth, offsets 8/10 are 16-bit width/height, 12 is a 32-bit file size, 16 is a 32-bit frame count, 20 is a reserved/version word, 24 is a documented 16-bit nominal frame rate (zero means 15), 26 is a buffer count, 28 is a 32-bit buffer size, and 32/48 are 16-byte text fields. Preserve the complete header in video stream container-private data. Audio flags are hints, not proof of an embedded track. The nominal rate is not an assertion of exact audio-driven playback timing.

A frame group has a four-byte size inclusive of itself; the low 24 bits are the size and the upper byte is retained. A zero word is an end marker. Each member starts with a 32-bit inclusive size (minimum eight), two ASCII identifier bytes, two reserved bytes, then payload; round the member size up to a multiple of four. Padding is not payload. IX and IV are normal video, IW is WARP; AA and BB are APC audio (AA can contain its initial APC header). Keep the video codec name hnm6 and distinguish WARP and normal with packet-local chunk identity. The normal frame's signed quality word is negative for a key frame; WARP does not provide that flag. Unknown member IDs are refused by name, never silently dropped.

Riverworld adds a 64-byte audio descriptor after the base header; its identifying text begins at offset 84 (HNMS 1.1 by SARRET Hubert). The first three 32-bit fields of the descriptor give sample frequency, bits and channels. Each group is followed by SOUN, a 32-bit inclusive size and opaque audio bytes, outside the group size. The audio coding is not established; identify it as hnm6-soun, not PCM. Preserve the extension verbatim. Standalone external APC files are separate resources, not embedded tracks.

Packets are zero-copy slices in file order; group ordinal is their timestamp in the nominal frame time base. Audio sample timing (including initial buffering) is not inferred from that ordinal. Stream discovery scans framing until an audio member is found or the file ends; truncation during discovery does not prevent reading complete preceding groups. The packet walk refuses incomplete groups, incomplete members, invalid sizes and unsupported IDs. No on-disk seek index is documented.

Packet-copy muxing is a fixture/remux facility, not a video encoder. It accepts a video stream with the original 64/128-byte header and optional matching audio stream, and packets carrying original member identity/reserved bytes, group flag and padding in container-private data. Group timestamps must start at zero and be consecutive; preserve group order. Recompute file size and frame count, retain the remaining header bytes. Reject missing framing, incompatible streams and unsupported chunks rather than invent a new coding. For a standard video-only fixture a header and packet framing can be constructed explicitly. No general-purpose authoring of HNM6 compressed pictures is claimed.

## Behaviour

- Given a valid header and padded IX/IW/IV chunks, when demuxed, then the stream dimensions, nominal time base, opaque payload, group timing and known key-frame flag are reported.
- Given AA/BB or Riverworld SOUN members, when demuxed, then audio payloads remain in order and are identified separately.
- Given demuxed packets and their header, when remuxed and read again, then packet bytes, chunk identity, flags, padding and group timestamps survive.
- Given a damaged signature, an incomplete group, or an unsupported member, when read, then the probe rejects it or the packet walk reports a named error after complete preceding groups.

## Evidence and limits

Sources: [MultimediaWiki HNM6](https://wiki.multimedia.cx/index.php/HNM6), [CRYO APC](https://wiki.multimedia.cx/index.php/CRYO_APC), [ScummVM HNM parser](https://github.com/scummvm/scummvm/blob/master/video/hnm_decoder.cpp) (GPL-3.0-or-later), [Game Media Formats HNM definitions](https://github.com/ValeryAnisimovsky/GameMediaFormatsCoreFilters/blob/master/GMFCore/HNMSpecs.h) (GPL-2.0-or-later). Rung 2: only independently stated wire facts used; no GPL code copied. [NihAV game tool 0.6.0](https://nihav.org/game_tool.html) is the intended external oracle, not yet executed. Its release notes confirm HNM6 support; no redistributable standalone sample was located. ScummVM documents Chine and Black Moon Chronicles demo playback; these are candidate sources, not verified fixtures. Actual frame timing, colours, audio samples, external APC association and viewer decoding require independent validation and/or separate codecs. Synthetic structural tests do not establish conformance.
