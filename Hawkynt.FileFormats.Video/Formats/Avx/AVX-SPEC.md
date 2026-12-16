# Jack Orlando AVX — documented packet subset

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Jack_Orlando_AVX), [format investigator's 2024 report](https://codecs.multimedia.cx/2024/08/implementing-jack-orlando-animation-support/), [2021 observations](https://codecs.multimedia.cx/2021/03/looking-at-avx-format/). The intended independent oracle is [NihAV na_game_tool](https://nihav.org/game_tool.html) (GPL-3.0; oracle only, not a source to copy). Its archive could not be retrieved. No redistributable real fixture was located.

## Wire layout

All numeric fields are little-endian. The four-byte prologue contains a 16-bit animation count, an uncertain byte (reported as 4), and an audio depth of 8 or 16. The following audio preamble occupies 0x27100 bytes for 8-bit PCM or 0x1AEC0 bytes for IMA ADPCM. An eight-byte outer block prefix follows. The first FLX signature is consequently at 0x2710C or 0x1AECC respectively. The 20-byte FLX header contains the signature, four 16-bit fields (frame count, width, height, frames per second), and eight unknown bytes.

Inside FLX a record begins with a 16-bit type and a 32-bit total length including the six-byte prefix. Types 0, 1, 2 carry intra, inter, and additionally RLE-compressed inter pictures respectively, combined with audio. Type 4 is a palette (512 bytes RGB565 or 768 bytes RGB24). A palette record does not advance the picture clock. The video coding is skip/copy with zero-valued pixels also skipped; inter pictures have a starting pixel offset. Type 2 adds an uncompressed size and byte RLE. Those coding details do not determine the exact end of picture data and the start of embedded audio. Audio state is global across animations. Different FLX segments may have different timing and geometry.

## Supported subset and observable behaviour

- Given a valid prologue and the depth-specific FLX signature, when probing bytes or a file, AVX is recognised. A changed signature or invalid depth is not an AVX match.
- Given a single FLX animation with nonzero dimensions and rate, its header is exposed as one opaque AVX picture stream and the fixed preamble as one opaque audio stream. The preamble is not advertised as directly playable PCM/ADPCM because its framing and sample rate have not been independently established.
- Given contiguous, correctly sized FLX records, the packet iterator exposes the preamble once and each entire FLX record (including its type/size) without copying. Picture records receive successive timestamps in 1/fps units; palette records share the next picture's timestamp. No random access/keyframe guarantee is made because palettes are stateful.
- Given a truncated record, completed earlier records remain available and enumeration raises InvalidDataException. Unknown record types, unexpected palette sizes and multiple FLX animations are explicitly refused. The outer block prefix is retained but its size semantics are not interpreted; this subset only walks contiguous records to EOF.
- Muxing is not registered: the issue describes a playback-only format, and the outer block length semantics and embedded audio framing are not established. Constructed test bytes exercise the documented subset, not legal playback fixtures certified by an oracle.

## Outstanding

Real-file validation, outer block boundaries/padding, multiple FLX segments, audio separation and timing, picture/palette decoding, viewer playback/conversion, and a fixture writer validated by NihAV remain open. No claim of full AVX support or independent conformance is made.
