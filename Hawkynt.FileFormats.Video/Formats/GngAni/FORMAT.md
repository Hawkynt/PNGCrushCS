# Guts'n'Garters ANI — packet framing

Sources: [GnG ANI](https://wiki.multimedia.cx/index.php/GnG_ANI), [GnG 15](https://wiki.multimedia.cx/index.php/GnG_15), [NihAV game tool 0.6.0](https://nihav.org/game_tool.html). No compatible implementation located. NihAV is GPL-3.0; its release archive could not be retrieved here, and no code is reused. No real samples or oracle output have been obtained.

## Supported subset

The standalone ANI sprite archive has a 32-bit set count followed by that many 32-bit offsets. Multiply each offset by four and add four to locate the corresponding set. A set contains a 32-bit constant 1, a 32-bit frame count, and that many word offsets relative to the set start. A frame begins with 512 palette bytes, a four-byte initial pixel position and a two-byte marker (0x00FE). Following these are literal palette indices, FE followed by a skip count, and FF terminating the frame.

The initial implementation uses little-endian fields (consistent with the DOS platform; not independently confirmed). It supports increasing, non-overlapping offsets only; aliased or reordered offsets are refused pending evidence. Each set is one video stream, codec ID gg-ani, local tag GGAn. Each frame packet retains its palette, start position, marker, opcode bytes and any bytes up to the next indexed boundary. No dimensions, frame rate, timestamps or audio are invented: none are specified in the published description. Frames contain no documented inter-frame prediction. A complete frame can be read by index; truncation or a malformed opcode sequence raises InvalidDataException when the affected packet is requested. Counts and offsets must fit their enclosing ranges before allocation. No positive magic signature is claimed.

## Observable behaviour

- Given two sets with independent palettes, when demuxed, then stream order, frame order and packet bytes are preserved.
- Given a truncated final frame, when walking packets, then earlier complete frames are returned and the damaged frame is refused.
- Given an invalid count, set marker, backwards or out-of-range offset, when opened, then the index is refused without an unbounded allocation.
- Given a frame with no terminator or an incomplete skip, when read, then it is refused.
- Given a filename extension, when looking up the format, then ANI is available, but arbitrary bytes are not claimed by signature.

## Not supported

The .15 flavour has two documented image modes (320×240 indexed colour and 640×480 direct colour) with size-prefixed LZSS data. See the separate [GnG 15 packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Formats/Gng15/FORMAT.md) for the documented framing subset; the discriminator, LZSS dialect and outer archive/per-file compression wrappers remain unverified or unsupported. Pixel decoding, palette expansion, geometry, playback timing and audio are not established. ANI is read-only as requested by the issue; no verified writer or viewer playback/save is claimed. Constructed packet fixtures are not oracle vectors. Obtain the upstream source or lawful samples and compare with na_game_tool before claiming full support.
