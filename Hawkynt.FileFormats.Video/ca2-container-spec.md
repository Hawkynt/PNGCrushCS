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

## Behavioral scenarios

- Given a palette and unambiguous sequence of records, when demuxed, then the stream retains the palette and each packet retains its payload and framing.
- Given demuxed packets, when remuxed, then the resulting bytes are identical.
- Given a complete prefix of records followed by a truncated record, when enumerated, then complete packets are returned before an InvalidDataException.
- Given an ambiguous or invalid record boundary, when enumerated, then no guessed packet is returned.
- Given an unrelated stream or a packet without compatible framing, when muxed, then the writer refuses by name.
- Given a packet sequence whose serialized bytes admit two distinct complete packet walks, when finished, then the writer refuses the ambiguous file instead of emitting a file the reader cannot parse.

## Remaining conformance work

Confirm size semantics, byte order, palette scaling and playback cadence against the listed sample and NihAV. Compare each expanded RGB24 picture with the independent oracle; do not mark the writer verified until the oracle reads it. Pixel decoding, encoding and viewer conversion remain unavailable until the scalable RLE codec is implemented and independently validated. The issue's generic audio and mid-stream palette tests are not supported by the documented CA2 layout.
