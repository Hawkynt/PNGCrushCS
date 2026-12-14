# Vodei fallback AVI (issue #1502)

Vodei wraps a normal AVI with a separate proprietary media payload and control data.
The public description does not specify their byte layout, lengths, signature, encryption
or codec mapping. The name Vodei is not itself a four-byte AVI codec tag.

## Observable behavior

- Given a valid AVI followed by bytes outside its declared RIFF and consecutive OpenDML
  AVIX segments, when opened, then the AVI reader returns the original stream declarations,
  metadata and fallback packets. It exposes the remaining bytes as opaque trailing data
  without copying and reports their presence and unsupported interpretation in metadata.
- Given an ordinary AVI or an AVI with consecutive AVIX segments, when opened, then those
  segments and their alignment padding are not reported as a private payload.
- Given unidentified bytes after the AVI, when reported, then they are not identified as
  definitely Vodei: other applications may append unrelated data. Neither a string search
  nor the .avi extension establishes that the private payload or its control data is Vodei.
- Given a fallback AVI cut inside a declared frame, when packets are walked, then complete
  packets before the cut are returned, the incomplete packet is not returned, and a
  RIFF-size truncation is reported in metadata rather than synthesizing missing bytes.
- Given a request to write Vodei, no Vodei writer is registered. Ordinary AVI remuxing
  copies only declared AVI streams, not unidentified trailing data or private control data.

## Evidence and limits

- [MultimediaWiki Vodei](https://wiki.multimedia.cx/index.php/Vodei) describes the fallback,
  proprietary media and control data. It does not publish an on-disk signature or offsets.
- [Microsoft AVI RIFF reference](https://learn.microsoft.com/en-us/windows/win32/directshow/avi-riff-file-reference)
  defines the fallback RIFF structure, sizes and word alignment.
- [MediaInfo history](https://github.com/MediaArea/MediaInfoLib/blob/master/History_DLL.txt)
  records Vodei detection in 0.7.5.8; the inspected current RIFF parser and historical
  source did not establish its detection rule.
- One public file, [`avi/test_vodei.avi`](https://samples.ffmpeg.org/avi/test_vodei.avi), is
  described by its own note as an MS-RLE intro chained with a Vodei sample. Its AVI part
  (3,597,420 bytes) demuxes and decodes exactly as FFmpeg n9.1 does (210 video and 14 audio
  packets, 210 identical pictures); the 9,202,580 bytes after it are reported as trailing data.
  No private-stream oracle exists, so Vodei identification, private-stream extraction,
  decryption, control-data parsing and interoperability remain unsupported.
  Vodei has no separate registry entry until a discriminating signature is established.
  The fallback remains accessible through the existing AVI entry and viewer.
