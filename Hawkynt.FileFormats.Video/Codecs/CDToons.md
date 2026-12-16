# CDToons (Broderbund Living Books), QkBk

Behavioral specification derived from [FFmpeg's CDToons decoder](https://ffmpeg.org/doxygen/8.1/cdtoons_8c_source.html), copyright (C) 2020 Alyssa Milburn, LGPL-2.1-or-later (sourcing rung 1). No vendor specification or public sample corpus was located. All multibyte fields are big-endian.

## Packet

A 44-byte header: version at 0 (observed 9, ignored by the reference), frame number at 2, background index at 7, definition count at 28, definition offset at 30, placement count (byte) at 34, palette ID at 36 and palette-set flag at 38. Other header fields (including clip and dirty rectangles) are not interpreted by the reference. The definition offset must be within the packet and after all placements.

Placements start at byte 44, each 10 bytes: ID, signed top, signed left, bottom, signed right. The first placement with ID zero clears the canvas to the background index; right zero means no drawing. Missing definitions are skipped (as when seeking). A definition consists of ID (0–1199), flags, 32-bit total size including its 14-byte header, start/end frame, and two reserved bytes. Active IDs cannot be redefined. Definitions expire after rendering when end frame is no greater than the current frame. Sprite payload starts with height, width, ten bytes of auxiliary data, then row data.

Each row starts with a 16-bit byte length excluding the length word. An opcode's low seven bits plus one give the number of pixels; high bit clear means literal indices, high bit set means one repeated index. A repeated zero leaves the underlying pixels intact; a literal zero writes index zero. Signed placement clips against the canvas. Excess run pixels beyond the row are clipped; missing opcode bytes are invalid.

Palette definitions have exactly 1536 bytes: 256 big-endian RGB16 triples, of which the high bytes are used. Palette ID zero, the last selected ID, or a nonzero palette-set flag does not change palette colors (the latter does change the remembered ID). Index zero is transparent black; other entries are opaque after the first palette is loaded. A palette-only packet recolors retained indices.

Following definitions are tagged blocks (four-byte tag and 32-bit size including header). Unknown tags are skipped by size. Diff has a 16-bit count and eight ignored bytes, then rectangles: signed top/left, bottom/right, 32-bit size (reference stores it in a 16-bit variable), width/height, four ignored bytes and RLE data of size minus eight. Diff rendering precedes and replaces placements and palette changes. The reference does not interpret the Diff outer size. Zero-length packets repeat an existing picture in this package; a first empty packet is invalid. Malformed packets are rejected; discard the decoder after such a failure. The managed canvas and sprite cache are limited to 64 Mi pixels and 256 MiB respectively.

## Writer

Emit independent full-canvas literal RLE sprites plus a full palette per packet, with a background-clear placement and alternating palette IDs (1 and 2), sprite ID 3, immediate definition expiry, and monotonically wrapping frame IDs. Literal zero represents transparent black, not a skip. Up to 255 distinct opaque RGB colors plus transparent black are representable; other alpha or excess colors are refused rather than quantized. No arbitrary sprite optimization is claimed. MOV sample entry QkBk, depth 8, no external configuration.

## Observable behavior

- Given a background clear and a placed sprite, when decoding, then repeated zero preserves the background and literal zero overwrites it.
- Given a second palette definition and no placement, when decoding, then indices are retained and colors change, and the previous returned frame is unchanged.
- Given a clipped or embedded sprite, when decoding, then only visible pixels change.
- Given truncated fields or invalid lengths, when decoding, then InvalidDataException is raised rather than reading beyond the packet.
- Given a representable image, when encoding and decoding in a fresh decoder, then the rendered pixels are identical. A MOV-wrapped encoded stream must also decode through FFmpeg; this is not a verified claim until the test runs.
- Given no real corpus, synthetic packets exercise the documented behavior; real-file compatibility remains unverified.
