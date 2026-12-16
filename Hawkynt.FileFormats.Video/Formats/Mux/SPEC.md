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
terminator) pending corpus verification.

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
initializer is retained exactly; the video time base is unknown until
its conversion to seconds is confirmed against real files.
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
(GPL-3.0-or-later; no source code reused). ScummVM's timing estimate uses four
frames per audio buffer in that game; it is not established for other titles.
Consequently no universal frame-rate conversion is asserted.

The picture buffer is a row-major array of palette indices. Palette commands
replace the 768 RGB bytes without VGA scaling; sync presents a snapshot of
the current picture and palette. EOF does not present another picture.
The video payload has a mode byte and three LE32 fields: output start,
control length, colour length. Only output start zero is supported until
the meaning of nonzero values is established. An intra picture must fill
the canvas; inter commands may leave pixels unchanged. The first picture
must be intra. Each declared colour byte must be consumed. Bounds errors,
missing previous pictures and missing initial palettes are reported.

The mode byte selects a control/colour stream layout:
- 0/2: control bytes followed by colour bytes, lengths as declared.
- 1/3: colour bytes are expanded first, then the remaining input is the
  control stream. A nonnegative signed byte is a literal; a negative byte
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
An inter picture may stop once colours are exhausted. Mode 8 is refused
by name, as are unknown modes. Limit pictures to 16,777,216 pixels, colour bytes to the pixel count and
control bytes to twice that count plus four before allocation.

These rules describe a bounded decoder for the documented modes, not a
claim that any real sample has been decoded. Fixtures exercise each mode,
overlapping back-references, inter skips, palette snapshots and truncation.

## Restricted writing

The issue identifies the format as read-only for new playback content.
The writer supports only exact-layout packet copy from native MUX streams,
preserving header, index flags, subtype, control chunks and audio. No
new encoding, arbitrary editing, or conversion from other codecs is
claimed. Packet sizes/order must reproduce the index layout; unknown
chunks and inconsistent stream assignments are refused. No independent
writer oracle has run.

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
  original bytes are reproduced. Non-native streams are refused.
- Given modes 0,1,2,3,4,6,8, when demuxing, then no coded bytes are lost.
- Given indexed independent palette/intra groups, seeking to a later group
  starts there; when the target is inter-coded, seeking starts at the preceding
  independent group instead. A cold decoder produces the same target picture.
- Given a movie opened by the viewer, the initial page count is the number of
  sync commands, not the number of video command packets.

These are structural tests, not independent RGB/PCM oracle comparisons.
Real sample measurements, timing conversion, method 8, nonzero output start,
real-file viewer playback and indexed seeking conformance remain unverified.
