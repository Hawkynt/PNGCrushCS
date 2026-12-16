# FM Towns MVB (BMAP): format investigation and acceptance specification

Status: incomplete wire specification; not registered as a supported format.
Tracking: [#1266](https://github.com/Hawkynt/PNGCrushCS/issues/1266).

## Identity and evidence

FM Towns MVB is Live Movie/Towns GEAR capture data, also used by TEATA-vison.
The contemporary [MVB2AVI 1.2 description](https://www.vector.co.jp/soft/towns/art/se014913.html)
says the converter handles image data only and that sound is inserted separately
with a video editor. This is evidence for image-only input to that converter,
not proof that every possible MVB variant lacks audio.

The issue supplies the following candidate identification predicate (not yet
verified against file bytes). All integer fields are unsigned little-endian.

| Offset | Size | Predicate |
| --- | --- | --- |
| 0 | 4 | ASCII `BMAP` |
| 4 | 4 | 1 through 10000 inclusive |
| 8 | 4 | 1 through 1024 inclusive |
| 12 | 4 | 1 through 1024 inclusive |

At least 16 bytes are needed to evaluate this predicate. These bounds are
identification rules, not a normative limit on the complete format. Do not
assign semantic names, a frame offset, pixel format or a time base from the
predicate alone. Extension: `.mvb`; oracle format name: `towns-mvb`.

## Sourcing and corpus

No licence-compatible decoder was identified in the FFmpeg/Librempeg search.
Rung 2 of AGENTS.md applies to the reference named by the issue,
[NihAV na_eofdec 0.1.5](https://nihav.org/eofdec.html). Its licence is reported
as GPL-3.0 in the issue; the archive licence must be checked on retrieval.
Do not translate source code; derive wire rules and observable behavior first.
The [dexvert format descriptor](https://github.com/Sembiance/dexvert/blob/a9fe8564c2e0b1aae1631529debc871bd0f6c6e9/src/format/video/fmTownsMVBVideo.js)
independently identifies the extension and names the same oracle, but does not
specify the wire format.

The [public sample directory](https://sembiance.com/fileFormatSamples/video/fmTownsMVBVideo/)
lists these files (sizes are from the directory listing, not measurements of
downloaded content):

| Sample | Listed bytes |
| --- | ---: |
| butt.mvb | 3763224 |
| horse.mvb | 1267224 |
| siba.mvb | 2342424 |
| tori.mvb | 1651224 |

The archive and sample byte downloads were unavailable during this
investigation. No sample hashes, decoded frame counts, timings or expected
pixel bytes are asserted. Sample redistribution rights are not established;
record hashes and reproducible external references rather than vendoring
unlicensed samples.

## Observable behavior (acceptance scenarios)

- Given a 16-byte candidate header satisfying the predicate, when probing
  MVB identity, then it is a candidate; given a changed signature byte, a
  zero or out-of-range field, or an incomplete header, then it is not a
  positive match. Exercise both inclusive boundaries for each numeric field.
  Confirm the actual corpus against this predicate before registering it.
- Given a valid sample, when opening and walking its packets, then streams,
  dimensions, timing, frame boundaries and decoded RGB24 frames agree with
  the reference. Capture frame counts and per-frame hashes for all four files.
- Given a valid sample cut inside a confirmed frame, when walking packets,
  then preceding complete frames remain available and an incomplete frame
  produces a controlled truncation error without oversized allocation.
- Given evidence of palette updates, when decoding consecutive frames, then
  the new palette becomes visible at the reference frame, not before.
- Given evidence of embedded audio, when demuxing, then its samples and
  timestamps agree with the reference. If audio is external for the supported
  layout, document the refusal rather than inventing an audio track.
- Given a confirmed legal raw/intra layout, when writing a synthetic fixture,
  then the independent oracle opens it and decoded pixels match the original.
  Packet-copy remux must preserve all representable packet data and metadata.
  Refuse layouts, streams or metadata that cannot be represented by name.
- Given a supported sample, when opening in Crush.Viewer, then playback,
  stepping and conversion use the same registered container and decoder.
  Only expose save when a legal writer exists.

## Remaining wire-specification work

Obtain the release archive and sample bytes, record their hashes, determine
header field meanings and lengths, pixel encodings, frame layout and timing,
and establish whether palette changes, compression, audio or an index exist.
Use `na_eofdec -f towns-mvb input.mvb output.avi` as the external decode oracle;
the published build command is `cargo build --release` (Rust 1.69 or newer).
Compare decoded RGB24 frame hashes and metadata; record the exact oracle
version and invocation. Establish raw/intra writing rules before implementing
a writer or claiming interoperability.

Implement the reader/writer against the existing video interfaces only once
the wire rules have been established. No runtime registration or capability
claim follows from the signature alone. The format remains in the missing
formats inventory until that work is complete.
