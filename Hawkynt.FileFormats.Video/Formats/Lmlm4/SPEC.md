# Linux Media Labs MPEG-4 (LMLM4)

Sources: [FFmpeg lmlm4.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/lmlm4.c) (LGPL-2.1-or-later, Ivo van Poorten, 2008; sourcing rung 1) and [MultimediaWiki LMLM4](https://wiki.multimedia.cx/index.php/LMLM4).

## Wire contract

There is no global header, timestamp field or index. Each record starts at a 512-byte block boundary, with big-endian unsigned channel (2 bytes), frame type (2 bytes) and total unpadded size (4 bytes, including the 8-byte header). Size must be 9 through 1048576 inclusive. Payload is exactly size minus 8 bytes; padding rounds the record up to 512 bytes and is not payload.

Types 0, 1, 2 carry MPEG-4 Visual I, P, B pictures respectively; 4 carries MPEG-1 Layer II audio. Type 3 is invalid. The wiki also documents 5 (mu-law) and 6 (ADPCM); the reference does not support them and no sample establishes audio parameters or ADPCM subtype. Refuse them by name, and refuse nonzero channels rather than conflate independent recordings. Unknown frame types are refused by number. Do not assign arbitrary audio geometry.

The video stream uses the reference's nominal time base 1001/30000, not an asserted frame rate. The MPEG-4 elementary reader may provide dimensions and a stated frame rate. Packet PTS/DTS/duration are absent: retain null instead of pretending decode order is display order. Audio uses no container time base. Video I packets are marked key; audio packets are independently framed. Streams actually present are exposed in video-then-audio order (indices contiguous).

## Behaviour

- Given a valid video or Layer II opening header and payload prefix (00 00 01 for video, FF FC/FD for audio), when probing, recognize it; generic bytes, reserved types, invalid sizes and insufficient prefixes do not match.
- Given consecutive complete records, when walking packets, return payload slices in file order with no header/padding, and filter by stream index without changing packet order.
- Given damaged record headers after a valid opening, when walking, recover at the next 512-byte boundary with a supported header, complete aligned record and matching payload prefix. No arbitrary byte scanning; no recovery guarantee for damaged payload with an intact header or for a damaged opening.
- Given a truncated final record with no recoverable successor, refuse with InvalidDataException; never allocate using an unchecked size. Refuse recognized unsupported channels/types explicitly.
- Given the registered format, when requesting a muxer, refuse: issue #1452 explicitly identifies this recorder format as read-only. There is no supported writer/consumer or index to implement.

Tests use independently assembled records, not an LMLM4 writer. Real recorder samples and external packet/decoded output validation remain necessary.
