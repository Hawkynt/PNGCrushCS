# EVA animation (Tetsushi Yamamoto)

Scope: the HP palmtop EVA3, EVA4 and EVA5 animation containers, not Sharp's Extended Vector Animation or the unrelated MSX EVA format. Read-only as specified by issue #1259: no container writer or picture encoder.

## Wire layout

The four ASCII signature bytes identify the version. A byte comment follows, terminated by DOS EOF (0x1A); retain the original bytes without assuming a character encoding. The remaining header has the following fields in order:

| Field | EVA3/4 | EVA5 |
| --- | --- | --- |
| Frame count | u16 | u16 |
| Width, height | implicit 96, 92 | two u16 |
| Pixel depth | implicit 2 | u8 |
| Frames per second | u8 | u8 |
| Audio depth selector | absent | u8: 0 = 8 bits, 1 = 4 bits |
| Sample rate | absent | u16 |
| Audio block bytes | absent | u16 |
| Reserved | u8 | u8 |

Interpret u16 fields as little-endian (DOS/x86 convention; the secondary description does not explicitly state byte order). EVA3 stores 2208 packed bytes per picture. EVA4 prefixes each compressed picture with a u16 payload length. EVA5 puts the fixed-size audio block before that length and picture. No index is described.

Expose one video stream tagged with the version and, where the EVA5 audio block size is nonzero, a separate opaque audio stream named EVA5 audio (the source does not establish signedness, nibble order or channel count). Packet timestamps use the video frame ordinal in time base 1/fps; audio blocks use the same ordinal and time base, not an invented number of samples. A zero frame rate is unknown. All EVA3 pictures are independent; only the initial compressed picture is marked as a restart point. Do not infer further keyframes. Return slices of the original file in physical order. Reject missing terminators, incomplete headers, zero geometry/depth, unsupported audio selectors with sound, truncated blocks/lengths/pictures and trailing bytes after the declared frame count. No allocation based on declared image geometry is needed for demuxing.

## Picture decoding

EVA3 holds packed two-bit pixels. EVA4/5 RLE updates a packed picture, with a cursor reset to zero for each packet and the prior picture retained. High two bits of each command select the operation:

- 0: advance by bits 5..3, then consume and copy bits 2..0 literal bytes.
- 1: advance by the low six bits.
- 2: consume and copy the low six bits of count.
- 3: advance by bits 5..3, consume one value and fill bits 2..0 bytes.

Initial packed picture is zero-filled. Counts are literal, including zero; a repeat command consumes its value even for zero count. End of packet leaves untouched bytes unchanged. Refuse cursor overruns and missing literal/repeat bytes. Reject other pixel depths and non-byte-aligned rows at decode time, not demux time. Bound decoded pictures to 16 million pixels. Interpret packed pixels most significant pair first, rows top to bottom, with four evenly spaced grayscale values (0 through 255). Initial state, bit ordering, palette polarity, row ordering, zero-count semantics and the little-endian interpretation above are provisional conventions that must be checked against the original documentation/player and real files; the secondary source does not settle them.

## Observable behaviour

- Given each version's signature, comment and header, when opening it, then report declared dimensions, depth, timing and codec; the registry detects the signature, not a zeroed header.
- Given raw frames or sized RLE packets, when walking twice, then return the same payload boundaries, frame ordinals and key flags without copying.
- Given EVA5 with audio, when walking, then preserve each audio block before its corresponding picture with the declared audio depth and sampling rate.
- Given raw and compressed two-bit pictures, when decoding consecutive packets, then return the expected raster and retain skipped bytes. Given a malformed RLE command, then refuse it without mutating the prior picture.
- Given missing header or frame bytes, when reading the respective structure, then reject it without allocating from untrusted sizes.
- Given an EVA output request, then the registry refuses it by name because the format is intentionally read-only.

## Evidence

Sourcing rung 4: [MultimediaWiki EVA](https://wiki.multimedia.cx/index.php/EVA), revision 15873, describes all three headers and four RLE operations. No licence-compatible implementation or accessible original specification was found; no external implementation code was reused. The [S.U.P.E.R. archive](https://casio.ledudu.com/HPLX/super2.html) lists Yamamoto's 1997 EVA5FMT document, EVA 2.50 player and historical animation samples. The ZIP could not be retrieved here. The archive is a lead, not a verified corpus. The 2000 [MSX mailing-list discussion](https://www.mail-archive.com/msx@stack.nl/msg12048.html) explicitly distinguishes the palmtop format from MSX. Constructed vectors establish the stated interpretation only, not independent conformance. No mux/encoder oracle is applicable to the intentionally read-only scope.
