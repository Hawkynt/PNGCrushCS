# ILDA Image Data Transfer Format

Issue #1285. Normative source: [ILDA IDTF revision 011 (2014-11-16)](https://www.ilda.com/resources/StandardsDocs/ILDA_IDTF14_rev011.pdf), sections 3–5 and appendix A. The [MIT/Apache-2.0 Rust implementation](https://docs.rs/crate/ilda-idtf/0.1.0) is a compatible reference for section layouts; the [Librempeg demuxer and renderer](https://github.com/librempeg/librempeg) are GPL-3.0-or-later (current file headers) and used only to establish observable behavior. No expressive code is imported. [ILDA's technical page](https://www.ilda.com/technical.htm) lists an official test archive; the Rust project also lists separately licensed samples. Do not redistribute samples without checking their individual terms.

## Wire and packet contract

Each section starts with a 32-byte header: magic ILDA, three reserved bytes, format byte, 8-byte name, 8-byte company, big-endian unsigned record count, frame/palette number, total frames, projector byte, reserved byte. Record widths for format 0 (XYZ indexed), 1 (XY indexed), 2 (RGB palette), 4 (XYZ true color), 5 (XY true color) are 8, 6, 3, 10, 8 respectively. Coordinates are signed big-endian 16-bit. Point status bit 6 blanks the destination, bit 7 marks the last point; remaining bits are reserved. Indexed colors are a byte; true color is BGR; palette entries are RGB. Format 3 was never ratified; other codes are unsupported. No compression, audio, subtitles, on-disk index, physical timing or raster geometry exists.

A packet contains one complete nonterminal section (header included, as in Librempeg), with the header number as PTS/DTS. A palette packet produces no image. Each projector is an independent video stream, assigned a dense stream index in first-appearance order, with the original projector byte retained in the section and stream private data. Palette sections are restart points; frame sections before the first palette are restart points too. After a palette update, no frame is marked as a restart point (even true-color), because later indexed frames may require that palette. Preview dimensions 1024×1024 and rate 10 fps are application conventions, not file metadata. Original frame numbers, totals, names, company, status flags, Z coordinates and palette ordering survive remuxing unchanged.

A zero-count frame header ends the file. The reader rejects empty files, truncated headers or records, palettes outside 2–256 records, unsupported formats and bytes after the terminator. For interoperability it also accepts physical EOF exactly at a complete section boundary (the ShowNET 255.ild sample omits the terminal header); the writer always emits a terminator. Reserved bytes are ignored when reading and retained when copying. The writer accepts only ILDA section packets, rejects mismatched projector/stream and malformed or terminal packets, and appends a canonical zero-count format-0 terminator. Terminal header fields are not frame metadata and are canonicalized. No arbitrary raster-to-laser conversion is provided.

## Preview

Orthographic XY projection, Z retained in packet data; signed coordinate extrema map inside the canvas, Y inverted. Start with a black canvas per frame. Draw the segment from the previous point to the current point using the current point's RGB unless it is blanked; repeated positions are drawn as a point. The first point establishes the starting position. A format-2 section replaces the palette for its projector; initialize with appendix A's 64 colors and white for unspecified indices (preview policy). Point count is authoritative, not the last-point flag. This is a screen preview, not a laser hardware driver.

## Observable behaviors

- Given any supported section, when demuxed, then the exact record bytes, header, count and frame number are retained.
- Given mixed projectors and palette changes, when demuxed and remuxed, then packet ordering, stream association and metadata are retained.
- Given a true-color or indexed point sequence, when decoded, then destination blanking suppresses the segment and palette changes affect only their projector.
- Given an unknown format, truncated input or invalid packet, when read or written, then reject with a named diagnostic and bounded allocation.
- Given raster-coded input, when muxed to ILDA, then refuse rather than invent a point list.

## Verification

Constructed byte fixtures cover the normative layouts. External comparison requires a Librempeg build with ILDA support; upstream FFmpeg is not assumed to include it. Use `ffmpeg -f ilda -video_size 1024x1024 -i in.ild -f framemd5 -pix_fmt rgb24 out.framemd5` with that build. Librempeg uses a single stream and a shared palette; multi-projector handling follows the normative standard instead. No external execution or real-sample validation is claimed yet.

## Real sample observations

The following files are available in [nannou's test_files corpus](https://github.com/nannou-org/ilda-idtf/tree/master/test_files). Their distribution terms are separate from the library's MIT license, so only factual header measurements are retained here. Set `ILDA_SAMPLE_DIR` to the local `test_files` directory to run the optional sample test. Counts and lengths were measured by independently walking section headers, not by executing the new reader or Librempeg.

| File | Bytes | Format | Frame point counts |
| --- | ---: | ---: | --- |
| ILDAsample/HIPHOP18.ILD | 37472 | 0 | 18 × 256 |
| ILDAsample/CanadaFlag.ild | 73232 | 0 | 25 × 362 |
| PeaceDoveAnim/PeaceDove8.ild | 71480 | 0 | 1153, 1013, 1054, 1145, 1166, 1142, 1083, 1143 |
| td/Horse.ILD | 19432 | 0 | 400, 400, 401, 400, 400, 400 |
| shownet/255.ild | 21392 | 5 | 2670; no terminal header |
