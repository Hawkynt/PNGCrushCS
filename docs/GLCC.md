# Giga Link Video Codec (GLCC)

Tracking: [#1515](https://github.com/Hawkynt/PNGCrushCS/issues/1515).

## Evidence and scope

| Fact | Evidence |
| --- | --- |
| Video FourCC `GLCC` | [MultimediaWiki](https://wiki.multimedia.cx/index.php/Giga_Link_Video_Codec), [MediaInfo codec database](https://fossies.org/linux/MediaInfo_CLI/MediaInfoLib/Source/Resource/Text/DataBase/Codec.csv) |
| Author: Mukai Tetsuji (Warlock) | MultimediaWiki and the [author's archived product page](https://web.archive.org/web/20020806104439/http://www.ceres.dti.ne.jp/~warlock/glcc/index.htm) |
| DirectShow capture system, AVI output and a Video for Windows reference codec intended to overcome 2/4 GB capture limits | Author's product page |
| Version 0.93 added selection of the codec used during decoding; 0.93a repaired DirectShow decoding | [Author's archived release history](https://web.archive.org/web/20020913165622/http://www.ceres.dti.ne.jp/~warlock/glcc/history.htm) |

The Japanese product description calls this a *reference codec* (参照 Codec).
The release history indicates decoder selection. These are reasons to investigate
whether packets refer to external captured data or delegate decoding to another
codec; they do not prove either a particular packet structure or an external
file naming scheme. Do not equate GLCC with raw BGR, DV, JPEG, or a particular
compression algorithm merely because the capture program supports DV input.

## Specification

The vendor's 1.0.1 package was recovered and analysed; the result is
[`Hawkynt.FileFormats.Video/Codecs/Glcc/SPEC.md`](../Hawkynt.FileFormats.Video/Codecs/Glcc/SPEC.md).
In short: GLCC is a reference codec. Each AVI packet is a 28-byte record
(media file GUID, 64-bit offset, 32-bit length) pointing at one frame in an
external `*.glm` media file, the stream format carries the referenced video's
DirectShow media type, and catalog files (`*.cat`, listed in a directory file)
map GUIDs to paths. `GlccVideoDecoder` resolves references through a
`GlccMediaLibrary` and decodes the referenced frame with the codec registered
for its format; `GlccReferenceWriter` writes references and the media file.
Without the media files, packets are refused by name.

## Sourcing and verification

- Rung 1: no licence-compatible GLCC implementation was located. The
  [FFmpeg supported-codec list](https://ffmpeg.org/general.html) does not
  establish a GLCC decoder.
- Rung 2: `GLCC101.cab` (277,056 bytes) from the author's download page via
  the Internet Archive; `GLCapture.exe`, `GLVCodec.dll` and `GLCommon.dll` were
  analysed statically (behaviour only, no code copied). The vendor licence allows
  evaluation and research use and forbids redistribution and modification;
  no vendor file is committed.
- Rungs 3–4: the author's help pages and product page, MultimediaWiki.

## Verification and remaining profiles

The vendor VfW driver decodes all four authored Microsoft RLE pictures to the
expected bytes. Its ACM companion resolves the authored 8-bit mono and
16-bit stereo PCM references including short blocks. Missing references can
leave the destination buffer untouched.
The [wire specification](../Hawkynt.FileFormats.Video/Codecs/Glcc/SPEC.md)
records the exact drivers, vector hashes and settings for an isolated Wine run.
A complete capture still needs verification with the DirectShow inner decoder
(`Decoder = 0`), DV media and video/audio interleave.
