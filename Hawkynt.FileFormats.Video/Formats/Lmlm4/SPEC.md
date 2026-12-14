# Linux Media Labs MPEG-4 (LMLM4)

Sources: [FFmpeg lmlm4.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/lmlm4.c) (LGPL-2.1-or-later, Ivo van Poorten, 2008; sourcing rung 1) and [MultimediaWiki LMLM4](https://wiki.multimedia.cx/index.php/LMLM4).

## Wire contract

There is no global header, timestamp field or index. Each record starts at a 512-byte block boundary, with big-endian unsigned channel (2 bytes), frame type (2 bytes) and total unpadded size (4 bytes, including the 8-byte header). Size must be 9 through 1048576 inclusive. Payload is exactly size minus 8 bytes; padding rounds the record up to 512 bytes and is not payload.

Types 0, 1, 2 carry MPEG-4 Visual I, P, B pictures respectively; 4 carries MPEG-1 Layer II audio. Type 3 is invalid. The wiki also documents 5 (mu-law) and 6 (ADPCM); preserve their payloads as opaque audio streams, with mu-law identified as ulaw and ADPCM identified by name without inventing a subtype. No sample establishes their audio parameters. Group records by the explicit channel number and media type (video, MP2, mu-law, ADPCM), never conflate independent recordings. Unknown frame types are refused by number.

The video stream uses the reference's nominal time base 1001/30000, not an asserted frame rate. The MPEG-4 elementary reader may provide dimensions and a stated frame rate. Packet PTS/DTS/duration are absent: retain null instead of pretending decode order is display order. Audio uses no container time base; for valid MPEG-1 Layer II headers, derive sample rate and mono/stereo from the coded header. Video I packets are marked key; MP2 and mu-law audio packets are independently framed. ADPCM key status is unknown. Streams actually present are exposed by ascending channel, then video, MP2, mu-law and ADPCM (indices contiguous).

## Behaviour

- Given a valid video or Layer II opening header and payload prefix (00 00 01 for video, FF FC/FD for audio), when probing, recognize it; generic bytes, reserved types, invalid sizes and insufficient prefixes do not match.
- Given consecutive complete records, when walking packets, return payload slices in file order with no header/padding, and filter by stream index without changing packet order.
- Given damaged record headers after a valid opening, when walking, recover at the next 512-byte boundary with a supported header, complete aligned record and matching MPEG-4 or MP2 payload prefix. Opaque audio is carried at expected record boundaries only; its bytes do not provide a trustworthy resync signature. No arbitrary byte scanning; no recovery guarantee for damaged payload with an intact header or for a damaged opening.
- Given a recording that ends inside its final record (a recorder stopped mid-write, as in FFmpeg's FATE sample), end the packet list before that record; FFmpeg returns the same tail flagged corrupt. Given bytes after the last record that form no valid header, refuse with InvalidDataException; never allocate using an unchecked size. Refuse unknown packet types explicitly. Nonzero channels and opaque audio can be opened through the typed reader, but do not claim a positive signature for an opening record whose channel or payload cannot be verified against the reference.
- Given the registered format, when requesting a muxer, refuse: issue #1452 explicitly identifies this recorder format as read-only. There is no supported writer/consumer or index to implement.

Tests use independently assembled records, not an LMLM4 writer. Real recorder samples and external packet/decoded output validation remain necessary.
