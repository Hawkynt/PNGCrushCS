# Magic Lantern DIFF (Amiga)

## Evidence and scope

- [MultimediaWiki format notes](https://wiki.multimedia.cx/index.php/Magic_Lantern_DIFF), revision 15779 (15 May 2024).
- [NihAV na_eofdec 0.1.5](https://nihav.org/eofdec.html), GPL-3.0, is the intended independent decoder (`na_eofdec -f diff input.diff output.avi`). The archive was not retrievable during this investigation. No implementation code is copied.
- [May 2024 investigation](https://codecs.multimedia.cx/2024/05/oh-no-more-amiga-formats/) identifies the format, but supplies no further layout details.

Aminet's [ML-HAM6 package](https://aminet.net/package/pix/anim/ML-HAM6) confirms an original Magic Lantern 1.5 demo, dated 13 April 1994, containing `HAM6demo.diff` (351686 bytes uncompressed, LHA CRC 307c) and PlayDiff. Its publisher's readme identifies the HAM6 demo as 320 × 400 and HAM8 as 640 × 400. It also describes 8-bit frame-buffer demos (generally 640 × 480), a 15-bit Opalvision demo (640 × 200), 16/24-bit display support and stereo audio support. This establishes that display mode and audio must be investigated, not inferred from the five documented video chunk types.

The [Aminet mirror directory](https://ftpmirror2.infania.net/sites/aminet.net/pix/anim/) lists seven contemporary demo archives:

| Archive | Display |
| --- | --- |
| [ML-HAM6.lzh](https://aminet.net/pix/anim/ML-HAM6.lzh) | HAM6 |
| [ML-HAM8.lzh](https://aminet.net/pix/anim/ML-HAM8.lzh) | HAM8 (AGA) |
| [ML-EGS.lzh](https://aminet.net/pix/anim/ML-EGS.lzh) | EGS |
| [ML-OPAL.lzh](https://aminet.net/pix/anim/ML-OPAL.lzh) | Opalvision |
| [ML-PICASSO.lzh](https://aminet.net/pix/anim/ML-PICASSO.lzh) | Picasso II |
| [ML-RETINA.lzh](https://aminet.net/pix/anim/ML-RETINA.lzh) | Retina |
| [ML-SPECTRUM.lzh](https://aminet.net/pix/anim/ML-SPECTRUM.lzh) | Spectrum |

The archive downloads and the [na_eofdec source archive](https://nihav.org/na_eofdec-0.1.5.tar.bz2) were inaccessible from the available environment. No sample bytes have been inspected, and the archive contents (other than the HAM6 listing) and redistribution terms have not been verified. Extract the demos locally; do not vendor their artwork or player binaries without establishing permission. The following is a deliberately limited framing contract based on the published description, not a claim of playback interoperability.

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

## External sample validation

Set `DIFF_SAMPLES` to a directory of extracted `.diff` demos and `NA_EOFDEC` to the absolute path of the compiled na_eofdec executable. The opt-in conformance fixture checks signature, complete packet enumeration, truncation recovery and the number of pictures reported by the oracle's AVI. It does not claim RGB equivalence or full metadata validation. The tests are inconclusive when their required input is unavailable.
