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
refuses a frame shorter than it. Keep the directory, catalog, GUID and media bytes
consistent with every reference. The audio companion has the same reference record
with a different stream format.

## What is refused

A stream format shorter than 68 bytes, a format block longer than the chunk or too short for a
`VIDEOINFOHEADER` plus a bitmap header, an inner header that claims more than the block holds or
an impossible size, an inner compression no registered codec decodes, a packet shorter than
28 bytes, a GUID the library does not list, and a reference past the end of its file — this
last one checked against the file's length before anything is allocated. A decoder built
without a library (as the registry builds it) refuses every packet, naming the media file.

## Native video verification

Run the vendor `GLVCodec.dll` 1.0.1.6 with its `GLCommon.dll` and
`DSProxy.dll` from the 277,056-byte [GLCC101.cab](https://web.archive.org/web/20020604142232id_/http://www.ceres.dti.ne.jp:80/~warlock/glcc/GLCC101.cab).
The cabinet SHA-256 is
`46d7462d49b0164c654d162d4bcb92290e06c505ad7e05b0b014240ba8b5eb1c`.
The video driver SHA-256 is
`b75a84e9b31f25d4d866cc21aaa4d9f5a183438a0e00c1b7a0ac11e97e657bd6`.

Use the `WriteTheVendorOracleInputs` conformance test with `GLCC_ORACLE_OUT`
and `GLCC_ORACLE_WINDIR` set to the same scratch folder as seen by each host.
Set the directory-file path and `Decoder = 1` in the 32-bit view of a
scratch Wine prefix. In Wine 11.23, a 32-bit host registered the driver as
`vidc`/`glcc` via `ICInstall` and opened it for decompression with `ICOpen`.
Pass `glcc.fmt` to `ICM_DECOMPRESS_GET_FORMAT` and `ICM_DECOMPRESS_BEGIN`.
Each `glcc.pkt` record is a 32-bit size, a 32-bit AVI flag word and that
many packet bytes. Pass the reference bytes to `ICM_DECOMPRESS`, using
`ICDECOMPRESS_NOTKEYFRAME` when `AVIIF_KEYFRAME` is clear. Retain the same
output surface between frames so the inner Microsoft RLE decoder can
update only the affected pixels. Read the resulting bottom-up BGR after
each call, including any bytes retained from the preceding picture.

All four 16 × 8 frames matched the source's 1,536 bytes of bottom-up BGR24.
The concatenation has SHA-256
`78e6494a9e965d103323f9e55378ea9a470a105c4cb6a469ed30591dc865965b`
and MD5 `c56d8a752527c9050303af3f7b3e35e7`. The hashes below identify the
input to the vendor run.

| Test artifact | SHA-256 |
| --- | --- |
| `glcc.fmt`, 220 bytes | `7bc70ae39fc6e0faaa41e9bbcdd29ecee0c8f3cad93edb2592ef06603f805378` |
| `glcc.pkt`, 144 bytes | `0018cdb3f08020d4dd5a7e6110b453a251f894b1fafccb01b76aa7b4f0cad23c` |
| `capture00.glm`, 344 bytes | `2841511b09a9dc4649d4da9892d439fc66dff00ffacff2f236c58fb8bbeb42b2` |

Use DirectShow and a catalog-linked DV capture to verify the original
capture profile, `Decoder = 0`, and behavior on larger media offsets.

## PCM audio references

`GLCapture.exe` 1.0.1 writes this 38-byte AVI audio `strf` in its PCM
reference paths at virtual addresses `0x405412` and `0x407ed2`. All integer
fields are little-endian. The driver `GLACodec.dll` exposes its format at
`0x10001600`, and converts records at `0x100018d0`. Its SHA-256 is
`40ccbdb2b1eac2794b032b07a866db28655294e6992cbbc3d02febcb5eef2093`.

| Offset | Bytes | Value |
| ---: | ---: | --- |
| 0 | 2 | WAVE format tag `0xc0cc` |
| 2 | 2 | Number of PCM channels |
| 4 | 4 | PCM sample rate, in sample frames per second |
| 8 | 4 | Average reference byte rate, `floor(sampleRate × 28 / samplesPerReference)` |
| 12 | 2 | Reference block alignment, 28 bytes |
| 14 | 2 | Bits per PCM sample |
| 16 | 2 | `cbSize`, 20 bytes |
| 18 | 16 | GUID `99B8B73C-6D14-4101-B50D-E9430771F947` in Windows GUID byte order |
| 34 | 4 | Nominal PCM sample frames per reference, 160 in `GLCapture.exe` |

An audio packet contains one or more complete 28-byte references. Resolve
through the same catalog and media files as for video. Each referenced byte
count determines how many bytes the reader returns for a successful lookup.
For fresh output, store whole interleaved PCM sample frames. Use a constant
nominal group size, with a shorter successful record allowed for a final
partial group. Keep record lengths and timing based on actual PCM frames.
Size reservations in the native ACM driver use the nominal group size, so
a writer should keep every actual group at or below it. The native PCM
conversion requires the same channels, sample rate and bits as the reference
stream. Its `0xc0cc` to `0xc0cc` path copies bytes. A missing GUID or offset
past end of file can leave the destination untouched while conversion reports
success and counts that range as written. The driver's negative-error branch
fills a nominal group with `0x80` for 8-bit PCM or zero for other sizes.
Treat media resolution as a separate validation step.

To verify, use a `.glm` of 1,024 bytes with byte `i` equal to `(13*i + 9) mod
256`. Add it to the catalog under GUID `6657EA7A-A9C2-4973-8DB9-970C802133EE`.
For each profile below, supply two references. The first names that file,
offset 19 and a full 160-sample-frame length. The second names an absent
GUID `11111111-2222-3333-4444-555555555555` with offset 0 and the same length.
Open the 32-bit vendor `DriverProc` using `DRV_OPEN` with type `audc`, then
send `ACMDM_STREAM_OPEN`, `ACMDM_STREAM_SIZE` and `ACMDM_STREAM_CONVERT` with
matching PCM output. Fill the output buffer with `0xa5` before conversion.
Both conversions consume 56 reference bytes. The first half of each output
matches its selected media bytes. The second half retains `0xa5`. Replacing
the absent GUID by a known GUID and offset 2,048 gives the same result.
In a separate vector replace the second reference by the known GUID, offset
123 and a seven-sample-frame length. The output ends exactly at the end of
that short PCM slice, even though `ACMDM_STREAM_SIZE` reserves 320 sample frames.

| PCM profile and second reference | Output bytes | SHA-256 |
| --- | ---: | --- |
| 8-bit mono at 32,000 Hz, missing or past EOF | 320 | `3ba35ee7f1228515825205a9a4c75d047635118520ee783d812750db6376017d` |
| 16-bit stereo at 48,000 Hz, missing or past EOF | 1,280 | `9103dd1e0d85a3aef2670901c65cb7b6da2235a7f264910c0d0c46c13663ba71` |
| 8-bit mono at 32,000 Hz, short | 167 | `ca20b63607b7816d0f6acedc2435194749756950b54effda34efaed89209f66f` |
| 16-bit stereo at 48,000 Hz, short | 668 | `f6a8f8162e9f60586441321a18dbe73f31c763570438dea9cd051bafe4d05a48` |

These vectors verify the audio stream format and reference payload directly
through ACM. AVI audio interleave, a combined native capture and any format
variants produced by earlier releases still need capture evidence.
