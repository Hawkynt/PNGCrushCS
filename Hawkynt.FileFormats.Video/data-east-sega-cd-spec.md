# Data East / Wolf Team Sega CD FMV (BIN)

## Evidence and scope

The four record layouts below are derived from the published observations in
[scdtools, ReadWolfTeam](https://github.com/classiccoding/scdtools/blob/653b45e22216e41a1c954fb9a85b59c505d7519d/scdmoviedecode#L263-L420)
(GPL-2.0-or-later, sourcing rung 2). The [NihAV author's notes](https://codecs.multimedia.cx/2025/04/)
confirm the Road Avenger palette and sarc20 compression. [NihAV Game Tool](https://nihav.org/game_tool.html)
(GPL-3.0) is the intended independent decoding oracle. No implementation code is reused.
The [sample directory](https://samples.ffmpeg.org/game-formats/roadavenger/) lists DE04 and DE07.
Neither sample bytes nor the NihAV archive could be retrieved in this environment.

## Record layout

There is no global header or index. Each record occupies 10 or 12 logical
2048-byte CD sectors (not a raw 2352-byte disc image). All multibyte image
header fields are big-endian.

| Layout | Record bytes | Samples/channel | Picture data at 0x1040 |
| --- | --- | --- | --- |
| Cobra Command | 0x6000 | 0x7d0 | Raw 192×160, 4-bit tiles |
| Shared IPL.BIN | 0x6000 | 0x7d0 | sarc20 compressed |
| Road Avenger | 0x5000 | 0x640 | sarc20 compressed |
| Revenge of the Ninja | 0x5000 | 0x640 | Raw with dimension header |

Each channel occupies the start of its own sector, at 0 and 0x800.
Unused audio sector tails are zero. Samples are sign/magnitude 8-bit PCM;
the observed hardware rate rounds down to 12572 Hz
(12500000 / 384 × 0x317 / 0x800). Each record supplies one picture and one
stereo audio block. The video clock is derived from the audio block size
and sample rate, not from an explicit timestamp.

At 0x1000 is a 32-byte palette (16 Genesis colour words). The next 32 bytes
are reserved/identification data. The shared compressed intro has zero
identification bytes; the short compressed layout has nonzero identification.
The compressed header at 0x1040 is ASCII sarc20 followed by BE16 8.
A dimension header follows at 0x1048 for compressed records or 0x1040 for
the dimensioned raw records: bytes 01 01, width and height in 8×8 tiles,
and four zero bytes. Dimensions must remain constant. Raw tiles occupy
32 bytes per tile, followed by zero padding. Cobra Command's raw tiles
start at 0x1040 and end at 0x4c40. Compressed data starts at 0x1050 with a
BE16 count of two-byte tokens; each group of up to 16 tokens has a
two-byte flags word. Token framing must fit within the record. The
compression semantics belong to the separate picture decoder.

## Picture decoding subset

The scdtools observations describe row-major tiles, each 8 rows of 4 bytes,
high nibble before low nibble; the palette consists of big-endian words
with red in bits 1–3, green in 5–7 and blue in 9–11. The scdtools RGB24
export scales each masked four-bit component by 17 (0–238); this convention
is used until NihAV comparison establishes whether its expansion differs.

For sarc20 tokens, flags are consumed most-significant bit first. A clear
flag denotes two literal bytes. A set flag and token below 0x8000 denotes
a repeated low byte, twice the high byte plus two bytes. A token in
0x8000–0xbfff references an absolute even output position (bits 4–13
times two) for twice the low nibble plus four bytes. Only copies entirely
within the already reconstructed picture are supported. The source does
not establish the meaning of out-of-range references or 0xc000–0xffff
tokens; refuse those explicitly rather than substitute black pixels.
The reconstructed tile size must match exactly. Neither trailing
compressed padding nor unused bits in the last flags word are decoded.
Each packet carries its own palette, including changes between frames.
This subset has no claim of external oracle parity.

## Container contract

The reader exposes video stream 0 (codec IDs avenger, ccommand or
ninja-bin; the shared IPL variant uses avenger, since the originating game
is not identified by that layout) and stereo audio stream 1 (codec ID
sega-pcm-sm8). Video packets retain the complete visual area, starting at
0x1000, including palette, identification, encoded tile bytes and padding.
Audio packets interleave the original sign/magnitude sample bytes without
conversion. A separate linear PCM conversion produces unsigned PCM8
(center 128) with the RF5C164 hardware convention: bit 7 set means
positive, clear means negative, bits 0–6 magnitude. Both zero
representations yield 128. Byte 0xff is the hardware loop marker, not a
linear sample; conversion refuses it because the container has no loop
address. The [MAME device model](https://sources.debian.org/src/mame/0.289%2Bdfsg1-1/src/devices/sound/rf5c68.cpp)
documents this polarity and marker behavior; scdtools WAV export uses
the opposite polarity, so exact NihAV PCM parity still needs measurement.
Remuxing must retain even the original zero representations and any
marker bytes, independent of linear conversion. Video and audio use a common 1/12572 time base; PTS/DTS start
at zero and increase by the samples per channel, with the same duration.
Raw video is intra; compressed key-frame status remains conservative
until the decoder's dependencies have been verified.

Probe checks a complete first record, audio padding, image header and
bounds; all-zero input is never identified. The unmarked Cobra layout is
necessarily heuristic and is checked only after the marked layouts.
The dimensioned raw marker requires both 0x0101 and the four reserved zero
bytes, as in the reference probe. The first two bytes alone are valid
packed pixels in Cobra Command and are not sufficient to choose Ninja.
After the first record establishes the layout, later records are checked
against it rather than probed anew. A silent black Cobra frame and a
short compressed frame without identification bytes remain valid.
A corrupted explicit marker is rejected rather than retried as raw where
its remaining identifying bytes are recognisable. No claim is made that
a changed PCM byte or every arbitrary corruption can be detected.

Packet-copy muxing is restricted to this packet representation and fixed
record timing; it regenerates zero audio padding, keeps the full visual
area and refuses unsupported streams, incomplete pairs, changed geometry
and inconsistent timestamps. Unknown compressed token semantics do not
prevent packet copying: token framing is checked without decoding the
picture. Extra codec/stream private data or nontrivial packet fragments
have no representation in these records and must be refused instead of
being discarded. It is not a game authoring encoder. There is
no claim of compatibility with an arbitrary new clip or disc image.

## Observable behaviour

- Given each of the four constructed record layouts, when demuxed, then
  stream IDs, dimensions, stereo sample order, palette bytes, packet
  counts and timestamps match the layout.
- Given complete records followed by a partial record, when packets are
  enumerated, then complete records remain available and the incomplete
  record raises InvalidDataException.
- Given malformed dimensions, invalid token framing or a damaged marker,
  when probed or parsed, then it is refused without allocating from
  unchecked sizes.
- Given the reader's packets, when remuxed and read again, then bytes and
  timing are preserved for the supported zero-padding layout.
- Given a generic BIN of zero bytes, when probed, then it is not claimed.
- Given Cobra pixels starting with 01 01 but nonzero reserved-header positions,
  when probed, then they are interpreted as raw tile bytes, not a Ninja header.
- Given structurally valid but undecodable compressed tokens, when copied,
  then all original bytes survive even though decoding refuses the token.
- Given extra stream private data or nontrivial packet fragmentation,
  when muxing, then the unsupported data is refused.
- Given raw or supported sarc20 tile bytes, when decoded, then RGB pixels use the palette of that packet in raster order; unsupported token modes fail by name.

## External conformance tests

Set `NIHAV_GAME_TOOL` to an absolute path to the executable from
[version 0.6.0](https://nihav.org/game_tool.html) and `DATA_EAST_SEGA_CD_SAMPLES`
to a directory of extracted BIN clips (not whole-disc images). Decompress
the two FFmpeg-hosted Road Avenger samples first. Place other game clips
in the same directory or subdirectories; the stream codec ID determines
the NihAV format argument. The external test converts each original
and its remux to AVI, uses FFmpeg to export RGB24 and unsigned PCM8,
checks dimensions, frame count and audio geometry, and compares decoded
frames and audio byte for byte. It also checks the remux against the
original file. The test is inconclusive only when prerequisites are
absent; a format refusal or mismatch with prerequisites present is a
failure. The `EncoderOracleTests` case uses a constructed raw fixture
with a changing palette to exercise the packet-copy writer independently.
No oracle pass is claimed until these tests actually execute successfully.

## Verification still required

Run NihAV against real files for all four layouts; confirm rate, packet
boundaries, palette expansion, PCM sample conversion, key-frame semantics
and the short/long identification heuristic. Independently verify the supported tile/palette decoder, establish and
implement the unresolved sarc20 token modes and any required audio decoder
before claiming complete viewer playback or conversion. The issue's game-authoring
restriction remains in force. Constructed packet tests are not oracle
verification.
