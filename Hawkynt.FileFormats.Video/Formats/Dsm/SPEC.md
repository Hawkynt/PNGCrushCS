# DirectShow Media (DSM)

Source: Gabest's `dsm.txt` (2005), which states the format "is free to use as long as its specification is not modified or extended" (rung 3, a public specification). MPC-HC's DSM muxer and splitter (GPL) were read only to confirm the bit order of the header fields (rung 2); nothing was taken from them. Numbers are big endian.

## Layout

Packets: `DSMS`, a byte with the packet type in the high five bits and the size length minus one in the low three, the size (1-8 bytes), the payload. Types: 0 FileInfo (version 1, then 4-character id + zero-terminated UTF-8 string pairs), 1 StreamInfo (stream id, pairs), 2 MediaType (stream id, major type GUID, subtype GUID, 1 bit fixed size, 1 bit temporal compression, 30 bits sample size, format type GUID, format block), 3 Chapters (sign bit, 3-bit length, 4 reserved bits, time delta, name), 4 Sample (stream id; sync point bit, sign bit, 3-bit timestamp length, 3-bit duration length; timestamp; duration; data), 5 SyncPoints (sign, 3-bit time length, 3-bit position length, reserved bit, deltas), 6 Resource (2-bit compression, 6 reserved bits, name, description, MIME type, data). Times are 100 ns. A sample with the sign set and no timestamp bytes has no time. GUIDs are stored in Windows byte order.

## Reading

A file must start with a FileInfo packet of a version not above 1, and declare at least one MediaType. Packets are walked by their sizes. Streams take their kind from the major type and their codec from the FourCC subtype or the format block (VIDEOINFOHEADER, VIDEOINFOHEADER2, MPEG2VIDEOINFO, WAVEFORMATEX); the whole media type travels as container data, the BITMAPINFOHEADER or WAVEFORMATEX as codec private data (as AVI does). `NAME` and `LANG` stream info become the stream name and language; FileInfo becomes text entries and title; chapters and resources are kept raw as container entries, image resources also as cover art.

## Writing

Packets in the specification's order, every length in the fewest bytes. A stream without a media type gets one built (VIDEOINFOHEADER, WAVEFORMATEX, or text). A SyncPoints entry is written for each key sample later than the previous entry, at the earliest file position of the latest key sample of each audio and video stream.

## Verification

Partial: there is no freely usable reference reader. FFmpeg does not read DSM, no DSM sample was available, and running MPC-HC is outside what this repository's oracles may do. The tests check a file laid out by hand from dsm.txt, round trips, and refusal of damaged input.
