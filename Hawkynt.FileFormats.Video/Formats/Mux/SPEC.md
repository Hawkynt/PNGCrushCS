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
a separate incompletely documented codec. None is decoded here;
all are carried opaque. A palette may be changed between pictures.
No claim of independent video decoding or playback is made.

## Packet contract

Video stream 0 uses synthetic tag `MUX ` (codec ID `mux`).
Audio stream 1 is present when the header declares a nonzero sample
rate; tag is WAVE PCM (1), 8-bit, mono. Audio timestamps count samples.
Video timestamps count sync-delimited groups from zero. The playback
initializer is retained exactly; the video time base is unknown until
its conversion to seconds is confirmed against real files.
Palette, sync, EOF and video chunks are exposed on stream 0 in storage
order, distinguished by two bytes of packet ContainerPrivateData (type
and subtype); control packets have duration zero. Video keyframe status
is conservative: a full intra picture requires independent palette
state, so no keyframe claim is made. Unknown chunk types are refused by
name. The original header and index are kept in stream ContainerPrivateData.
A sequential walk rejects incomplete headers/payloads, invalid palette
or sync lengths and absent EOF; already returned packets remain usable.
Index offsets are checked for order and header overlap, but are not used
to allocate or read past the actual file. Seeking is not exposed yet.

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

These are structural tests, not independent RGB/PCM oracle comparisons.
Real sample measurements, timing conversion, decoder implementation,
viewer playback and seeking remain unverified/incomplete.
