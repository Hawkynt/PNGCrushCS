# JAM video (#1297)

Sources: [MultimediaWiki JAM](https://wiki.multimedia.cx/index.php/JAM), [format research](https://codecs.multimedia.cx/2022/09/looking-at-some-fmv-formats/), [DarkPlaces playback](https://github.com/DarkPlacesEngine/darkplaces/blob/master/cl_video_jamdecode.c) (GPL, behavior only), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, intended oracle). No external implementation code is reused. Public sample directory: https://sembiance.com/fileFormatSamples/video/jamVideo/ ; samples and oracle have not been executed.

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

Verification still required: actual sample corpus, NihAV frame-by-frame RGB24 comparison, palette semantics and frame-count convention, oracle output reading, viewer playback/remux and full CI.
