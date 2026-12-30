# Jack Orlando AVX

Tracking [#1296](https://github.com/Hawkynt/PNGCrushCS/issues/1296).

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Jack_Orlando_AVX), [format investigator's 2024 report](https://codecs.multimedia.cx/2024/08/implementing-jack-orlando-animation-support/), [2021 observations](https://codecs.multimedia.cx/2021/03/looking-at-avx-format/). [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) is the independent reader (GPL-3.0, behavior only).

## Wire layout

All numeric fields are little-endian. The four-byte prologue contains a 16-bit animation count, an uncertain byte (reported as 4), and an audio depth of 8 or 16. The following audio preamble occupies 0x27100 bytes for 8-bit PCM or 0x1AEC0 bytes for IMA ADPCM. An eight-byte outer block prefix follows. The first FLX signature is consequently at 0x2710C or 0x1AECC respectively. The 20-byte FLX header contains the signature, four 16-bit fields (frame count, width, height, frames per second), and eight unknown bytes.

Inside FLX a record begins with a 16-bit type and a 32-bit total length including the six-byte prefix. Types 0, 1, 2 carry intra, inter, and additionally RLE-compressed inter pictures respectively, combined with audio. Type 4 is a palette (512 bytes RGB565 or 768 bytes RGB24). A palette record does not advance the picture clock. The video coding is skip/copy with zero-valued pixels also skipped; inter pictures have a starting pixel offset. Type 2 adds an uncompressed size and byte RLE. Those coding details do not determine the exact end of picture data and the start of embedded audio. Audio state is global across animations. Different FLX segments may have different timing and geometry.

## Supported subset and observable behaviour

- Given a valid prologue and the depth-specific FLX signature, when probing bytes or a file, AVX is recognised. A changed signature or invalid depth is not an AVX match.
- Given a single FLX animation with nonzero dimensions and rate, its header is exposed as one opaque AVX picture stream and the fixed preamble as one opaque audio stream. The preamble is not advertised as directly playable PCM/ADPCM because its framing and sample rate have not been independently established.
- Given contiguous, correctly sized FLX records, the packet iterator exposes the preamble once and each entire FLX record (including its type/size) without copying. Picture records receive successive timestamps in 1/fps units; palette records share the next picture's timestamp. No random access/keyframe guarantee is made because palettes are stateful.
- Given a truncated record, completed earlier records remain available and enumeration raises InvalidDataException. Unknown record types, unexpected palette sizes and multiple FLX animations are explicitly refused. The outer block prefix is retained but its size semantics are not interpreted; this subset only walks contiguous records to EOF.
- Muxing is not registered: the issue describes a playback-only format, and the outer block length semantics and embedded audio framing are not established. Constructed test bytes exercise the documented subset, not legal playback fixtures certified by an oracle.

## Independently testable picture coding primitives

These operate on already separated picture data, not a complete FLX record. The caller supplies bounded output storage; no size in a file controls an allocation.

- RGB24 palettes copy the 768 component bytes in order. RGB565 palettes expand 256 little-endian words to RGB24 using bit replication (5-bit to 8-bit and 6-bit to 8-bit). The exact expansion convention is not yet oracle-verified.
- RLE expands a literal byte, or FF followed by value and count, until the caller's known output length is reached. It returns the number of source bytes consumed, leaving any suffix untouched. Truncated escapes or a run exceeding the remaining output fail. Zero-count runs are treated as unsupported rather than assigning unverified semantics.
- Skip/copy receives an existing index plane and a validated starting offset. Each pair advances over the skip count, then reads the copy count of bytes. Nonzero indices replace previous values; zero preserves the previous index. Unmodified pixels stay unchanged, including any suffix. Truncated pairs, truncated literals or writes past the plane fail. The caller owns intra-frame clearing, stride, frame boundaries and palette state.

The 2021 report notes unusual chunk boundaries and possible standalone audio, and mentions a coded stride wider than the visible picture. These observations prevent treating an entire compound record as a picture. No decoder registration or playback claim follows from these primitives.

For a locally owned sample corpus, the [English Steam depot inventory](https://steamdb.info/depot/253963/apps/) and [German depot inventory](https://steamdb.info/depot/253962/history/) identify `Movies/INTRO.AVX` and smaller clips such as `Movies/83JC16.AVX`. They are inventory links, not downloadable or redistributable fixtures. Compare against `na_game_tool -ifmt avx input.avx -ofmt avi output.avi`.

## Verified AVX authoring profile

The file prologue stores the number of FLX animations. Write byte 2 as 4
for this profile. Use 8 or 16 in byte 3 to select the audio layout.
NihAV treats 0 as an alias for 8. The 8-bit preamble is `0x27100` bytes of
unsigned stereo PCM. The 16-bit preamble is `0x1aec0` bytes. Its first
16 bytes are four opaque words, followed by two four-byte IMA channel
states in left/right order. Each state is a signed 16-bit predictor and
an unsigned 16-bit step index from 0 through 88. The following bytes
are IMA codes. Every eight-byte coded group contains four bytes for the
left channel and four for the right, with low nibbles first in each byte.
Account for stereo, 15,360 audio samples per second per channel and
continuous IMA state across records and animations.

Each outer block starts with two 32-bit words. Its first word spans the
entire block from the start of those words to the end of the last audio
record. The second word is opaque and can be zero in the verified profile.
Write one FLX header after these words, with the physical picture count,
active width and height and integer presentation rate from 1 to 24. Use
zero for the unassigned eight bytes in fresh files. Preserve the first
animation's dimensions as the canvas size. Later animations may use a
smaller active rectangle. At a new animation, clear the index canvas and
retain the palette. NihAV presents 24 fps and accumulates 24 rate units
per source picture, emitting a display frame whenever the accumulator
reaches the FLX rate and subtracting that rate for each emitted frame.

Before the first picture, emit a palette if the intended colors require
one. Type 4 stores RGB24 triples or little-endian RGB565 words. After
each picture record, write a little-endian 32-bit total audio length
including its own four bytes, then the audio bytes. If another record
follows in this FLX block, write one additional opaque 32-bit word, zero
in the verified profile. Omit that word at the exact end of a block.
Append the next outer block immediately when another animation follows.
The audio length must exceed four in the tested reader.

Type 0 starts its skip/copy at pixel zero. It does not erase the existing
picture. Types 1 and 2 start at the stored 32-bit pixel offset in the
active raster. Type 2 writes an expanded-size word before that offset.
The expanded size equals eight plus the decoded skip/copy byte count.
RLE-escape every literal `ff` and optionally encode other repeated bytes
as `ff value count`. Each skip/copy instruction advances by its first
byte and supplies the number of indices in its second byte. A zero index
leaves the old pixel. The new animation canvas is the way to establish
zero indices if the prior image contains nonzero values there.

### Independent verification

Use one 4 × 2 animation with three picture records. Use 24 fps for PCM
and 12 fps for ADPCM. Use `80` in every PCM preamble byte and zero in
every ADPCM preamble byte. Put 1,280 bytes of the same fill into each
audio record. Use RGB24 palette entry `i = (i, 3*i mod 256, 255-i)` for
PCM. For ADPCM use RGB565 with component values `(i mod 32, 3*i mod 64,
5*i mod 32)`. The palette expansion replicates high bits to fill RGB24.
Use these hexadecimal picture payloads, excluding record headers.

| Type | Payload | Resulting indices in row order |
| ---: | --- | --- |
| 0 | `00 08 01 02 03 04 05 06 07 08` | `1 2 3 4 5 6 7 8` |
| 1 | `02 00 00 00 00 03 09 00 07` | `1 2 9 4 7 6 7 8` |
| 2 | `0d 00 00 00 03 00 00 00 00 03 ff ff 03` | `1 2 9 255 255 255 7 8` |

For the two-animation PCM vector, append a second 24-fps outer block
with one 2 × 1 picture, no palette record and type-0 payload
`00 02 11 1f`. Increase the animation count to two. Use the same
silent audio record. The inherited palette maps indices 17 and 31,
and the other six canvas pixels have index 0.

| Vector | Bytes | SHA-256 |
| --- | ---: | --- |
| PCM, depth 8 | 164,716 | `dd669191a3987525885a2f6198a4568974f452148d92c7846df083f751813ef1` |
| PCM, depth alias 0 | 164,716 | `60589e5d3fb15a78b6bfba0afad657709434767fc0afb9e0a2b70404a5b134d9` |
| ADPCM, depth 16 | 114,732 | `4fdfc5665c0d0979d659d0d003e560f3836b7a99272dea19b82508b1a93898c1` |
| PCM, two animations | 166,038 | `5bf308dec334c1bc05965cd21b2fb3a95ef88491c83b4b0cd64bbac89fd1defb` |

`na_game_tool -ifmt avx input.avx -ofmt imgseq output-%02d.ppm`
recovered all pixels. It returned three pictures for each single-animation
PCM file, six for the ADPCM file and four for the two-animation file.
The latter's last RGB24 image hashes to
`9357e52411e33cddc7c85921b13bdf18ab81f04ccfd2517b9e2bfaca319fc898`.
The same tool's WAV output contained 1,920 frames of 8-bit stereo silence
for the depth-8 file and 7,680 frames of 16-bit stereo silence for the
ADPCM file. This verifies the synthetic audio layouts. Tail draining and
sound synchronization with original AVX files still need native checks.
Original captures are also needed to settle nonzero opaque words, wide
coded strides and alternate block padding.
