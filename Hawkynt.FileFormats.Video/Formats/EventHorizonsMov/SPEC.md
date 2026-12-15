# Event Horizons MOV (CGA) — container specification and evidence

Tracking: [#1260](https://github.com/Hawkynt/PNGCrushCS/issues/1260).

Status: incomplete wire specification; no reader or writer is registered. This
document records the established recognition predicate separately from the
requirements that still need wire-level evidence.

## Identity and recognition

Event Horizons MOV is a 1988 CGA animation format, not Apple QuickTime MOV.
The issue identifies monochrome high-resolution and four-colour low-resolution
modes, extension `.mov`, and the external decoder identifier `eh-mov`.

The following is a candidate recognition predicate, not a sufficient validation
of the container header:

| Offset | Size | Required value |
| --- | --- | --- |
| 0 | 1 | 1 |
| 1 | 1 | 0 or 1 |
| 2 | 1 | Unconstrained by the published recognition predicate |
| 3 | 2 | Little-endian unsigned integer in the inclusive range 2–256 |

At least five bytes are needed to evaluate this predicate. Its small number of
constrained bytes makes it weak; neither the extension nor this predicate alone
should take precedence over a positively identified QuickTime or other MOV
container. The semantics of the fields and full header length are not established
by the predicate. In particular, do not infer a frame count, timing, mode mapping,
compression method or chunk length from those values.

The predicate is corroborated by the factual byte ranges in
[dexvert's magic detector](https://github.com/Sembiance/dexvert/blob/master/src/program/detect/dexmagic.js);
[its format descriptor](https://github.com/Sembiance/dexvert/blob/master/src/format/video/evenHorizonsMOV.js)
also treats the magic as weak, disallows extension-only matching and delegates
conversion to `na_eofdec -f eh-mov`. No implementation code is reused.

## Evidence needed before registering a reader

- Full header layout, field meanings, valid version/mode values, and any reserved bytes.
- Frame record boundaries, lengths, terminators, packing, compression and inter-frame dependencies.
- Palette defaults, representation and update ordering (including whether the format
  actually supports palette updates).
- Timing and duration derivation, whether there is an index, and key-frame semantics.
- A legal minimal fixture for both modes and its independently decoded output.

Do not expose a reader or fixture writer until the applicable wire rules are known.
The issue's writing scope is playback-only with an optional minimal legal fixture
writer; a general-purpose production muxer must not be advertised on this evidence.

## Observable behaviour (acceptance scenarios)

| Given | When | Then |
| --- | --- | --- |
| A candidate header containing exactly five bytes and satisfying the predicate | The preliminary predicate is evaluated | It is a candidate, not proof of a valid file |
| A header shorter than five bytes, a different first byte, second byte outside 0–1, or little-endian value outside 2–256 | The preliminary predicate is evaluated | It is not a candidate |
| A valid monochrome or four-colour animation | The container is opened and packets are enumerated | Stream dimensions, timing, packet boundaries and key-frame flags agree with the reference; decoded RGB24 frames agree byte for byte |
| A valid animation with palette changes, if supported by the format | Frames are decoded in sequence | Palette changes first affect the same frame as the reference |
| A valid file truncated within a frame | Packets are enumerated | Complete preceding frames are preserved, and enumeration reports controlled invalid-data/truncation failure without oversized allocations |
| A QuickTime MOV or another registered MOV variant | Registry detection is performed | The correct container wins; extension-only matching does not claim it as Event Horizons MOV |
| A legal minimal raw/intra fixture, if its representation is established | A fixture is written and read by the reference | The reference accepts it and yields the expected pixels and frame count |

The first two scenarios describe the currently evidenced predicate only; they
are not sufficient executable tests for a demuxer. The remaining scenarios require
the missing wire layout or oracle data. Synthetic packets invented without that
layout would not be legal fixtures.

## Sourcing and verification

- [NihAV Exotic/Obscure Formats Decoder 0.1.5](https://nihav.org/eofdec.html)
  (October 2026) explicitly lists Event Horizons MOV support. The issue identifies
  its licence as GPL-3.0, so it is a rung-2 source for behavioural evidence, not
  reusable implementation code. Its source archive
  (`https://nihav.org/na_eofdec-0.1.5.tar.bz2`) could not be retrieved in this
  investigation; the licence and decoder contents were therefore not independently
  inspected.
- [MultimediaWiki](https://wiki.multimedia.cx/index.php/Event_Horizons_MOV) is
  cited in the issue but could not be retrieved in this investigation.
- No licence-compatible demuxer or verified sample corpus was located. The
  dexvert descriptor identifies a converter, not a second demuxer.
- No oracle was executed; no captured expected outputs, viewer tests, decoder
  registration or support-table changes are claimed.

Once the source archive is accessible, derive a written wire specification from
its observable behaviour without translating GPL code. Generate legal fixtures
and capture independent RGB24 output using
`na_eofdec -f eh-mov input.mov output.avi`. Add NUnit scenarios before implementing
the reader against the existing video container abstractions. Keep the missing
format inventory entry until the implementation meets the support criteria.
