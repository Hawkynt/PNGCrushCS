# CRI P256 / B256 — evidence and supported subset

Issue [#1220](https://github.com/Hawkynt/PNGCrushCS/issues/1220). Status: P256 frame decoding and encoding are **not implemented**. This document is authoritative for the isolated, documented B256 symbol operation, not a P256 packet specification.

## Evidence

- [CRI's P256 overview, 2006-05-11](https://web.archive.org/web/20080503092606/http://www.cri-mw.co.jp/insidemw/10/index_j.htm): Nintendo DS Sofdec uses a 256-colour indexed representation, temporal correlation, selective redraw and redraw spread over frames. No DCT is used.
- [CRI's B256 article, 2007-04-18](https://web.archive.org/web/20070602010100/http://cri-ch.tv/iwai/363.shtml): each byte selects a variable-length symbol sequence; encoding aims to pack more symbols into fewer bytes and selects a suitable table. Its fruit example prints only some entries of an illustrative dictionary.
- [MultimediaWiki](https://wiki.multimedia.cx/index.php/CRI_P256) summarizes the same evidence; it is not an independent bitstream specification.
- [Archived XeNTaX thread](https://github.com/XeNTaXBackup/XeNTaXBackup.github.io/blob/2c6074a1bcb085e77f527fcf620620a4ee1e76da/markdown/CRI%20p256%20%28NDS%20sofdec%20codec%29_17305.md) reports a Resident Evil DS sample. The corresponding [archive](https://github.com/XeNTaXBackup/XeNTaXBackup.github.io/blob/2c6074a1bcb085e77f527fcf620620a4ee1e76da/file/13570_dm1.7z) was retrieved as base64 (Git blob a8703a7874ac48d55ce50eb8d7314a0de854ca64). The archive was not unpacked or decoded; its attribution, contents and rights are unverified. It is not a committed fixture.
- Searches of this repository, FFmpeg and public GitHub code did not identify a P256 decoder or encoder. TrueMotion 1 has a related vector-table concept but its predictor vectors and coding are format-specific, not evidence for P256.

Sourcing rung 3 (original author documentation); no reusable P256 implementation was found on the preceding rungs.

## B256 symbol operation

A codebook has exactly 256 slots, one for each possible encoded byte. A defined slot contains a nonempty ordered sequence of symbols; an undefined slot has no known sequence. Here a symbol is represented by a byte for the internal operation; the actual P256 symbol alphabet is not established.

The internal operation receives the codebook from its caller, rather than inventing the actual tables. It decodes by concatenating the selected sequences in input order. It writes into a caller-provided bounded destination and returns the symbol count, leaving any unused tail untouched. A missing or empty entry or insufficient destination space is invalid data; reject before writing any symbols. A codebook of any size other than 256 is an argument error. Empty input expands to nothing.

Encoding the supplied symbol sequence uses only defined nonempty entries. It chooses an exact segmentation requiring the fewest encoded bytes. Equal-cost segmentations prefer the lowest byte at the first differing position. No padding or end marker is invented; unrepresentable input is refused. Empty input produces no bytes. This deterministic tie-break and bounded API are library decisions, not statements about CRI's original encoder.

### Observable behaviour (given / when / then)

| Given | When | Then |
| --- | --- | --- |
| The author's example entries 200 = mrrm, 201 = mrrr, 253 = b, 254 = m, 255 = r | Decode 253, 200, 201, 255 | The output is bmrrmmrrrr, in that order. |
| A supplied table containing b, m, r and mrrm | Encode bmrrm | The shortest exact representation is 253, 200. |
| A table with overlapping prefixes and an input whose longest initial phrase prevents completion | Encode | A shorter first phrase is selected if it permits the shortest complete representation. |
| Equal-cost representations | Encode | The lowest byte wins the tie. |
| Empty input | Decode or encode | Zero symbols or bytes, respectively. |
| A missing or empty slot, or a destination too small for expansion | Decode | InvalidDataException; the destination is unchanged. |
| A sequence not expressible using the supplied table | Encode | InvalidDataException. |
| A codebook with other than 256 slots | Decode or encode | ArgumentException. |
| 1000 deterministic single-byte mutations of a constructed code stream | Decode into a bounded destination | Either the exact concatenation is returned or invalid data is reported without modifying the destination. |

The author example is an independent source for the individual illustrative mappings, not an actual P256 fixture or a complete dictionary.

## Explicitly unsupported

The sources do not publish the real B256 tables, their selection or serialization, palette entry encoding and updates, packet/frame headers and lengths, block layout, intra/inter prediction commands, skip/redraw syntax, key/repeat-frame rules, legal dimensions or the container/sample-description mapping. B256 is an entropy coding technique name in CRI's article; it is not independently established as a container FourCC. Do not register either P256 or B256, advertise a frame codec, or emit a synthetic P256 bitstream on this evidence.

A real stream and independent decoded frames (e.g. original runtime captures) or a documented compatible implementation are needed to establish these parts. The issue's writing field says read-only, while its title asks for encoding; neither reading nor writing of complete P256 frames is presently supported. No frame, container, viewer or oracle interoperability claim is made.
