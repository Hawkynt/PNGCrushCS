# Frankenstein BFC (Sega CD) — format specification and evidence gate

Tracking: [#1267](https://github.com/Hawkynt/PNGCrushCS/issues/1267).
Status: blocked on binary evidence; neither demux nor mux is implemented.

## Established facts

BFC is the multimedia format of the Sega CD release of Mary Shelley's Frankenstein.
The extension is `.bfc`. The [MultimediaWiki entry](https://wiki.multimedia.cx/index.php/BFC)
does not specify a signature or any binary fields. Mike Melanson's
[2002-10-24 exploration journal](https://multimedia.cx/mmentry-2002-10-24.html)
reports encountering the ASCII markers `PALL`, `FRME` and `FEND` in the game's
BFC files. Their offsets, framing, semantics and relationship to each other are not
established by that report. In particular, these are not an established file
signature, and scanning for them cannot establish packet boundaries.

The issue's writing scope explicitly specifies read-only. No writer is to be
registered unless a later specification establishes a supported output format.
The generic remux/writer-oracle acceptance criteria are therefore inapplicable
to the read-only scope. No codec mapping, timing, geometry, audio presence,
key-frame information or index layout is presently established.

## Provenance and corpus

Sourcing ladder: no existing package implementation or licence-compatible source
was located (rungs 0–1); no incompatible implementation or original specification
was located (rungs 2–3). Rung 4 supplies identification and observed marker names
only. No external implementation code has been reused. No oracle was located;
the existence of the sample files on the FFmpeg server does not establish FFmpeg
support.

The [FFmpeg sample directory](https://samples.ffmpeg.org/game-formats/segacd/frankenstein-bfc/)
and [MPlayer mirror](https://samples.mplayerhq.hu/game-formats/segacd/frankenstein-bfc/)
list the following four samples. The MD5 values are transcribed from the
[corpus checksum manifest](https://samples.ffmpeg.org/game-formats/segacd/frankenstein-bfc/md5sum),
not locally measured:

| File | Published MD5 |
| --- | --- |
| blank.bfc | fdca1aebf72827b7af6d3456fd1445d6 |
| gameover.bfc | 9c3db193777f4f5ca8c41bdaa7780dfe |
| newlogo.bfc | 7a4ab925a1401933a70ab849adbc5f1f |
| sony.bfc | b13a759272fccc21ba734156b3490064 |

The archive index, accompanying text and checksum manifest were readable on
2026-12-16. Binary retrieval of the smallest sample was not possible in the
current environment, from either indexed host; no byte-level measurements
were made. The checksums identify the evidence to acquire, not known-answer
decoder results.

## Required binary specification before implementation

1. Obtain the four samples and verify the published digests.
2. Determine the first 16 bytes and stable distinguishing fields in each file;
   check for overlap with existing registry probes.
3. Derive and document the record header, byte order, length units, alignment,
   nesting, termination, and whether marker bytes can appear in payloads.
   Validate the proposed layout by walking each entire sample without gaps
   or arbitrary resynchronisation.
4. Determine stream descriptions, codec tags, geometry, timing, key-frame
   rules, palette and other metadata handling, and any audio or index records.
   Use the game playback implementation or independently verified observations
   where a field cannot be determined from the samples alone.
5. Record a manifest of independently established packet offsets, lengths,
   stream ids, timestamps, flags and payload digests for each sample. Record
   the source of each value; unknown values must not be invented.

## Behaviour and acceptance criteria

These are requirements for a future reader, not tests that have passed:

| Given | When | Then |
| --- | --- | --- |
| Every verified corpus file | The registry probes its bytes | Only BFC claims it |
| Each corpus file with its first 16 bytes zeroed | The same probe runs | BFC does not claim it |
| A valid BFC file | Streams and packets are enumerated | Metadata and packet bytes, order, boundaries and timing match the independent manifest |
| A valid file truncated inside a verified record | Packets are enumerated | Complete preceding packets are retained and truncation is reported; the incomplete packet is not emitted |
| A malformed record length or index | The reader encounters it | It refuses the invalid record without overread, overflow or unbounded allocation |
| An unknown codec in an established stream | Demux and subsequent decode are requested | Demux preserves opaque packet bytes; decode refuses the unsupported codec by name |
| A known indexed stream, if the format defines one | Random access is requested | Key-frame access agrees with the independently verified index |
| BFC in the viewer | Save targets are listed | BFC is not advertised as writable under the current read-only scope |

Use the existing `IVideoContainerReader<T>`, `MediaStreamInfo`, `CodedPacket`
and source-generated registration contracts. Add original NUnit tests under
`Tests/Hawkynt.FileFormats.Video.Tests/Formats/` once independently established
byte layouts are available. Construct small fixtures from those layouts and
retain corpus-backed tests or captured expected manifests with provenance.
Do not register an extension-only probe or a fabricated packet format.

Keep the missing-formats entry until the reader is implemented and verified.
No README support claim, writer oracle, viewer playback claim or API reference
entry is warranted by the current evidence.
