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

## Writing channel-zero capture records

For each input access unit, emit the 8-byte header, the complete coded
payload and enough padding to make the record length a multiple of 512.
Use zero bytes for new padding. During a lossless remux, retain optional
original padding along with the channel and frame-type words. The length
word excludes padding. Keep input record order and split the input at
complete MPEG-4 pictures or complete MP2 frames. Type 0 marks an I
picture, type 1 a P picture, type 2 a B picture and type 4 an MP2 frame.
A writer cannot serialize container timestamps or a seek table in this
layout. The elementary stream can still carry its own timing information.

FFmpeg 9.1 accepted a channel-zero stream containing 64 × 48 MPEG-4
Visual and 32 kHz mono MP2. Generate three pictures with FFmpeg's `mpeg4`
encoder from `testsrc2=size=64x48:rate=30000/1001`, save raw `m4v`, and
split at the packet boundaries reported by `ffprobe`. Generate mono
MP2 silence at 128 kbit/s and use the first two 576-byte frames. Interleave
picture 0, audio 0, picture 1, audio 1 and picture 2 with record types
`0 4 1 4 1`. Use padding bytes `00 41 00 00 cc` for those five records.
The 5,632-byte result has SHA-256
`20dbf0396148695e340adcee914292b2c79dc5566e655a2f6cecfcd495576a9b`.
Every demuxed payload hash matches the input. All decoded video samples
match the original elementary stream.

A second vector uses the same dimensions and rate, five pictures, one
encoder thread and `-bf 1`. Read each VOP coding type from the two high
bits following `00 00 01 b6`. Write the packets in coded order with
zero padding. The types are `0 1 2 1 2`. The 4,608-byte file has SHA-256
`c458a393be68574670a94d89578b2aa87f65c5a26e29d5b267d1851000b8659f`.
FFmpeg returns all five payloads and decodes the same pixels as the
source elementary stream. Its demuxer logs an invalid size of zero
when reading past the final aligned record. This profile ends at the
record boundary and adds no terminator.

Given a saved record sequence, when opened in FFmpeg, then each coded
payload is returned without the header and padding. Given input channel
or metadata values absent from the write profile, then the structured
writer retains the original wire fields or reports which feature needs
an extended profile. Channel routing, recorder-specific padding, type 5
and type 6 need native recorder evidence. FFmpeg verifies the known
channel-zero MPEG-4/MP2 profile.
