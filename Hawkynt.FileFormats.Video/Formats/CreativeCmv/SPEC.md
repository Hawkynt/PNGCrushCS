# Creative ZEN MX CMV — reader contract

Sources: [MultimediaWiki CMV, revision 13693](https://wiki.multimedia.cx/index.php?title=CMV&oldid=13693), [WAVE structure](https://mmsp.ece.mcgill.ca/Documents/AudioFormats/WAVE/WAVE.html), [IMA ADPCM](https://wiki.multimedia.cx/index.php/Microsoft_IMA_ADPCM). The [2010 encoder discussion](https://forum.videohelp.com/threads/314874-Creative-Media-Format-(-CMV)-proof-of-concept-encoder) confirms the existence of experimental converters, but reports playback failures. No usable original device file or independent decoder has been located. The wiki's EA CMV sample link is for a different format. The original linked text is unavailable. No external implementation code is reused.

## Framing

A complete little-endian RIFF/WAVE file precedes the video. The RIFF size at byte 4 excludes the initial eight bytes; locate the video at that boundary, never by scanning audio for magic. RIFF subchunks have an eight-byte header and word-aligned payload. The documented audio is stereo, 24000 Hz, 4-bit IMA ADPCM (WAVE format 0x0011). Preserve the full fmt chunk as codec configuration and the coded audio blocks as packets. Use fact sample count, where present, to trim the final block duration. Unknown audio formats and unsupported WAVE layouts (including partial ADPCM blocks) are refused by name, not guessed. The stream tag ZCMV is an internal discriminator, not a four-character code stored in the file; it must not alias Electronic Arts CMV.

The 51-byte video header starts with ASCII CMV001000. Following fields are unsigned little-endian 24-bit values at offsets relative to the video start:

| Offset | Meaning |
| --- | --- |
| 9, 12 | Visible width, height |
| 15, 18 | Horizontal and vertical alignment |
| 21 | Fixed total chunk size including its three-byte prefix |
| 24 | Frames per chunk |
| 27 | Total visible frames |
| 30, 33 | Unknown fields, observed 1 and 0 |
| 36 | Frames per second |
| 39–50 | Reserved, observed 0x01 bytes |

Offsets 15, 18 and the interpretation of 24 versus 36 are reverse-engineered, not vendor-confirmed; use the documented interpretation and refuse invalid geometry. Unknown fields are retained in the stream's codec-independent header, not interpreted. Stack dimensions must fit JPEG's 16-bit geometry and at most 16,777,216 pixels to bound decode memory.

Each chunk starts with a 24-bit JPEG byte count; the rest of the fixed chunk is zero padding. Each JPEG contains vertically stacked frames, with width and frame height rounded up to the header's alignment values. Only the visible rectangle at the top left of each slot is displayed. The final chunk can contain fewer visible frames; do not emit its unused slots. Each visible frame is one video packet: the whole JPEG of its chunk (shared, not copied), a frame-based timestamp, duration one and the key-frame flag. The decoder selects the slot as the timestamp modulo the frames per chunk and reuses the decoded stack while consecutive packets reference the same JPEG. Audio packets precede video packets in storage order. Fixed chunk offsets permit seeking without an on-disk index.

## Behaviour and limits

- Given a valid WAVE plus CMV001000 header, when opened by content (even with a long audio prefix), then report the two streams and their geometry/timing; WAVE alone, EA CMV and Dwarf Fortress CMV must not match.
- Given multiple chunks, when walking packets, then preserve the JPEG bytes and ADPCM blocks without copying, report exact timestamps and omit chunk padding.
- Given a stacked JPEG with padded rows/columns and unused final slots, when decoding, then deliver only the declared visible pictures in order and at their own timestamps.
- Given an invalid RIFF boundary, missing/duplicate required chunks, invalid alignment, oversized lengths, unsupported version or truncated payload, then refuse with a bounded error; do not allocate from unvalidated lengths.
- Given a request to write CMV, then refuse: issue #1431 explicitly specifies read-only writing policy. No muxer or encoder is advertised. Audio is demuxed as IMA ADPCM; this video package does not decode audio.
- RIFF ancillary chunks are not interpreted as CMV metadata. No other CMV versions or vendor-specific metadata are documented.

Synthetic fixtures can establish layout and boundary behaviour but are not independent device interoperability evidence.
