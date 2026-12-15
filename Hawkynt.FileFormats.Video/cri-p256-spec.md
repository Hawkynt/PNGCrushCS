# CRI P256 / B256 — evidence

Issue [#1220](https://github.com/Hawkynt/PNGCrushCS/issues/1220). Status: P256 frame decoding and encoding are **not implemented**. This document records what the published sources establish; it is not a P256 packet specification.

## Evidence

- [CRI's P256 overview, 2006-05-11](https://web.archive.org/web/20080503092606/http://www.cri-mw.co.jp/insidemw/10/index_j.htm): Nintendo DS Sofdec uses a 256-colour indexed representation, temporal correlation, selective redraw and redraw spread over frames. No DCT is used.
- [CRI's B256 article, 2007-04-18](https://web.archive.org/web/20070602010100/http://cri-ch.tv/iwai/363.shtml): each byte selects a variable-length symbol sequence; encoding aims to pack more symbols into fewer bytes and selects a suitable table. Its fruit example prints only some entries of an illustrative dictionary.
- [MultimediaWiki](https://wiki.multimedia.cx/index.php/CRI_P256) summarizes the same evidence; it is not an independent bitstream specification.
- [Archived XeNTaX thread](https://github.com/XeNTaXBackup/XeNTaXBackup.github.io/blob/2c6074a1bcb085e77f527fcf620620a4ee1e76da/markdown/CRI%20p256%20%28NDS%20sofdec%20codec%29_17305.md) reports a Resident Evil DS sample. The corresponding [archive](https://github.com/XeNTaXBackup/XeNTaXBackup.github.io/blob/2c6074a1bcb085e77f527fcf620620a4ee1e76da/file/13570_dm1.7z) was retrieved as base64 (Git blob a8703a7874ac48d55ce50eb8d7314a0de854ca64). The archive was not unpacked or decoded; its attribution, contents and rights are unverified. It is not a committed fixture.
- Unverified identification lead: [QuickBMS type-classification script](https://github.com/clowd81/rift_datamine_tools/blob/cbd1557ce06ffcbf28a5861b46b101103d563f8d/Audio%20Tools/func_getTYPE.bms#L382-L384) assigns `.p256` to the numeric value `0x0d0d0d0d`. This is a third-party heuristic, not a normative signature or a decoder. Check the actual archive contents and independent samples before inferring any file header or adding detection; no other packet fields or coding tables are established by this script.
- Searches of this repository, FFmpeg and public GitHub code did not identify a P256 decoder or encoder. TrueMotion 1 has a related vector-table concept but its predictor vectors and coding are format-specific, not evidence for P256.

Sourcing rung 3 (original author documentation); no reusable P256 implementation was found on the preceding rungs.

## What the B256 description establishes

Each encoded byte selects one of 256 codebook slots, and each slot holds a nonempty ordered sequence of symbols; decoding concatenates the selected sequences in input order, as in Tunstall coding. The author's example prints only some entries of an illustrative dictionary (200 = mrrm, 201 = mrrr, 253 = b, 254 = m, 255 = r, so 253 200 201 255 expands to bmrrmmrrrr). The real tables, their selection and their serialization are not published, so no implementation is attempted: one without the real tables would decode no actual stream.

## Explicitly unsupported

The sources do not publish the real B256 tables, their selection or serialization, palette entry encoding and updates, packet/frame headers and lengths, block layout, intra/inter prediction commands, skip/redraw syntax, key/repeat-frame rules, legal dimensions or the container/sample-description mapping. B256 is an entropy coding technique name in CRI's article; it is not independently established as a container FourCC. Do not register either P256 or B256, advertise a frame codec, or emit a synthetic P256 bitstream on this evidence.

A real stream and independent decoded frames (e.g. original runtime captures) or a documented compatible implementation are needed to establish these parts. The issue's writing field says read-only, while its title asks for encoding; neither reading nor writing of complete P256 frames is presently supported. No frame, container, viewer or oracle interoperability claim is made.
