# Defcon 5 VID — implementation specification

Sources: [MultimediaWiki](https://wiki.multimedia.cx/index.php/Defcon_5_VID) and [reverse-engineering notes (October 2022)](https://codecs.multimedia.cx/2022/10/). The intended independent oracle is [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html) (`na_game_tool -f defcon5 input.vid output.avi`, GPL-3.0). Its distribution could not be retrieved in this environment. No compatible source or public sample was found. No upstream code is copied.

## Container contract

The published layout has eight consecutive 16-bit fields: frame count, width/8, height/8, audio channel-chunk length, palette information, an unknown word, initial palette start and initial palette count. Then follow three bytes per initial palette entry, one byte counting the square sizes, those size bytes, and one 16-bit frame length per frame. Frame records follow consecutively. There is no signature.

The public description does not specify byte order for the 16-bit header/table fields. The initial implementation uses little endian, as a provisional interpretation for constructed DOS fixtures, not a measured fact. The two unidentified words and the entire initial palette/size list are retained byte-for-byte.

Each frame is described as containing a palette update, two fixed-length channel chunks, and square-coded picture data. The exact palette-update prefix layout, audio sample representation and playback clock are not established by the available documentation. Do not invent these fields. The outer framing implementation therefore exposes a **compound data stream**, named `defcon5-frame`, preserving each complete frame record as an opaque packet; it does not advertise an independently playable video or audio stream. Width, height and count are available from the header. Packet ordinals are implicit; no physical timestamps or key-frame claims are invented.

The reader checks dimensions, palette range, square-size table, frame table and lengths before slicing. Frame payload truncation is reported during enumeration, after all preceding complete records have been yielded; trailing bytes are refused. Detection is extension/explicit-format only, not a positive signature match. The packet-copy writer accepts only that compound stream and its original header, rebuilds the frame count and length table, and rejects extraneous streams, unsupported metadata, empty records, records shorter than the two declared channel chunks, and lengths outside the 16-bit range. It is not a video encoder or a promise of playback by the game.

## Square-coded picture payload (independent of container framing)

The coded picture starts with a zeroed raster of 8-bit palette indices. For each square size from the header in stored order, read a colour byte. Zero ends that size's commands. Otherwise read pairs of offset bytes (high byte first); a high byte of FF ends that colour's offsets. Paint a square of the current size at each row-major pixel offset. Subsequent commands can overwrite earlier squares. After all sizes, consume one byte for each still-zero raster position in row-major order. A literal zero is legal and does not cause a second read. Reject missing command terminators, out-of-bounds squares, missing literal bytes and unconsumed bytes. Bound the caller-provided raster to 16 Mi pixels (implementation safety limit, not a wire-format limit) and never allocate from an unchecked offset.

This payload operation is independent of palette expansion and of the unresolved frame prefix. It is not registered as a stream decoder until the prefix and palette handling can be verified.

## Observable behaviour

- Given a constructed header and two frame records, opening and enumerating returns their exact byte boundaries in order, and remuxing reproduces the same file.
- Given a file truncated inside its final record, the earlier records are returned and enumeration then reports invalid data.
- Given an incomplete header/table, out-of-range palette or an empty frame, the reader reports invalid data.
- Given a square-paint payload with overlapping squares and literal pixels, the result matches the independently constructed index raster, including literal zero.
- Given an invalid offset or a truncated command/literal sequence, the payload decoder reports invalid data.

## Outstanding evidence

Obtain real VID files or execute NihAV to settle word endianness, frame palette prefix, fixed audio channel representation, rate, timing and RGB expansion. Then split the compound packets, register the actual video decoder, verify palette/audio and seeking behaviour, add the Viewer and external oracle cases, and only then remove the missing-format entry. Synthetic tests establish internal behaviour, not external compatibility.
