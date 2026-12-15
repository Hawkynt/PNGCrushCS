# Cryo HNM4 container contract

Sources: [MultimediaWiki HNM4](https://wiki.multimedia.cx/index.php/HNM4) and [FFmpeg hnm demuxer](https://ffmpeg.org/doxygen/trunk/hnm_8c_source.html), copyright 2012 David Kment, LGPL-2.1-or-later (rung 1). The managed implementation uses the documented wire layout, not native code.

The little-endian 64-byte header begins with HNM4. Width and height are unsigned 16-bit values at 8 and 10; file size, frame count and optional TAB offset are unsigned 32-bit values at 12, 16 and 20. Audio bits/channels are at 24/26, frame allocation at 28. Retain the original header as container-private stream data. Both 320x200 and 640x480 (HNM4A) share framing; the video codec tag is HNM4 with a one-byte variant configuration (40 or 4A hex, following FFmpeg).

A superchunk starts with a 24-bit inclusive length and one flag byte. Each nested chunk has a 24-bit inclusive length, one flag byte, a two-byte identifier and two further flag bytes, followed by its payload. PL, IZ, IU and IV are video packets including their eight-byte chunk headers; SD is opaque audio with its header retained in the packet, tagged HNMS (container-specific sound fragment, not a standalone APC file). Unknown chunk identifiers are refused by name. Audio is declared by the header's nonzero channel count; SD without a declared audio stream is refused. No sample rate is asserted; audio timestamps represent superchunk frame slots, not PCM sample positions. FFmpeg currently skips SD and IV; those extensions are not oracle-verified.

At 24 fps (FFmpeg convention), palette and sound packets share the current superchunk's frame slot. IZ marks an intra frame, IU/IV predicted frames. A palette does not advance the count. One frame per superchunk is expected; packet-private bytes retain the superchunk flags and end-of-superchunk marker. The reader walks lazily, checks both inclusive lengths and actual input bounds before slicing, and reports malformed/truncated data as InvalidDataException. A nonzero TAB offset bounds the walk; index content is not interpreted, and seeking uses sequential scanning. Invalid TAB offsets are refused. File size and frame count are declarations; a mismatch is reported at the end of enumeration.

Packet-copy muxing only: accept HNM4 video and optional HNMS sound from this reader, retain chunk headers and superchunk grouping, regenerate file size and frame count, omit TAB (offset zero). No raw frame encoder, PCM decoder, TAB generation or arbitrary metadata conversion is claimed. Unknown chunks and unsupported stream layouts are explicitly refused. Pixel decoding is tracked separately in #1225. External verification is pending.

## Observable behaviour

- Given either supported resolution and PL/IZ/IU/IV/SD chunks, when reading, then the stream descriptors, packet bytes, order, timestamps and intra flags follow this contract.
- Given packets from the reader, when remuxed and read again, then packet bytes, flags, grouping, and stream geometry are unchanged.
- Given a truncated or oversized nested chunk, when enumerated, then complete preceding packets are available and the damaged packet raises InvalidDataException.
- Given a changed magic byte or an unsupported chunk, when probing or reading, then the signature is not recognized or the chunk is refused by name.
