# Caiman MXV container

Sources: [MultimediaWiki MXV](https://wiki.multimedia.cx/index.php/MXV), [reverse-engineering notes](https://codecs.multimedia.cx/2025/02/na_game_tool-another-letter/), [NihAV game tool](https://nihav.org/game_tool.html) (GPL-3.0, oracle only), [dexvert sample directory](https://sembiance.com/fileFormatSamples/video/yoMatiasMXV/). The latter lists eight files; bytes and oracle results are not available in this environment. No compatible source was located. This specification uses published factual layouts only, not translated code.

## Legacy variant

The 13-byte signature is ASCII `Archivo MXV.` followed by byte 26. The following fixed header is interpreted as little-endian (not explicitly stated by the wiki; requires sample confirmation):

| Offset | Bytes | Meaning |
| --- | --- | --- |
| 13 | 4 | video record count |
| 17 | 2 | width |
| 19 | 2 | height |
| 21 | 1 | pixel depth |
| 22 | 2 | nominal frames per second |
| 24 | 4 | audio record count |
| 28 | 2 | sample rate |
| 30 | 1 | sample depth |
| 31 | 1 | channels |
| 32 | 1 | unidentified header byte |

At byte 33 are video records (17 bytes each): absolute offset, stored size, expanded size, timestamp (four bytes each), flags (one byte). Audio offsets (four bytes each) follow the video table. Audio chunks contain one second of PCM; support byte-aligned 8/16-bit PCM. The video payload includes its optional palette and compressed or raw picture, unchanged. Flags 0, 1, 2 (bit positions) indicate palette, deflate and custom LZW respectively. Neither palette length nor pixel packing is needed to extract the opaque payload.

Video codec ID is `yo-mxv` (local tag MXV-space); packet private data preserves the last nine bytes of the table entry (expanded size, original timestamp, flags). Video timing uses nominal frame ordinal at the stated FPS, since timestamp units are not published. PCM uses a one-second time base and chunk ordinal. Interleave by nominal time, video first on ties. The reverse-engineer confirms 8-bit and 16-bit intra pictures; mark 16-bit pictures as keyframes, and 8-bit pictures only when they carry a palette. For other documented header depths (8–24), do not assert independence. Indexed packet access takes a stream index and zero-based ordinal, validates both, and reads only that entry. It does not imply decoding can start on a non-keyframe. Nominal metadata duration is the greater of video count/FPS and audio count seconds. Preserve the unknown header byte and unused header fields in stream-private data for packet-copy remux.

The writer accepts only legacy streams read by this reader and packet copies with their private fields; it reconstructs tables and relocates absolute offsets. It is not a game-authoring encoder. Refuse missing private fields, unsupported streams and non-contiguous nominal timestamps. All tables must fit before packet enumeration; each selected payload must lie after the tables and inside the file. A truncated later payload fails on enumeration, after complete earlier packets.

## Newer variant

After the same signature, FHDR, VTBL, ATBL, AHDR and DATA chunks describe the streams and data, with relative data offsets and Vorbis headers. Chunk framing, full header layout and timing are not established by the available documentation, and the published oracle does not handle this variant. Recognize an initial FHDR and refuse it by name; do not treat it as the legacy header. No new-variant writer.

A second newer-variant sample source is the [Yo Matías 6 archive listing](https://ia600601.us.archive.org/view_archive.php?archive=/30/items/yo-matias-6/Yo%20Matias%206.rar), identified by the reverse-engineer. It lists CaimanLogo.MXV, IntroduccionJuego.MXV and six music files; binary contents remain inaccessible. No MXV demuxer was found in the Librempeg format build list.

## Observable behaviour

- Given a legacy header and offset tables, when opened, then streams expose dimensions, rate and PCM geometry and packets preserve bytes, palette flags and original table fields.
- Given mixed streams, when enumerated, then nominal timestamps interleave and stream filtering retains only the selected stream.
- Given indexed packets, when requesting a particular ordinal, then only its entry is accessed, even if an earlier payload is corrupt; invalid indices throw ArgumentOutOfRangeException.
- Given mixed streams, when metadata is requested, then nominal duration reflects the longer stream. Unknown-depth video must not be presented as independently decodable.
- Given a legacy packet walk, when remuxed and reopened, then stream geometry, packet bytes and private fields agree.
- Given a truncated table or later payload, when opened or enumerated respectively, then InvalidDataException reports the damage without an allocation from the declared size.
- Given a wrong signature or an FHDR variant, when opened, then the reader refuses it.
- Given missing packet-copy metadata, when muxed, then the writer refuses rather than invents a compression mode.

## Outstanding verification

Real sample headers, byte order, timestamp semantics, PCM representation and palette-dependent decoding remain unverified. The opt-in corpus test `MxvEncoderOracleTests.LegacyCorpusRoundTripsThroughNihav` uses `MXV_SAMPLE_DIR` (directory containing original legacy MXV videos), `NA_GAME_TOOL` (absolute executable path), and the existing `FFmpegOracle` (`FFMPEG` or PATH). It invokes `na_game_tool -ifmt yo-mxv input.mxv -ofmt avi output.avi` following the existing DUK test's command syntax. Both original and remuxed files must decode, with matching video dimensions and frame counts, RGB24 pictures, and PCM payloads. Audio-only files and the FHDR variant are excluded from this AVI-specific test; the latter is refused by the reader. No sample redistributions or captured oracle outputs are claimed. The newer variant, codec decoding, viewer playback and independent oracle execution remain incomplete.
