# Magic Lantern DIFF (Amiga)

## Evidence and scope

- [MultimediaWiki format notes](https://wiki.multimedia.cx/index.php/Magic_Lantern_DIFF), revision 15779 (15 May 2024).
- [NihAV na_eofdec 0.1.5](https://nihav.org/eofdec.html), GPL-3.0, is the intended independent decoder (`na_eofdec -f diff input.diff output.avi`). The archive was not retrievable during this investigation. No implementation code is copied.
- [May 2024 investigation](https://codecs.multimedia.cx/2024/05/oh-no-more-amiga-formats/) identifies the format, but supplies no further layout details.

No confirmed sample was accessible. Historical Aminet catalog entries ML_EGS.lzh and ML_HAM6.lzh are potential leads, not verified fixtures. The following is a deliberately limited framing contract based on the published description, not a claim of playback interoperability.

## Framing contract

All integers interpreted by the reader are unsigned big-endian.

| Offset | Meaning |
| --- | --- |
| 0 | ASCII DIFF |
| 4 | 0x48A89A61 |
| 8 | reserved zero word |
| 12 | byte length of the following header body (often 30) |
| 16 | header body, retained verbatim |

After the header body, each chunk starts with a 32-bit type and a 32-bit payload size, then the payload. No alignment padding is described; the reader advances by the stated payload length. Known types are 6 (initial information), 9 (possible palette), 11 (whole-image RLE), 12 (line RLE), 22 (delta), 65535 (end marker). The index follows the marker; its internal interpretation is not established by the available notes.

The demuxer presents one opaque video stream tagged `diff`. Dimensions, bit depth, frame rate, time base and frame count remain unspecified rather than being fabricated. The header body is retained as codec private data. A packet comprises any consecutive type 6/9 chunks followed by one type 11/12/22 chunk, including their original eight-byte chunk headers. The coded data is a window into the source bytes. No timestamps, durations or independently decodable keyframe flags are asserted (palette and setup state may be inherited). Unknown chunk types and unattached setup/palette chunks are refused by name, not discarded. The public chunk walk exposes complete original chunks including the end marker; the index is not interpreted and is not required for sequential recovery. No muxer is registered: issue #1317 specifies a read-only format and the exact header/index semantics required to generate files are not established.

The published description identifies signed RLE controls, a 127 terminator and a 32-bit unpacked size prefix for intra frames; delta frames use horizontal or vertical skip/copy pairs with special handling of 255. The pixel layout, palette interpretation, exact extended skips and other details are insufficiently specified for an interoperable RGB decoder. This revision does not decode the compressed payload.

## Observable behaviour

- Given both magic words, detection recognizes DIFF; when either is changed or incomplete, it does not.
- Given a bounded header and complete setup/palette and frame chunks, a lazy walk returns the exact grouped bytes in file order, with unknown timing and no fabricated stream geometry.
- Given a palette update before a delta, its bytes accompany that delta, not the earlier frame.
- Given a later chunk truncated or declaring an oversized payload, previously yielded packets remain available and the next step throws InvalidDataException. Unknown chunks fail by type.
- Given an end marker, the sequential walk stops before the index. Missing marker is a truncation error; no random-access/index validation is claimed.
- Given a request to decode or mux, the registry refuses the unsupported operation by name.

The synthetic framing fixtures are not real playable files or oracle-captured vectors. Confirm the full header, palette, pixel modes, delta rules, packet timing, index and RGB output using actual files and na_eofdec before claiming complete support.
