# Harrow Media VDO (Artform)

## Sources and evidence

- https://wiki.multimedia.cx/index.php/Harrow_Media_VDO (documented binary layout)
- https://sembiance.com/fileFormatSamples/video/vdoVideo/ (public sample directory, including LOGO.VD and HEADING.VD; binary contents not retrieved)
- https://github.com/Sembiance/dexvert/blob/master/src/format/video/vdoVideo.js (identifies both .vdo and .vd; requires magic rather than extension alone)
- https://nihav.org/game_tool.html (na_game_tool 0.6.0, GPL-3.0 per issue #1278; independent oracle, not copied or executed)

- https://codecs.multimedia.cx/2023/06/ (June 23, 2023, Looking at even more game formats; author describes the high bit as unused, which does not establish the later wiki's skip/unknown operation distinction)

## Container contract

The primary extension is .vdo; .vd is also used in the public sample directory and identified by dexvert. The Artform signature, not the extension, determines the format.

Little-endian file header, 784 bytes: signature Artform followed by NUL (8 bytes), version (u16, 0 or 1), canvas width and height (u16 each, positive), unknown u16, palette (768 bytes). Preserve the palette in codec private data, and version and unknown word in container private data (four bytes in file order). One indexed 8-bit video stream with text codec ID vdo; no timing, audio, index, frame count or palette-change chunks are described by the reference. Do not invent these fields.

Each frame consists of a 16-byte header (x, y, width, height, each 16-bit; unknown u32; payload byte count u32) and that many bytes of RLE. The rectangle and unknown word are retained in the coded packet, together with the size field and payload: the rectangle is necessary for decoding delta frames. The documented empty-frame sentinel (canvas-sized offsets, negative canvas-sized dimensions, zero size) is preserved. Packets are walked lazily in file order; incomplete header or payload raises InvalidDataException after all complete packets. No keyframes or physical timestamps are asserted without evidence. The RLE data is opaque to the demuxer.

The documented RLE uses length-prefixed scanlines, with the upper two bits of each opcode selecting run, copy, skip or an undocumented operation, and the low six bits indicating length. The source does not establish palette scaling/order, exact scanline size semantics, zero-length behavior or operation 3. The earlier reverse-engineering note conflicts with the wiki about the high bit; neither establishes behavior across both versions. Do not claim pixel decoding or synthesize new RLE until those facts are independently established.

Packet-copy muxing is restricted to the same single video stream with exact palette and container private data; dimensions must fit the file header. Copy whole frame records verbatim after checking the declared length. Refuse incompatible stream metadata, explicit timing and additional streams rather than drop them. This is a packet-preservation writer, not a game-authoring encoder.

## Observable behavior

- Given a version 0 or 1 header and complete records, when demuxed, then stream dimensions, palette and every frame record are preserved, in order.
- Given those streams and packets, when remuxed, then the original bytes are reproduced, including unknown words and empty-frame records.
- Given a damaged signature or unsupported version, opening is refused.
- Given a truncated record, earlier complete records are yielded and the next read fails with InvalidDataException.
- Given a stream other than VDO or incompatible metadata, the writer refuses it.
- Given a VDO file, the registry discovers the reader by signature, independently of extension.

- Given a frame claiming a payload exceeding the remaining bytes, including the maximum u32, refuse before allocating or slicing.
- Given a header without records, preserve it verbatim; repeated packet enumeration and registry-based remux must behave like direct calls.

## Unverified

Real samples, packet-size interpretation, palette interpretation, RLE decoding, keyframe classification and oracle output remain unverified. The sample directory is discoverable but the files and tool archive were not retrievable in this environment. No claim is made for audio, palette changes or new encoded frames. Viewer playback and conversion requiring decoded pictures remain outside this packet-only implementation.
