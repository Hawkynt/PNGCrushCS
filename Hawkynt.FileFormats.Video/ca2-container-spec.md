# Microcosm CA2 container specification

## Evidence and scope

- [MultimediaWiki CA2](https://wiki.multimedia.cx/index.php/CA2): a one-byte palette count, BRG triplets, 16-bit zero frame marker followed by 16-bit frame size, zero size terminates the file. Four independently coded column groups per picture; five RLE methods.
- [Kostya's reverse-engineering notes, 2024-09-12](https://codecs.multimedia.cx/2024/09/a-look-on-some-of-psygnosis-formats/): four 80 × 200 planes interleaved to 320 × 200; pictures depend on the picture two positions earlier.
- [NihAV game tool](https://nihav.org/game_tool.html) 0.6.0 (GPL-3.0, rung 2) is the intended independent oracle; no source is copied or translated. No compatible implementation was located. The public text is rung 4.
- [Sample directory](https://sembiance.com/fileFormatSamples/video/ca2Video/) lists six files: BRIEFA1.CA2 (36,991 bytes), BVISOR.CA2 (334,750), GARV8B.CA2 (860,342), SUITIN.CA2 (1,054,483), T2.CA2 (852,305), and Z.CA2 (443,170). Sample bytes and oracle archive could not be retrieved for this change. Do not treat the constructed fixtures as oracle evidence.

## Container contract

The first byte is a nonzero palette count N, followed by 3N bytes in native BRG order. Keep the complete count and palette in codec-private data, without channel conversion. There is one 320 × 200 paletted video stream named ca2 (internal four-byte tag `CA2 `). No audio, palette-change records, index, timestamps, frame rate or other metadata are described by the sources. Do not fabricate these fields or silently discard additional streams. The codec payload is opaque; its five compression modes and two prediction chains belong to a separate decoder.

After the palette, each record begins with two zero bytes and a 16-bit size. A zero size ends the sequence. The public description does not specify byte order or whether size counts the record prefix. Until independently verified, support only the interpretation in which size counts the bytes after the four-byte prefix; determine byte order from consistent record boundaries, not from platform assumptions. If neither interpretation can establish a boundary, or distinct interpretations remain ambiguous, refuse rather than guess. Preserve the selected original prefix on each packet so packet-copy muxing need not invent a wire convention. No signature is claimed; explicit format or extension selection is required.

A packet walk returns complete frames in storage order and reports incomplete headers, payloads, missing terminators or unexpected trailing bytes with InvalidDataException. No packet is allocated from a length field. Do not advertise random access or inferred key frames. A writer accepts only a CA2 stream with a valid native palette and original frame prefixes, preserves packet bytes, and writes the zero terminator. The finished file must not admit two distinct complete packet walks under opposite byte orders, even if each individual input packet has a consistent prefix. Byte-order-neutral records (equal size bytes) remain valid. It is not a CA2 encoder; arbitrary RGB frames, audio and unsupported metadata cannot be saved as CA2.

## Scalable-RLE picture contract (provisional wire interpretation)

The published description defines four 80 × 200 groups of columns. Within a group, positions advance in row order; group g, position p maps to display pixel (4 × (p mod 80) + g, p / 80). Picture n updates picture n−2, not n−1. The two prediction histories are independent; a first picture on either chain must initialize every pixel, because no initial background is specified. Retain the previous picture on a malformed update.

The mode selector is interpreted as one byte immediately preceding each group. Each group ends with its mode's terminator; the next byte begins the next group. A complete packet must contain exactly four terminated groups. No trailing bytes, out-of-range palette indices, truncated commands, or writes/skips outside the 16,000-position group are accepted. Palette bytes are exposed as RGB triplets reordered from the documented BRG triplets, without assuming undocumented VGA scaling.

| Mode | Command ranges and actions |
| --- | --- |
| 0 | 00 00 terminates; 00 count value repeats value count times; 01–7F advances that many unchanged positions; 80–FF copies 256 minus command literal bytes |
| 1 | 00–7F masks seven positions, high bit first (read one index for each set bit); 80–BF skips C0 minus command positions; C0 terminates; C1–FF reads two indices and writes command minus C0 alternating pixels |
| 2 | 00–7F writes one index; 81 terminates; other 80–FF skips 256 minus command positions |
| 3 | Like mode 1 with 16-bit commands: 0000–7FFF masks fifteen positions, 8000–BFFF skips C000 minus command positions, C000 terminates, C001–FFFF writes command minus C000 alternating indices |
| 4 | Mode 1's masks, terminator and alternating runs; 80–9F skips command minus 80 positions; A0–BF skips command minus A0 pairs of 80-position lines |

For 16-bit mode 3 commands the documentation omits endianness. Try both complete packet interpretations; choose the only valid one, or accept equivalent decoded index buffers. Refuse distinct valid pictures. The one-byte mode selector, row order, palette precision, frame-size basis, initial state and timing remain unconfirmed against a real file. Do not claim independent conformance.

The viewer can use a recognized filename extension when no signature is detected, without promoting CA2 to a global signature match. Packet-copy save uses the existing writer; pixel conversion out uses a registered destination encoder and the viewer's existing 25 fps fallback if no source cadence is known. Encoding new CA2 pictures is not supported (read-only game playback format).

## Behavioral scenarios

- Given a palette and unambiguous sequence of records, when demuxed, then the stream retains the palette and each packet retains its payload and framing.
- Given demuxed packets, when remuxed, then the resulting bytes are identical.
- Given a complete prefix of records followed by a truncated record, when enumerated, then complete packets are returned before an InvalidDataException.
- Given an ambiguous or invalid record boundary, when enumerated, then no guessed packet is returned.
- Given an unrelated stream or a packet without compatible framing, when muxed, then the writer refuses by name.
- Given a packet sequence whose serialized bytes admit two distinct complete packet walks, when finished, then the writer refuses the ambiguous file instead of emitting a file the reader cannot parse.

- Given two independently initialized prediction chains and an update in any of the five modes, when decoded, then only the specified positions change on the correct chain; interleaved columns and native palette ordering are preserved.
- Given invalid indices, oversized commands, missing terminators, or an uninitialized prediction, when decoded, then the update is rejected without advancing the history.
- Given a signatureless constructed CA2 film, when opened in the viewer, then it can be stepped forward and backward, packet-copy saved and converted out.

- Given a constructed three-picture clip (two mode-0 intra pictures and one mode-2 unchanged update), when the last record is truncated at any byte inside its header or payload, then both preceding pictures decode identically to the complete clip and the next step reports InvalidDataException.
- Given the same clip generated by the packet-copy writer, when NihAV alone is installed, then the fixture can be checked without a game sample: the oracle must accept the file and match each decoded RGB24 picture. The separately configured corpus test still checks real files.

## Remaining conformance work

Confirm size semantics, byte order, palette scaling and playback cadence against the listed sample and NihAV. The generated-fixture oracle test needs only NA_GAME_TOOL; the real-file test also needs CA2_SAMPLE. Compare each expanded RGB24 picture with the independent oracle; do not mark the writer verified until the oracle reads it. The decoder and viewer paths are provisional until validated. New CA2 encoding is outside the read-only playback scope; the muxer only accepts existing packets. The issue's generic audio and mid-stream palette tests are not supported by the documented CA2 layout.
