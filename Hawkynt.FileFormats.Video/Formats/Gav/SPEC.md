# GTE Vantage animation (GAV)

## Evidence and scope

[MultimediaWiki revision 16108](https://wiki.multimedia.cx/index.php?title=GTE_Vantage_animation&oldid=16108) describes the animation in the NCAA Championship Basketball demo. [NihAV Game Tool](https://nihav.org/game_tool.html) supports it since 0.5.0; the issue identifies 0.6.0 as a GPL-3.0 oracle, not a source to port. FFmpeg has no identified GAV demuxer. No original file or oracle executable was obtained. A [historical demo listing](https://www.apajalista.net/id?id=32968) has no downloadable archive.

## File and packet layout

| Offset | Bytes | Meaning |
| --- | --- | --- |
| 0 | 4 | ASCII GAV followed by a space |
| 4 | 4 | Frame count |
| 8 | 2 | Frames per second |
| 10 | 2 | Width |
| 12 | 2 | Height |
| 14 | 1 | Local palette flag (zero: global only) |
| 15 | 1 | Padding |
| 16 | 768 | Global VGA palette (256 RGB triplets) |
| 784 | variable | Frame records |

Each frame has a four-byte length, a 768-byte palette if local palettes are enabled, and byte RLE. The public description does not explicitly settle endianness or whether the length includes its own field or palette. The synthetic fixture profile uses little-endian integers and a length counting all bytes following the length field in the record. This interpretation is provisional until confirmed against an original file or the independent oracle; do not claim other layouts or game-compatible output.

The single video stream has tag `gav `, 8-bit indices, integer frame rate and time base 1/fps. Codec private data consists of the flag followed by the global palette; the padding byte is preserved in container private data. A packet holds the complete frame payload (including its local palette if present), is independently decodable, and has PTS/DTS equal to its zero-based frame number, duration one. No audio, subtitle or other stream is documented.

RLE: zero terminates; 1–127 copies that many literal bytes; 128–255 repeats the next byte the low seven bits' number of times. VGA components are six bits, expanded to eight by bit replication. The decoder refuses truncated or overlong runs and requires the complete raster. Each local palette applies to its own frame, without dependence on preceding frames.

## Behaviour and failure handling

- Given a valid signature and complete header, when opening, then report one stream and its geometry, rate, count and palette.
- Given consecutive complete frames, when walking packets, then return zero-copy payload slices in order, with unit duration and key-frame flags.
- Given local palettes, when decoding successive packets independently, then each picture uses its own palette.
- Given an incomplete header or record, when reading, then report an invalid-data error; complete preceding packets remain available. Never allocate from the declared frame count or an unchecked frame length.
- Given the synthetic profile's packets and stream, when packet-copy muxing and demuxing, then retain palette mode, padding, payload, dimensions and timing. Refuse other codecs, streams or unrepresentable timestamps.
- Given an auxiliary index of unknown layout, when reading a GAV, then ignore the sidecar and recover offsets by scanning the main file. No sidecar is generated or interpreted until its naming and byte layout are established.

The writer is for packet-copy fixtures only, not a claim that games consume new files. Independent oracle runs, original samples, exact size convention, external index support and game playback remain unverified. No new dependencies.
