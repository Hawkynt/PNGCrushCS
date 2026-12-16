# Knowledge Adventure MOV v2/v3 — evidence and implementation contract

Issue [#1304](https://github.com/Hawkynt/PNGCrushCS/issues/1304). Status: partial specification; not registered as a playable container.

## Provenance and scope

No compatible implementation was located in FFmpeg or the existing package (rungs 0/1).
The stated rung-2 reference is [NihAV Game Tool 0.6.0](https://nihav.org/game_tool.html),
GPL-3.0 according to the issue. The release page is accessible, but the source archive could
not be retrieved in this environment. No GPL implementation code is reused.
The [August 14](https://codecs.multimedia.cx/2026/08/again-on-knowledge-adventure-mov/)
and [August 31](https://codecs.multimedia.cx/2026/08/knowledge-adventure-movie-v2-v3-done/)
2026 reverse-engineering reports confirm the two signatures and the archive relationship.
The [Space Adventure wiki](https://wiki.multimedia.cx/index.php/Space_Adventure_MOV) describes
the separate KAMv layout, not either of these signatures. The
[sample directory](https://samples.ffmpeg.org/game-formats/space-adventure-mov/) lists five
MOV files, but their signatures and contents have not been independently checked.

Additional evidence: the Worlds.com importer at commit
[f3b8a2b](https://github.com/ilievaartem/Worlds.com/tree/f3b8a2b5bd39006a3f3f217065deb53a76dca207)
describes the archive in [legacy_media.py](https://github.com/ilievaartem/Worlds.com/blob/f3b8a2b5bd39006a3f3f217065deb53a76dca207/tools/legacy_media.py),
with a synthetic wrapper around a real movie in its [tests](https://github.com/ilievaartem/Worlds.com/blob/f3b8a2b5bd39006a3f3f217065deb53a76dca207/tools/test_media.py).
No compatible licence was established for that project. Only factual layout information is
used for an independent implementation; its code and fixtures are not copied.

## LzH3 member extraction (documented subset)

All multi-byte values below are little-endian. The outer envelope is not a video frame
stream: it reconstructs complete members, normally a movie and optionally audio.

| Offset | Meaning |
| --- | --- |
| 0 | Four literal bytes LzH3 |
| 12 | 32-bit unsigned member count N |
| 64 | N eight-byte records, meaning not yet established |
| 64 + 8*N | N zero-terminated member names |
| after names | Interleaved member fragments |

A fragment starts with a one-byte member selector and a two-byte unsigned length code.
For nonzero length codes, two further bytes precede the payload (meaning unestablished).
Payload length is the code plus one; selector zero addresses the last member, selector N-1
the first. Concatenate each member's fragments in physical order. A zero length code ends
the fragment sequence; clean EOF at a fragment boundary is also accepted by the reference
importer. The meaning of bytes after a terminator is not established.

The internal extractor accepts 1–8 members (conservative supported subset, not a proven format
maximum), requires complete name terminators and fragment bounds, and returns all member bytes
in header order, including audio and unidentified members. Names are preserved as bytes, not
decoded or used as paths. It refuses out-of-range selectors on data fragments, truncated fields
and payloads. Storage is bounded by the input length plus per-member overhead. No duration,
frame boundary or key-frame information is inferred from archive fragments.

## LzH2 evidence, not yet a complete binary contract

The author describes per-frame static Huffman tables, motion/raw/pattern tiles, palettes,
embedded PCM, transposed or bottom-up images and multi-strip stills. The
[Worlds indexed variant](https://github.com/ilievaartem/Worlds.com/blob/f3b8a2b5bd39006a3f3f217065deb53a76dca207/tools/lzh2.py)
provides the following limited header facts: 16-bit flags at offset 4, bit 7 for indexed
layout; 16-bit extra-header length at 28; first frame size at 30; base header 34 bytes.
When indexed and the first size is zero, the first index record at 34 + extra-header length
contains a 32-bit file offset and 16-bit frame size. The source describes subsequent sizes
as a chain but does not establish their field positions. Dimensions, timing, complete
packet prefixes, keyframe flags, audio fields, palette changes and index semantics remain
unresolved. Do not invent these values or use KAMv offsets.

### First-frame location (supported subset)

A bounded first-frame locator exposes the compressed first-frame range without claiming that
the frame itself is decodable. A sequential file has a nonzero first size and the first frame
starts at 34 + extra-header length. For indexed files with a zero first size and flag bit 7 set,
read the first six-byte index entry at that location; its absolute offset must be at or beyond
the end of the entry, and its size must exceed 16 bytes (the restriction used by the documented
Worlds adapter). Reject other zero-size headers as unsupported. Reject an incomplete fixed header,
extra header, index entry or frame, and any absolute offset outside the input. Preserve the
original bytes; do not normalize the index or reinterpret the frame as independently decodable.
This does not establish subsequent frame locations, dimensions or timing.

## Observable behavior

| Given | When | Then |
| --- | --- | --- |
| Two named members with alternating fragments | Extract | Return both complete byte sequences in header order |
| A fragment sequence split across member boundaries | Extract | Concatenate without changing payload bytes |
| An explicit zero length terminator or complete EOF | Extract | End the sequence without creating a packet |
| A missing name terminator, invalid selector or truncated fragment | Extract | Throw InvalidDataException; do not allocate from untrusted sizes |
| A different signature | Extract | Refuse it, including KAMv and QuickTime |
| A sequential header with an extra header and nonzero first size | Locate first frame | Return the exact range immediately after the extra header |
| An indexed header with zero first size and flag bit 7 | Locate first frame | Read the absolute offset and size from its first index entry |
| A truncated header/index/frame or overlapping index offset | Locate first frame | Throw InvalidDataException |
| A zero first size without the indexed flag | Locate first frame | Refuse with NotSupportedException |
| A real supported LzH2 movie (future) | Demux | Emit opaque video packets with correct stream dimensions, timing, key flags, palette state and audio |
| A real LzH3 wrapper (future) | Demux | Extract every member and expose video/audio with correct time bases |
| A partial final video frame (future) | Enumerate | Yield complete earlier frames, then report truncation |
| A supported source movie (future) | Compare with na_game_tool | Match frame count, RGB24 frame hashes and PCM samples for warning-free files |

## Remaining before registration

Recover the pinned reference and genuine v2/v3 samples; derive exact field semantics and
original known-answer tests. Implement lazy packet enumeration separately from codec decoding,
map codec tags, and compare against oracle output. A production writer is explicitly out of
scope under the issue's read-only policy unless packet-copy framing is established; do not
register a synthetic writer or claim oracle verification. Add any supported fixture writer
only after establishing legal framing. Viewer support, README registry row and removal from
the missing-format list depend on actual container support, not this archive helper.
