# Giga Link Video Codec (GLCC) — reference stream

GLCC is not a picture coding. Giga Link AV Capture (Works Warlock, 2001–2002) captured DV over
IEEE 1394 into media files of its own and wrote an AVI whose packets point into them, so the AVI
stays small and the capture is not bound by AVI's size limits. The VfW driver `GLVCodec.dll`
resolves each pointer, reads the frame and hands it to whatever decoder takes the captured
format. `docs/GLCC.md` has the history and the older evidence.

## Sources

* `GLCC101.cab` (version 1.0.1, 277,056 bytes, from the vendor's site via the Internet
  Archive): `GLCapture.exe`, `Driver/GLVCodec.dll` 1.0.1.6, `Driver/GLCommon.dll`, the
  Japanese help pages. Static analysis with Ghidra headless (AGENTS.md rung 2), read for
  behaviour only; nothing was copied or transliterated. The vendor's licence allows use for
  evaluation and research and forbids redistribution and modification; no vendor file is
  committed.
* The vendor's help pages (rung 3) for the catalog and media-file workflow.

## Driver identity

`ICM_GETINFO`: type `vidc`, handler `glcc`, flags 0, version 0x10000. Decompression only. The
driver accepts input whose `biCompression` is exactly the lower-case dword `glcc` (0x63636C67)
and produces `BI_RGB` 24-bit output of the same size, `biSizeImage = ((width+1)·3/4)·4·height`
as the driver computes it.

## Stream format (`strf`)

All little-endian.

| offset | size | field |
|---|---|---|
| 0 | 40 | `BITMAPINFOHEADER`: the captured video's header with `biCompression = 'glcc'` |
| 40 | 16 | DirectShow media subtype GUID of the captured video |
| 56 | 4 | bTemporalCompression |
| 60 | 4 | lSampleSize |
| 64 | 4 | cbFormat: length of the format block |
| 68 | cbFormat | format block; must be `FORMAT_VideoInfo`, i.e. a `VIDEOINFOHEADER` (48 bytes: rcSource, rcTarget, dwBitRate, dwBitErrorRate, AvgTimePerFrame) followed by the captured video's `BITMAPINFOHEADER` and any palette |

The capture program writes the major type implicitly (video) and requires the format type
`FORMAT_VideoInfo` {05589F80-C356-11CE-BF01-00AA0055595A}. The stream header has handler
`glcc`, `dwScale` 10,000 with `dwRate` from AvgTimePerFrame, and suggested buffer size 28.

## Packet

| offset | size | field |
|---|---|---|
| 0 | 16 | media file GUID |
| 16 | 8 | offset of the frame in that file |
| 24 | 4 | length of the frame |

The capture program marks every video packet a key frame. The driver returns nothing for a
`ICDECOMPRESS_NULLFRAME` call; this decoder yields no frame for an empty packet.

## Finding the media file

The driver reads `HKLM\Software\WorksWarlock\GLinkAVCC\Media\DirectoryFile` (default
`GLinkAVCC.dir`): a text file listing catalog files, one path per line; empty lines and lines
starting with `;` are skipped. Each catalog file (`GLCapture.cat` by default) is text with one
media file per line, written as

```
{GUID},"file name","local folder","UNC folder",<n> MB,comment
```

with the same skipping; fields are separated by commas and optionally quoted. The path is the
local folder for a catalog on a local drive and the UNC folder otherwise, joined to the file
name with a backslash. Media files are named `<base><nn>.glm`. A GUID no catalog lists makes the
driver return without a picture.

`GlccMediaLibrary` reads the same files. Because a copied capture rarely keeps its Windows
paths, it tries the local folder, then the UNC folder, then the file name next to the catalog.

## Decoding the referenced frame

`HKLM\...\GLinkAVCC\VideoCodec\Decoder` chooses the driver's inner decoder: 0 builds a
DirectShow graph, 1 uses VfW: `ICLocate('vidc', 0, inner header, RGB24, ICMODE_DECOMPRESS)`,
`ICDecompressBegin`, and per frame `ICDecompress` after checking that the bytes read are at
least the inner `biSizeImage`. `GlccVideoDecoder` hands the bytes to whichever codec this
package registers for the inner header's compression, with that header (and palette) as its
stream format.

## Writing

`GlccReferenceWriter` moves an inner stream's packets into one media file and writes a
reference per packet, keeping each packet's key-frame flag (the capture program sets it on
every packet because DV is intra-only). A stream format is built as above; the inner
`biSizeImage` is set to 0 when it is larger than the shortest frame, because the vendor driver
refuses a frame shorter than it. The audio companion (WAVE tag 0xC0CC, 28-byte references) is
not covered.

## What is refused

A stream format shorter than 68 bytes, a format block longer than the chunk or too short for a
`VIDEOINFOHEADER` plus a bitmap header, an inner header that claims more than the block holds or
an impossible size, an inner compression no registered codec decodes, a packet shorter than
28 bytes, a GUID the library does not list, and a reference past the end of its file — this
last one checked against the file's length before anything is allocated. A decoder built
without a library (as the registry builds it) refuses every packet, naming the media file.

## Verification

Not verified against the vendor decoder, and no real GLCC capture is available. The tests check
the reference layout, the catalog parsing, round trips through `GlccReferenceWriter` and this
decoder, and that every resolved picture equals its source picture (Microsoft RLE inside, which
is lossless).

The vendor driver cannot be run as an oracle in this project's approved setup. It reads the
directory-file path and the inner-decoder choice from
`HKLM\Software\WorksWarlock\GLinkAVCC` (see above), and only `Decoder = 1` takes the VfW path a
plain `ICDecompress` host can serve; `Decoder = 0` builds a DirectShow graph. Setting those values
means changing the oracle's Wine registry, which is not approved, so no vendor run is counted
here. A test writes the input files for such a run (`WriteTheVendorOracleInputs`, set
`GLCC_ORACLE_OUT` and `GLCC_ORACLE_WINDIR`) and pins the digest the driver would have to print
to agree with this decoder: MD5 `c56d8a752527c9050303af3f7b3e35e7` of the source pictures laid
out as RGB24 bottom-up with rows padded to four bytes.
