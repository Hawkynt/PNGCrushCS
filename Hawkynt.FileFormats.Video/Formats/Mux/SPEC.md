# Infogrames MUX container

Issue #1289. Sources: [MultimediaWiki MUX](https://wiki.multimedia.cx/index.php/MUX),
[Kostya's investigation](https://codecs.multimedia.cx/2021/03/looking-at-infogrames-video-format/),
[na_game_tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only), and
[Chaos Control corpus](https://samples.ffmpeg.org/game-formats/chaoscontrol-mux/).
No external implementation code is reused.

## Wire layout

All integers are little-endian. Fixed header: 32 bytes. Offsets 0/4/6
are respectively a 32-bit magic (0xAA07), 16-bit header length and
16-bit occupied index count. Offset 12 contains the playback timer
initializer, offset 14 the PCM sample rate; offsets 28/30 hold dimensions.
The intervening fields are unknown words and playback buffer hints, retained
unchanged. From byte 32, aligned four-byte index words contain a 30-bit
absolute chunk offset and two opaque flag bits. A full-one word terminates
the index; unused words are zero. Do not treat flag bits as keyframe flags.
The reader accepts either count convention (including or excluding the
terminator).

Measured on the four Chaos Control movies of the corpus (bumper, tatou,
nexttry, moon; read locally, never committed):

| Offset | Size | Value in all four files |
| --- | --- | --- |
| 4 | 2 | header length, a multiple of 2048 (2048, 6144, 16384) |
| 6 | 2 | index entries plus the terminator |
| 8 | 4 | 0 |
| 12 | 2 | timer initializer (see below) |
| 14 | 2 | 11111 (PCM rate) |
| 16 | 4 | 394216 |
| 20 | 2 | largest audio payload |
| 22 | 4 | 500000 |
| 26 | 2 | 8 |
| 28/30 | 2+2 | 320 x 200 |

There is one index entry per sync group and a final entry that points at the
six-byte EOF chunk. The top two bits are 3 for a group holding a picture,
1 for a group holding only other non-sync chunks (audio) and for the EOF
entry, and 0 for a group holding only its sync. The first audio chunk has
subtype 7, later ones 6.

The timer initializer is a PIT divisor of the 1193182 Hz clock divided by
twelve: a frame lasts `initializer / 99432` seconds, 99432 being
`(1193182 + 11) / 12`. The files' four pictures per audio chunk of
`abuf` samples at 11111 Hz agree with that rate. The video time base is
therefore `initializer / 99432`; it stays unknown when the field is zero.
A movie whose last index entry is its EOF chunk has one frame fewer than
index entries.

The body contains six-byte chunk headers (type, subtype, unsigned
32-bit payload length) followed by exactly that many bytes.
Types 06/07 are unsigned 8-bit mono PCM, 65/70 are RGB palettes
(256 triples), 64/6F are video, 05 is a two-byte frame sync,
04 ends the movie. Video headers contain a coding byte followed by
three 32-bit fields. Modes 0/1/4 are intra, 2/3/6 inter, and 8 is
a separate incompletely documented codec. All are demuxed; the separate decoder supports documented modes 0/1/2/3/4/6. A palette may be changed between pictures.
No claim of independent video decoding or playback is made.

## Packet contract

Video stream 0 uses synthetic tag `MUX ` (codec ID `mux`).
Audio stream 1 is present when the header declares a nonzero sample
rate; tag is WAVE PCM (1), 8-bit, mono. Audio timestamps count samples.
Video timestamps count sync-delimited groups from zero. The playback
initializer is retained exactly and gives the time base as described above.
Palette, sync, EOF and video chunks are exposed on stream 0 in storage
order as complete native chunks (six-byte header and payload), because the
chunk type is part of the codec command language. Audio packets expose PCM
alone and retain the two type/subtype bytes in ContainerPrivateData. Sync
packets have duration one; other video commands have duration zero. A restartable group contains a complete palette and a supported intra picture
with zero output start before its sync; the first video command of that
indexed group is marked as a keyframe/restart packet. Index flag bits alone
never establish this property. Unknown chunk types are refused by
name. The original header and index are kept in stream ContainerPrivateData.
A sequential walk rejects incomplete headers/payloads, invalid palette
or sync lengths and absent EOF; already returned packets remain usable.
Index offsets are checked for order and header overlap, but are not used
to allocate or read past the actual file. Seeking uses the frame offsets to find the nearest independently restartable
group at or before the requested frame. ReadPacketsFrom returns video commands
only, with their original frame timestamps; audio seeking is not claimed.
A damaged or missing restart group is not used. Sequential demuxing does not
require a restartable group, but rejects index entries inside chunks.

## Picture decoding

Independent behavioral specification derived from the wiki and corroborated
for Prisoner of Ice by [ScummVM muxplayer.cpp](https://github.com/scummvm/scummvm/blob/master/engines/prisoner/muxplayer.cpp)
(GPL-3.0-or-later; no source code reused), and checked against na_game_tool's
`mux` decoder (GPL-3.0, read as a specification and run as an oracle only).

The picture buffer is a row-major array of palette indices. Palette commands
replace the 768 RGB bytes without VGA scaling; sync presents a snapshot of
the current picture and palette. EOF does not present another picture.
The video payload has a mode byte and three LE32 fields: output start,
control length, colour length. The canvas persists between pictures: a
picture paints from its output start to the last pixel, pixels before the
start keep the previous picture, and a start equal to the pixel count
changes nothing. Inter pictures may skip pixels; a skip may be zero or reach
past the end, which ends the picture. The first picture must be intra.
Bounds errors, running out of colours, missing previous pictures and
missing initial palettes are reported. This is how na_game_tool renders,
and the original movies need it.

The mode byte selects a control/colour stream layout:
- 0/2: control bytes followed by colour bytes, lengths as declared.
- 1/3: colour bytes are expanded first, then the remaining input is the
  control stream; the declared control length does not describe it in the
  original movies and is ignored. A nonnegative signed byte is a literal; a negative byte
  is a backward displacement, with length 2 plus the next packed nibble.
- 4/6: the combined control then colour buffers are expanded to the declared
  lengths. A little-endian 32-bit word supplies MSB-first command bits before
  its least significant set bit, which is a marker (31 commands when
  that marker is the low bit, as in ScummVM's supported files). A one bit denotes a literal run of 1+nibble
  bytes; a zero denotes an unsigned backward distance byte followed by a
  run of 2+nibble bytes. Overlapping copies are valid. Both compressed
  and picture streams read packed nibbles high-first, retaining the low
  nibble independently of intervening byte and bit reads.

Picture control words supply 32 MSB-first bits. A prefix of zero denotes
one literal colour. Prefix 10 denotes a run of 4+nibble (or 20+byte if
the nibble is zero); 110 and 1110 denote runs of two and three. Intra
prefix 1111 denotes four; inter prefix 11110 denotes four, and 11111
skips the next control byte's worth of pixels without consuming a colour.
Mode 8 is refused by name, as are unknown modes. Limit pictures to 16,777,216 pixels, colour bytes to the pixel count and
control bytes to twice that count plus four before allocation.

Fixtures exercise each mode, overlapping back-references, inter skips,
palette snapshots and truncation. The four corpus movies use modes 1, 2, 3,
4 and 6; mode 8 does not occur. na_game_tool shows a picture after every
picture chunk, this package at every sync; they agree on every picture the
original movies show (`MuxVideoEncoderTests.OriginalMoviesDecodeLikeNaGameTool`,
gated by `MUX_SAMPLE_DIR`).

Difference noted, not adopted: na_game_tool accepts an inter skip count of
zero; this decoder refuses it, and the encoder never writes it.

## Writing

Issue #1909. Two paths.

*Native copy.* Packets carrying the original header in ContainerPrivateData
are copied exactly, preserving header, index flags, subtypes, control chunks
and audio. Packet sizes/order must reproduce the index layout.

*New movies.* Without that header the writer builds one as the originals do:
header length rounded up to 2048, count = entries + 1, the timer initializer
`round(frame duration * 99432)` (6629 for 1/15 s), the PCM rate, 394216 (or
the largest video chunk if larger), the largest audio payload, 500000 (or the
largest group if larger), 8, width, height. The index holds one entry per
sync group with the flags above, then the EOF entry (flag 1); EOF is appended
if the stream did not end with one. Audio chunks get subtype 7, then 6. The
result is re-read before it is returned.

`MuxVideoEncoder` turns pictures into those commands: a palette chunk when the
palette changes (the first picture always), a picture chunk, a sync with the
frame number, and EOF from `Flush`. Pictures are indexed losslessly when they
already are Indexed8 or hold at most 256 colours (palette slots kept stable
between pictures), quantized otherwise. Each picture is coded intra and,
after the first, inter (skips of unchanged pixels); runs use the shortest
prefix. Both renderings are stored in mode 0/2 (raw), 1/3 (packed colours:
literals below 128 only, distance 1..127 because na_game_tool cannot negate -128, length 2..17) and 4/6 (packed
buffers: distance 1..255, length 2..17, literal runs 1..16, 31 commands per
marked word), and the smallest is kept. Mode 8 and nonzero output starts are
never written. Pictures are covered to the last pixel, since na_game_tool's
inter renderer stops only at the end of the canvas.

Verification: na_game_tool decodes encoded clips in every storage mode
exactly to the source pictures, and the four corpus movies, decoded and
encoded again, decode to the same pictures in this package and in
na_game_tool, with the original timer initializer reproduced
(`MuxVideoEncoderTests`). Not verified: playback in the Chaos Control engine
itself; audio is written as PCM chunks but no PCM encoder test against the
engine exists.

## Behaviour

- Given a valid indexed header, when opening, then the stream dimensions,
  PCM rate, and original header are available.
- Given interleaved audio, palette and video chunks, when walking, then
  payload and subtype remain intact in storage order and audio timestamps
  advance by samples; a palette update belongs to its current sync group.
- Given a changed magic or broken index, when opening, then reject it.
- Given a truncated later chunk, when enumerating, then complete preceding
  packets remain accessible and enumeration reports InvalidDataException.
- Given native packets and header, when remuxing unchanged, then the
  original bytes are reproduced.
- Given pictures, when encoding and muxing, then header, index flags and
  syncs follow the originals and every picture decodes back exactly.
- Given modes 0,1,2,3,4,6,8, when demuxing, then no coded bytes are lost.
- Given indexed independent palette/intra groups, seeking to a later group
  starts there; when the target is inter-coded, seeking starts at the preceding
  independent group instead. A cold decoder produces the same target picture.
- Given a movie opened by the viewer, the initial page count is the number of
  sync commands, not the number of video command packets.

Method 8, PCM against an independent player, and
indexed seeking conformance remain unverified.
