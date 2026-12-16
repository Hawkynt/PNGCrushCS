# Highlander FMV (PC prototype)

## Wire contract

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Highlander_FMV) and [reverse-engineering notes, 2022-10-15](https://codecs.multimedia.cx/2022/10/looking-at-yet-another-game-format/).
The latter identifies the original clips inside the PC prototype's `mov.dat`.
No distributable sample has been obtained. The [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, support introduced in 0.2.0) is an intended independent oracle, not implementation code; its archive could not be retrieved here.

The known file consists of consecutive chunks. Each prefix is four ASCII bytes followed by a little-endian unsigned 32-bit payload length (interpretation of the documented size prefix; not yet checked against original files).

| Type | Payload | Meaning |
| --- | --- | --- |
| FMV* | empty | mandatory initial marker |
| VID3 | compressed picture | independent 320 × 240, fixed palette |
| AUD1 | PCM bytes | 8-bit PCM, nominal 22 kHz |
| END* | empty | terminator |

Video payloads remain opaque, including their leading compression size. The picture coding uses two passes of history compression followed by 4 × 4 block painting. It requires the game's fixed palette; no palette-update chunk is documented. This is a container implementation, not a claim of picture decoding.

## Observable behaviour

- Given a valid empty header and interleaved video/audio chunks, when demuxed, then stream 0 carries `hl-fmv` (local tag `HLFM`), and stream 1, when present, carries PCM bytes unchanged in file order.
- Given independent pictures, when read, then each video packet is a key frame with an ordinal timestamp. Video time base and frame rate are unknown (no documented rate). Audio timestamps are cumulative byte/sample counts, using nominal 22050 Hz mono unsigned PCM; the exact rate/channel interpretation still needs oracle confirmation.
- Given a complete prefix followed by an incomplete header or payload, when packets are enumerated, then complete preceding packets are returned and an InvalidDataException identifies the truncation.
- Given a nonempty marker, unexpected chunk type, absent terminator or bytes after the terminator, when enumerated, then the reader rejects the unsupported/malformed structure by name rather than silently dropping bytes.
- Given compatible video and optional audio streams and their packets in demux order, when remuxed, then the markers, chunk order, lengths and packet bytes are reproduced. No raw image encoding is advertised; the writer copies already coded pictures only. No index, arbitrary timestamps, palette updates or auxiliary streams are documented.

## Verification limits

Synthetic framing fixtures exercise the published description. Original `mov.dat` clips, exact size convention, fixed palette, audio signedness/rate/channels, presentation rate and oracle output remain to be independently verified. No frame decoding, RGB comparisons, viewer playback or conversion from raw pictures is claimed. No code from NihAV is reused.
