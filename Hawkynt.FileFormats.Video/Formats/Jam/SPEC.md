# JAM video (#1297)

Sources: [MultimediaWiki JAM](https://wiki.multimedia.cx/index.php/JAM), [format research](https://codecs.multimedia.cx/2022/09/looking-at-some-fmv-formats/), [DarkPlaces playback](https://github.com/DarkPlacesEngine/darkplaces/blob/master/cl_video_jamdecode.c) (GPL, behavior only), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, external oracle). No external implementation code is reused. [Public samples](https://sembiance.com/fileFormatSamples/video/jamVideo/).

## Container contract

All fields are little-endian unsigned 32-bit words. The 16-byte file header is magic JAM followed by NUL, width, height, declared picture count. Each chunk has a 16-byte prefix: type, compression method, total length including prefix, expanded length. Types 0, 2, 3 denote picture, palette and control. Methods 0, 1, 2 denote previous-picture LZSS, intra-picture LZSS and raw. A chunk is one packet with the entire prefix and payload intact; non-picture packets have no timestamps and do not increment the picture ordinal. No audio or index exists in this layout. A conventional 15 fps is used by DarkPlaces, not stored in the file; the declared count is advisory (DarkPlaces subtracts one, unlike the wiki). Do not manufacture a missing picture. Reject incomplete prefixes/payloads, impossible lengths and unknown types or picture methods. Keep control chunks opaque; their semantics are unknown.

Packet copy writing preserves all recognized chunks in order, derives the picture count for newly constructed streams and preserves the declared count for a demuxed stream. This is a fixture/remux writer, not a general JAM video encoder. The format has no stored timestamps; reject nonsequential timestamps if supplied. No claim of arbitrary video encoding or external audio support.

## Picture coding

One byte per pixel, palette RGB triples. Raw pictures have exactly width times height bytes. Compressed pictures use LE 32-bit flags, low bit first, one for literal, zero for LE 16-bit copy token. Copy count is 3 + high five bits; source position relative to current output position is low eleven bits minus 2081 (intra) or minus 1024 (previous frame). Copy only within valid source and destination ranges. Palette updates affect subsequent pictures; full raw palettes are supported, partial palette behavior is not verified. Control data is preserved without interpretation. No game-specific color correction is applied. Pictures depend on the palette state even when intra-coded.

## Observable behavior

- Given a valid header and interleaved palette, raw, intra, differential and control chunks, when enumerated, then packet bytes are preserved, picture ordinals alone advance and the declared dimensions/count are exposed.
- Given a complete picture followed by a truncated chunk, when enumerated, then the complete picture is returned before an InvalidDataException.
- Given a demuxed stream and packets, when remuxed, then the same bytes and stream metadata return.
- Given a modified signature, when probed, then JAM is not claimed.
- Given raw, intra and differential pictures with a palette update, when decoded, then indices and palette colors are preserved.
- Given malformed copy tokens or unsupported palette coding, when decoded, then a named error is reported rather than reading outside a buffer.

## Encoding indexed pictures

A frame is `width × height` palette indices in row order. Use raw mode
2 for a full indexed raster. In byte-oriented modes 0 and 1, use groups
of 32 tokens, each with a four-byte little-endian flag word preceding
its first token. Flag bit `i` is one for token `i` when that token is a
one-byte literal. The tokens in a group follow the flags in order. The
final group can have fewer tokens, with its remaining flag bits zero.
No end token is needed. Stop when exactly `width × height` indices have
been emitted. The expanded length field in the picture chunk has that
same value for all three modes.

For a match length `n` from 3 through 34, place `n - 3` in bits 11
through 15 of a little-endian word. The low 11 bits encode the source.

| Mode | Source coordinates at output index `i` | Low 11 bits |
| --- | --- | --- |
| 1, within the current picture | `i - distance`, with distance 34 through 2,081 | `2081 - distance` |
| 0, within the prior picture | `i + delta`, with delta −1,024 through +1,023 | `delta + 1024` |

Require every copied byte inside the appropriate picture. A mode-1
match must be entirely within already reconstructed bytes. A mode-0
picture requires a prior reconstructed picture, including when its last
picture was encoded in mode 2. A mode-0 encoder can still emit literals
for bytes with no profitable match. Raw and intra pictures require a
known palette to display, even when their indices do not depend on the
prior picture. Select mode and match strategy as writer parameters.

Use a type-2 raw chunk of 768 RGB bytes before the first picture and
whenever replacing the active palette. The new palette applies to the
following pictures. Palette records do not reset the prior index raster.
Preserve opaque type-3 control records for packet copy. Fresh creation of
control records and compressed or partial palettes needs a reference
producer. DarkPlaces renders its palette through a game-specific color
adjustment. The encoding profile stores the original RGB values.

The writer can preserve an explicit declared picture count in an existing
file. The authored vectors below use counts 3 and 4 for the same three
physical pictures. NihAV returns three pictures from both. DarkPlaces'
playback source subtracts one from the declared count, so retain that
convention for a specifically selected DarkPlaces-style profile.

### Independent verification

Use width 80 and height 32. For palette entry `i`, write red `i`, green
`3*i mod 256` and blue `255-i`. The raw frame pixel at flattened index
`i` is `(37*i + floor(i/80)) mod 256`.

The mode-1 picture starts with the 34 literals 0 through 33. Continue
copying at distance 34 in runs of up to 34 bytes until reaching index
2,104. Emit a literal from that same pattern when only one or two bytes
remain before that index. At index 2,104, copy three bytes from distance
2,081. For all remaining pixels emit `(35*i + 17) mod 256` as literals.

Replace the palette by RGB `255-i, i, 5*i mod 256`. The mode-0 picture
first copies 34 bytes from delta +1,023, then 34 from delta 0. Continue
copying from delta 0 in runs of up to 34 bytes to index 1,024, with
literals from the same source when fewer than three bytes remain. At
index 1,024 copy three bytes from delta −1,024. Finish using delta 0 in
runs up to 34, with literal 222 when fewer than three bytes remain.

| Vector | SHA-256 |
| --- | --- |
| File with declared count 3, 5,043 bytes | `bbe4481bbc4d9c6c73b17810384e4dc3d116464ec336c7cf4fd021ecb0906331` |
| File with declared count 4, 5,043 bytes | `2470f106b25fc35bf5dcd20da34f169175cad6f6ddbb254f7b722712398a1271` |
| Raw frame visible RGB24 | `f24d5a0a34abb7195c56fdce3c2f23478998befeecb539b040c1708192438ba2` |
| Intra frame visible RGB24 | `d7bdac7e71fa2de8f7586941fc6ee4d2e58379ccaa29341b02b9e0ccca0503b5` |
| Previous-frame copy visible RGB24 | `688bb27483675ef3bf52cfa0d1d33b5e42cc131c761bf67c9cf38a6abe406793` |

NihAV Game Tool 0.6.0 recovered all pixels from both files with
`na_game_tool -ifmt jam input.jam -ofmt imgseq output-%02d.ppm`. Hash the RGB raster after the PPM
header. This covers the 32-token group boundary, both limits for match
lengths and source distances, and a palette change immediately before a
predictive frame. Real game recordings and native control chunks remain
separate verification inputs.
