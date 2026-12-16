# Independence Day EGG / YQS (issue #1287)

## Wire format and scope

EGG (Saturn) uses big-endian integers and a 2048-byte file header:

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | ASCII EGG followed by zero |
| 4 | 4 | Variant marker 0x350 |
| 8 | 4 | Frame count |
| 12 | 2036 | Padding |

Each EGG frame occupies exactly 20 KiB (10 sectors), including its six 32-bit plane-data offsets. The container has no audio. The demuxer preserves the entire coded frame (including offsets and padding) without interpreting the internal coding. It exposes stream zero with codec id `egg`, and an ordinal packet walk; dimensions, time base and key-frame flags are not inferred from undocumented fields. An incomplete frame or bytes beyond the declared frames are invalid, reported on iteration rather than discarding earlier complete packets.

YQS (PC) uses little-endian integers. Its first sector contains a 16-bit frame count and 32-bit audio sample rate, followed by padding. Each variable-length frame has a 32-bit size, six 32-bit plane offsets and 32-bit audio offset and size. Audio uses IMA ADPCM. The exact length/alignment and offset origins require reference confirmation before registering a reader; there is no documented identifying magic. Do not detect by extension alone or invent a signature.

Both variants use YUV plane coding, not indexed-colour palette updates. Luma uses 8x8, 4x4 and 2x2 subdivisions; chroma uses 4x4 and 2x2. The smallest luma units can use a vector codebook. EGG permits skips and horizontal/vertical vector flips; YQS has distinct mode assignments. The sources do not establish all codebook boundaries, dimensions, timing, audio framing or colour conversion details needed for a verified codec. No decoder or production writer is claimed in this increment. The issue's writing section explicitly limits writing to test fixtures; new playable fixtures require independent validation.

## Observable behaviour

- Given a correct EGG marker and two complete fixed-size frames, when reading streams and enumerating packets, then one opaque video stream and two unchanged slices are returned in order.
- Given a different marker or variant, when probing, then it is not claimed.
- Given a declared second frame cut short, when enumerating, then the first complete frame is available and the next step throws InvalidDataException.
- Given a huge declared count, then the reader does not allocate from it.
- Given a complete declared frame sequence followed by extra bytes, then iteration reports invalid trailing data.

## Evidence and outstanding validation

- [MultimediaWiki EGG](https://wiki.multimedia.cx/index.php/EGG) — wire layout.
- [Kostya Shishkov, 24 April 2025](https://codecs.multimedia.cx/2025/04/one-game-two-rare-letter-formats/) — endian distinction and coding.
- [NihAV game tool](https://nihav.org/game_tool.html) 0.6.0 (GPL-3.0; oracle only, not a code source); both formats listed since 0.4.0.
- [Saturn sample directory](https://samples.ffmpeg.org/game-formats/egg/) — foxi.egg, radi.egg and titl.egg are listed but binary files and oracle archive could not be downloaded here.

Run the oracle on all Saturn samples and acquire a PC sample before asserting dimensions, time base, frame offsets, decoding or YQS demux parity. Compare YUV planes before RGB conversion; check audio only for YQS. Synthetic packet tests are not oracle evidence.
