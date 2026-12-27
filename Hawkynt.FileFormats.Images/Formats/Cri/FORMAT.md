# Cintel RAW (CRI / DVCC)

## Format contract

One file is one scanned frame; a scanner image sequence consists of separate numbered files. There is no documented in-file frame index. The signature is LE32 1, LE32 4, ASCII DVCC. Each record is a little-endian uint32 tag and uint32 byte length followed by exactly that many bytes, without alignment.

| Tag | Contents |
| --- | --- |
| 1 | Signature, four bytes DVCC |
| 100 | At least four LE32 words: width, height, colour model, constant 1; retain any tail |
| 101 | LE32 zero |
| 102 | ASCII cintel_craw (optional trailing NUL): compressed payload |
| 103 | Sensor payload |
| 105 / 106 | Horizontal / vertical flip flag (first byte) |
| 107 | IEEE binary32 frame rate, little-endian |
| 119 | Four LE64 compressed tile byte lengths |

Unknown tags are skipped when decoding and retained as opaque records for file-level rewriting. Geometry and payload records are required, unique and bounded. Unsupported colour models, invalid known fields, short headers/records/samples, invalid tile sizes and geometries are refused. The decoder limits the mosaic to 64 million samples before allocating.

| Colour model | Bayer phase | Declared depth |
| --- | --- | --- |
| 45 | GRBG | 10 |
| 76 / 88 | BGGR | 12 / 16 |
| 77 / 89 | GBRG | 12 / 16 |
| 78 / 90 | RGGB | 12 / 16 |
| 79 / 91 | GRBG | 12 / 16 |

Uncompressed 12- and 16-bit samples are packed continuously least-significant-bit first (FFmpeg's `get_bits` with `BITSTREAM_READER_LE`), across row boundaries: a 12-bit sample takes the low bits of its first byte first. In 16-bit mode the two file bytes of a sample are therefore little-endian, as is the in-memory CFA output. Model 45 stores nine reconstructed 12-bit values in four LE32 words, using the explicit cross-word bit placements in FFmpeg's `unpack_10bit`; it is not an ordinary 10- or 12-bit bitstream. FFmpeg shifts reconstructed 12-bit values left by four, including model 45, although it reports that model as 10-bit. The file's sensor values are therefore represented in FFmpeg's left-aligned 16-bit convention; the CFA RawImage projection uses right-justified samples at its advertised precision after scaling; byte-exact FFmpeg left-aligned samples remain available separately. No grey-only colour model has been established.

Compressed data contains four concatenated JPEG tiles of the declared lengths, each one-component, half the full width and height; full width must be divisible by four and height by two. Each tile row consists of half a tile-width of the even sensor row followed by half a tile-width of the odd sensor row, in four consecutive horizontal bands. The shared SOF3 lossless JPEG decoder is used for 9–16-bit tiles, with input precision checked and samples left-aligned to 16 bits. Other JPEG coding processes (including the scanner's lossy 3:1 mode if it uses an unsupported process) are refused by name rather than decoded at the wrong precision.

## Public behaviour

- Given a valid frame, when inspected, width, height, declared sensor depth, Bayer phase, compression and one frame are reported without decoding samples.
- Given a packed or SOF3 frame, when decoded, the original sensor mosaic and phase are available; the ordinary RawImage projection retains the native sensor mosaic and phase; display flips are stored as metadata rather than destructively changing sensor coordinates.
- Given a 16-bit CFA image, when written, the output is uncompressed with the same phase and sample values. Lower-precision CFA input expands to the 16-bit convention; RGB input is sampled through a GRBG mosaic (lossy, no alpha). A decoded file can be rewritten as 16-bit uncompressed, retaining opaque metadata except compression-specific records. No compressed writer is claimed.
- Given a JPEG, PNG or BMP renamed to CRI, it is not detected as CRI.
- Given truncated or malformed input, decoding throws InvalidDataException; unsupported encodings throw NotSupportedException.

## Provenance and verification

Rung 1: FFmpeg's LGPL-2.1-or-later [CRI decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/cri.c), Copyright 2020 Paul B Mahol. The decoder's byte layout and tile assembly are converted to managed C#, using the existing lossless JPEG and Bayer code. [PRONOM fmt/1716](https://www.nationalarchives.gov.uk/pronom/fmt/1716) confirms the identity and DVCC extension. [Blackmagic Cintel manual](https://documents.blackmagicdesign.com/UserManuals/BlackmagicCintelManual.pdf) describes the scanner's 12-bit Bayer sequences, lossless and lossy options but not the wire format.

Independent sample: [FFmpeg ticket 8398](https://samples.ffmpeg.org/ffmpeg-bugs/trac/ticket8398/Cintel_Potiomkin_35mm_1-1_Capture_2019-11-25_0912_C0030_00088446.cri). Compare native samples using FFmpeg bayer output, not RGB conversion. The constructed fixtures exercise wire layout separately from the writer. Real-sample and external writer verification remain pending until run with FFmpeg; no oracle claim is made before verification.
