# Baldies animation (BAL) — evidence and implementation boundary

Issue [#1197](https://github.com/Hawkynt/PNGCrushCS/issues/1197).

## Provenance

- [MultimediaWiki: Baldies animation](https://wiki.multimedia.cx/index.php/Baldies_animation), revision 15837: chunk and RLE syntax.
- [Kostya, Some more game formats, 8 December 2024](https://codecs.multimedia.cx/2024/12/): DOS demos use BAL rather than the CD version's FLIC.
- [TrID definition](https://github.com/digipres/digipres.github.io/blob/a94ad492780f717ae2b3157b6e61f6ac5bd7b86f/_sources/registries/trid/triddefs_xml/defs/b/bal-baldies.trid.xml): five scanned files, matching the first two tags at offsets 0 and 6. The signature also records repeated TCIP tags with four zero bytes and C8 00 between them in those files; that observation is not a general chunk-size rule.
- [NihAV Game Tool](https://nihav.org/game_tool.html) 0.6.0 (GPL-3.0): intended behavioral oracle, BAL support introduced in 0.3.0. Archive could not be retrieved; no code was copied or translated and no oracle output is claimed.
- [DOS Games Archive](https://www.dosgamesarchive.com/download/baldies/): candidate demo archives, not inspected or confirmed to contain BAL.

No license-compatible implementation was located (rung 1); the incompatible reference (rung 2) is not accessible here. Rung 4 supplies the independently implemented, documented subset below. The constructed test vectors are not captured oracle output.

## Documented wire syntax

A file starts with ASCII INAE, a 16-bit segment frame count, and ASCII RLOC at offset 6. RLOC introduces a VGA palette. Each segment contains TCIP frame records. The first is intra-coded; later frames are differential. A TCIP record begins with a 32-bit field; the public description does not establish a general interpretation of that field. Differential data starts with a 16-bit line skip; each encoded line has a 16-bit pixel skip and size-prefixed RLE data.

The RLE command is a signed 8-bit value:

| Value | Operation | Additional input |
| --- | --- | --- |
| 1 through 127 | Copy that many palette indices | One byte per index |
| -128 through -1 | Repeat one palette index by the absolute value | One byte |
| 0 | Advance without altering the existing indices (inter only) | One unsigned byte |

The intra operation does not allow skips. A differential update retains the existing indices in skipped positions. Tags are byte sequences and may occur in compressed data; scanning for the next apparent tag cannot establish a frame boundary.

## Bounded RLE primitive contract

The caller supplies an already delimited command block and an already allocated destination span (whole intra image or a bounded inter line). Consume every byte of the command block. Return the number of destination positions traversed, including skipped positions. For intra blocks, require that the command block covers the entire destination. For inter blocks, leave the untouched suffix unchanged. A missing command operand, destination overrun or intra skip is invalid and raises InvalidDataException. The destination may contain a partially applied update on error; callers must discard it. No allocations or stream operations are needed. Input and destination must not alias.

The internal signature predicate requires both tags at the specified offsets; partial signatures are not sufficient. It does not claim that a matching file is structurally valid.

## Behavioral requirements

- Given both tags at their documented offsets, when probing, then recognize the signature; given either corrupt tag or fewer than ten bytes, reject it.
- Given an intra command block with copies and runs, when decoded, then every output index matches the constructed expected vector, including the extreme signed command values.
- Given an existing scanline and an inter command block with skips, copies and runs, when applied, then only the addressed pixels change.
- Given a truncated operand, excess output, incomplete intra coverage or forbidden intra skip, when applying the block, then report InvalidDataException without an out-of-bounds access.
- Given a complete real BAL segment, when demuxed, then emit one video packet per TCIP, preserve palette/segment changes and flag the first frame of each segment as intra. This is a future acceptance requirement, not implemented.
- Given independently verified decoded frames, when comparing RGB24 output, then agree pixel for pixel. This remains unverified.

## Unresolved format facts and registration gate

The available description does not establish the palette byte extent/expansion, frame dimensions, playback rate, byte ordering of all fields, full TCIP framing (especially the intra length and differential row termination), or any audio representation. Do not invent these values or assume an audio stream. Obtain representative DOS samples and/or inspect the reference for a precise independent specification before registering the reader. A reader must report controlled truncation after yielding complete packets, and metadata must not invent timing. No index is documented.

The issue explicitly scopes writing to read-only game playback; a fixture writer is optional and must be oracle-tested before claiming support. No production writer, codec, container or viewer registration is advertised by this partial implementation. Keep the missing-format entry until the container is implemented and validated. No new dependencies are needed for the documented primitive.
