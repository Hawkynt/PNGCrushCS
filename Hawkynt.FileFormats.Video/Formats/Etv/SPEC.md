# Hercules ETV container (#1245)

Sources: [MultimediaWiki ETV](https://wiki.multimedia.cx/index.php/ETV),
[NihAV game tool 0.6.0](https://nihav.org/game_tool.html) (GPL-3.0, oracle only),
[sample corpus](https://samples.ffmpeg.org/game-formats/etv/).
No compatible demuxer was found; implementation is independent of NihAV source.

## Binary layout

All numeric fields are little-endian signed 32-bit integers. The 840-byte header
contains the four-byte magic ETV followed by LF, then width, height, frame count,
integer frames per second, audio channels, sample rate, bits per sample, two
uninterpreted words, and 200 consecutive second-block byte counts.
The number of occupied entries is ceiling(frame count / frame rate), at most 200.
Each occupied block starts with a full second of PCM if audio is present, followed
by up to frame-rate video chunks. The last second may contain fewer pictures.
Audio is exposed as WAVE PCM (8-bit or 16-bit); zero channels denotes no audio.
Other sample widths are explicitly refused. Audio signedness remains to be
verified against real files.

A video chunk begins with its total byte count including that word. The remaining
bytes form the opaque ETV codec packet: a palette-change flag, optionally 768
RGB palette bytes and 8192 noise-table bytes, then a 32-bit inner length and
RNC-coded picture bytes. The outer boundary is authoritative even when the
inner length disagrees. Palette/noise bytes stay with the picture they affect.
A palette change alone does not establish a random-access picture; no video
key-frame flags are asserted without decoding. The index locates seconds, not
independent key frames. Stream 0 uses time base 1/fps; stream 1 uses 1/sample rate.
The audio packet precedes the pictures of its second and lasts one second.
Audio header words, unknown header words and unused table entries are retained
as video stream container-private data (unused audio fields survive a silent-file
remux). Active audio geometry is set from the audio stream. No other metadata representation is defined.

## Observable behavior

- Given a valid header and second blocks, when demuxed, then stream geometry,
  timing, PCM and each complete opaque video payload are returned in file order.
- Given a palette change, when demuxed/remuxed, then all palette and noise
  bytes stay attached to the original picture.
- Given a truncated chunk or invalid second boundary, when enumerated, then
  complete preceding packets are returned before an InvalidDataException.
  No allocation is made from untrusted chunk lengths.
- Given the demuxed streams and their packets in file order, when packet-copy
  muxed, then the original packet bytes, timing and header private fields survive.
  Invalid packet order, unsupported streams and non-contiguous timing are refused.
- Given unrelated magic, when probed, then ETV does not claim it.

## Scope and verification

Packet-copy muxing is not picture encoding. No raw/intra ETV encoder is
claimed (RNC and noise-filter picture decoding are separate codec work).
There is no established consumer for newly encoded files. The writer supports
only already-coded ETV packets. No oracle verification is claimed until real
files and the NihAV tool have been exercised. The opt-in EncoderOracleTests case
uses ETV_SAMPLES, NA_GAME_TOOL and FFmpeg to compare original and remuxed
RGB24 output, PCM and packet preservation. Sample frame/PCM equality, random
access, viewer playback and conversion remain unverified. Synthetic
fixtures test the documented framing, not the picture codec.
