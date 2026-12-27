# Microcosm CA2 container specification

## Evidence and scope

- [MultimediaWiki CA2](https://wiki.multimedia.cx/index.php/CA2): a one-byte palette count, BRG triplets, 16-bit zero frame marker followed by 16-bit frame size, zero size terminates the file. Four independently coded column groups per picture; five RLE methods.
- [Kostya's reverse-engineering notes, 2024-09-12](https://codecs.multimedia.cx/2024/09/a-look-on-some-of-psygnosis-formats/): four 80 × 200 planes interleaved to 320 × 200; pictures depend on the picture two positions earlier.
- [NihAV game tool](https://nihav.org/game_tool.html) 0.6.0 (GPL-3.0, rung 2) is the independent oracle and settled the record size, the group order and the 16-bit command layout; no source is copied or translated. No compatible implementation was located. The public text is rung 4.
- [Sample directory](https://sembiance.com/fileFormatSamples/video/ca2Video/) lists six files: BRIEFA1.CA2 (36,991 bytes), BVISOR.CA2 (334,750), GARV8B.CA2 (860,342), SUITIN.CA2 (1,054,483), T2.CA2 (852,305), and Z.CA2 (443,170). BRIEFA1, BVISOR and Z were inspected locally (not kept): every record size counts its four-byte prefix, sizes are little endian, and each file ends with eight zero bytes.

## Container contract

The first byte is a nonzero palette count N, followed by 3N bytes in native BRG order. Keep the complete count and palette in codec-private data, without channel conversion. There is one 320 × 200 paletted video stream named ca2 (internal four-byte tag `CA2 `). No audio, palette-change records, index, timestamps, frame rate or other metadata are described by the sources. Do not fabricate these fields or silently discard additional streams. The codec payload is opaque; its five compression modes and two prediction chains belong to a separate decoder.

After the palette, each record begins with two zero bytes and a little-endian 16-bit size that counts the whole record, its prefix included. A zero size ends the sequence; the original files follow that terminator with four more zero bytes, which the reader accepts (with or without them) and the writer always writes. Each packet keeps its original prefix as container-private data. No signature is claimed; explicit format or extension selection is required.

A packet walk returns complete frames in storage order and reports incomplete headers, sizes below five, payloads, missing terminators or unexpected trailing bytes with InvalidDataException. No packet is allocated from a length field. Do not advertise random access or inferred key frames. A writer accepts only a CA2 stream with a valid native palette, writes each record's prefix (refusing an original prefix that disagrees with the payload), preserves packet bytes, and writes the padded terminator. It is not a CA2 encoder; arbitrary RGB frames, audio and unsupported metadata cannot be saved as CA2.

## Scalable-RLE picture contract (provisional wire interpretation)

The published description defines four 80 × 200 groups of columns. Within a group, positions advance in row order; the g-th group of a packet, position p maps to display pixel (4 × (p mod 80) + (3 − g), p / 80): the first group fills the rightmost column of each four, as na_game_tool draws it. Picture n updates picture n−2, not n−1. The two prediction histories are independent and both start at index 0, as in na_game_tool (BRIEFA1.CA2 skips positions in its first pictures). Retain the previous picture on a malformed update.

The mode selector is interpreted as one byte immediately preceding each group. Each group ends with its mode's terminator; the next byte begins the next group. A complete packet must contain exactly four terminated groups. No trailing bytes, out-of-range palette indices, truncated commands, or writes outside the 16,000-position group are accepted; a skip may run into the 80 positions after the group (na_game_tool allows it) as long as nothing is written there. Palette bytes are exposed as RGB triplets reordered from the documented BRG triplets, without assuming undocumented VGA scaling.

| Mode | Command ranges and actions |
| --- | --- |
| 0 | 00 00 terminates; 00 count value repeats value count times; 01–7F advances that many unchanged positions; 80–FF copies 256 minus command literal bytes |
| 1 | 00–7F masks seven positions, high bit first (read one index for each set bit); 80–BF skips C0 minus command positions; C0 terminates; C1–FF reads two indices and writes command minus C0 alternating pixels |
| 2 | 00–7F writes one index; 81 terminates; other 80–FF skips 256 minus command positions |
| 3 | Like mode 1 with little-endian 16-bit commands: 0000–7FFF masks fifteen positions (the first byte's eight bits, then the second byte's low seven, each high bit first), 8000–BFFF skips C000 minus command positions, C000 terminates, C001–FFFF writes command minus C000 alternating indices |
| 4 | Mode 1's masks, terminator and alternating runs; 80–9F skips command minus 80 positions; A0–BF skips command minus A0 pairs of 80-position lines |

The 16-bit layout of mode 3 is na_game_tool's. Palette components are eight bits as stored (na_game_tool reads them so). The timing remains unconfirmed against the game.

The viewer can use a recognized filename extension when no signature is detected, without promoting CA2 to a global signature match. Packet-copy save uses the existing writer; pixel conversion out uses a registered destination encoder and the viewer's existing 25 fps fallback if no source cadence is known. Encoding new CA2 pictures is not supported (read-only game playback format).

## Behavioral scenarios

- Given a palette and unambiguous sequence of records, when demuxed, then the stream retains the palette and each packet retains its payload and framing.
- Given demuxed packets, when remuxed, then the resulting bytes are identical.
- Given a complete prefix of records followed by a truncated record, when enumerated, then complete packets are returned before an InvalidDataException.
- Given an ambiguous or invalid record boundary, when enumerated, then no guessed packet is returned.
- Given an unrelated stream or a packet without compatible framing, when muxed, then the writer refuses by name.
- Given a packet sequence whose serialized bytes admit two distinct complete packet walks, when finished, then the writer refuses the ambiguous file instead of emitting a file the reader cannot parse.

- Given two independently initialized prediction chains and an update in any of the five modes, when decoded, then only the specified positions change on the correct chain; interleaved columns and native palette ordering are preserved.
- Given invalid indices, oversized commands or missing terminators, when decoded, then the update is rejected without advancing the history. Given an update before any picture, it applies to a canvas of index 0.
- Given a signatureless constructed CA2 film, when opened in the viewer, then it can be stepped forward and backward, packet-copy saved and converted out.

- Given a constructed three-picture clip (two mode-0 intra pictures and one mode-2 unchanged update), when the last record is truncated at any byte inside its header or payload, then both preceding pictures decode identically to the complete clip and the next step reports InvalidDataException.
- Given the same clip generated by the packet-copy writer, when NihAV alone is installed, then the fixture can be checked without a game sample: the oracle accepts the file and matches each decoded RGB24 picture (`Ca2FixtureWriterCanBeReadByNihavWithoutGameSamples`). The separately configured corpus test (`CA2_SAMPLE`) checks real files.

## Remaining conformance work

Confirm the playback cadence against the game. The generated-fixture oracle test needs only NA_GAME_TOOL; the real-file test also needs CA2_SAMPLE. Compare each expanded RGB24 picture with the independent oracle; The decoder and viewer paths are provisional until validated. New CA2 encoding is outside the read-only playback scope; the muxer only accepts existing packets. The issue's generic audio and mid-stream palette tests are not supported by the documented CA2 layout.
