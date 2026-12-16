# Guts'n'Garters .15 packet framing

Source: [MultimediaWiki GnG 15](https://wiki.multimedia.cx/index.php/GnG_15).
[NihAV 0.6.0](https://nihav.org/game_tool.html) is the independent GPL-3.0
reference, but the release archive is inaccessible from this environment.
No source code was reused and no sample or captured oracle output is available.

## Layout contract and limits

The documented modes are indexed 320×240 with a 15-bit palette and direct
640×480 with 16-bit pixel data. In both, a 32-bit compressed length precedes
each LZSS payload. The reader interprets the initial indexed palette as 256
two-byte entries (512 bytes) once per file and the length as a little-endian
unsigned byte count. These interpretations are not independently verified.
The direct layout starts with the first length. A nonempty packet is required.
The compressed bytes remain opaque; the palette is retained verbatim as codec
private data. The local four-character tag is GG15 and codec ID is gg-15.
Dimensions and stored pixel depth are mode-specific; timing is unknown.

No native variant discriminator is documented. The typed reader accepts an
explicit mode (indexed or direct). Automatic opening checks both complete
packet layouts without decompressing or allocating based on payload length:
exactly one must have a nonempty sequence ending at EOF. Ambiguity is refused
rather than resolved by preference. A damaged/truncated file can be walked
using explicit mode selection; complete preceding packets are returned before
InvalidDataException on the affected packet. No positive signature is claimed.
A complete framing match does not establish that LZSS data is valid.

## Observable behaviour

- Given a direct file with two size-prefixed packets, opening and demuxing
  returns the exact two compressed payloads and direct-mode geometry.
- Given an indexed file with the initial palette and packet sequence, demux
  preserves that palette and exposes indexed-mode geometry.
- Given a file that fits both layouts, automatic opening refuses ambiguity;
  explicit selection reads the specified interpretation.
- Given a truncated packet header/payload, zero size or oversized length,
  explicit walking refuses the affected packet without allocating its size.
- Given a file with no complete layout, automatic opening refuses it.
- Given arbitrary bytes, the format does not claim a positive signature.

## Out of scope for this change

LZSS decoding, colour conversion, archive and per-file wrappers, playback
timing, audio, and sample/oracle conformance are not implemented or verified.
The issue specifies read-only writing scope; no fixture writer is registered.
The interpretations above must be checked against real files or NihAV before
claiming format completeness.
