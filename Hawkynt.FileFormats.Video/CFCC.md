# DPS Perception (CFCC): evidence and supported boundary

Issue [#1433](https://github.com/Hawkynt/PNGCrushCS/issues/1433).

## Evidence

- [MultimediaWiki: DPS Perception](https://wiki.multimedia.cx/index.php/DPS_Perception) identifies the AVI FourCC and reports that the available samples contain Windows-path-like strings instead of video data.
- [FFmpeg sample archive](https://samples.ffmpeg.org/V-codecs/CFCC/) holds Frame4.avi (5,205,404 bytes, MD5 as in the archive's manifest) and its provenance. FFmpeg n9.1 reports a 720x576 `CFCC` video stream it cannot decode beside 16-bit PCM audio. All 726 video packets are 35 bytes: a little-endian 16-bit counter that increases by one per frame (`0x5566` in the first), five zero bytes, and the NUL-terminated string `2:\George\Angiogram-src.PVD`. The packets therefore name a frame inside an external `.PVD` file and carry no picture data; that file is not in the archive, and no decoder output was obtained.
- [MediaInfo's codec database](https://github.com/MediaArea/MediaInfoLib/blob/master/Source/Resource/Text/DataBase/Codec.csv) identifies CFCC as `DPS Perception JPEG (dummy format - only AVI header)`. This is classification, not a coding specification.
- A second film from the same source, [Frame1.avi in the Wayback Machine (2007-01-17)](https://web.archive.org/web/20070117084959id_/http://www.eee.bham.ac.uk:80/medivid/Frame1.avi) (11,742,750 bytes, MD5 `b4ad607979466e460a0062f27990a5e7`), has the same shape: 720x576 `CFCC` at 25 fps beside 44.1 kHz stereo PCM, 1,638 video chunks with the id `00db` inside `rec ` lists. The first 25 are 30 bytes naming `2:\George\smsblack.pst`, the remaining 1,613 are 35 bytes naming `2:\George\Angiogram-src.PVD` with the counter starting at `0x47ED` (the `.pst` packets carry a counter of nought); one stream can switch between referenced files. Neither referenced file is archived.
- The vendor driver is `dpsavicc.dll`, "DPS AVI Codec" from Digital Processing Systems Inc.; version 1.5 was once offered by codecsbox.com, but the archived download page points at a zip the Wayback Machine never stored. No copy was found. Even with it, the public films hold no picture data for it to decode.
- [AVI RIFF reference](https://learn.microsoft.com/en-us/windows/win32/directshow/avi-riff-file-reference) defines stream headers, BITMAPINFO and opaque packet storage, but not CFCC packet semantics.

Sourcing ladder: no licence-compatible picture codec was located (rung 1); a proprietary VfW/QuickTime implementation is the intended rung-2 oracle, but has not been run. The available rung-4 descriptions and standard AVI documentation establish the boundary below, not the proprietary picture coding. No external implementation code or tables are reused.

## Supported boundary

CFCC identifies DPS Perception, not a documented variant of ordinary Motion JPEG. Do not interpret a path-like payload as a JPEG, treat it as a filesystem instruction, or manufacture a picture. The packet may refer to media outside the AVI. Its precise reference grammar, external file layout, compression, extradata semantics, pixel format and frame dependencies remain unknown. MOV carriage is not established by these sources.

The AVI container already carries the declared FourCC, stream handler, opaque BITMAPINFO bytes and nonempty packets without a codec. This is container-level access, not decoding, encoding or vendor-verified remuxing.

The following observable behavior is required until picture coding is established:

- Given an AVI declaring CFCC and arbitrary nonempty path-like packets, when demuxed, then the FourCC, stream format bytes and packet payloads remain intact in order.
- Given a video stream declaring CFCC (including case variants), when asked for a decoder or encoder, then the registry reports no capability and refuses by name, explaining the missing external media/undocumented coding boundary.
- Given an unknown adjacent FourCC, when asked for a decoder or encoder, then the ordinary unsupported-codec path applies; no alias is inferred.
- Given a CFCC stream, when asked for pictures, then no path in its packets is opened and no placeholder picture is emitted.

The constructed AVI tests exercise container behavior and refusal only. They are not CFCC bitstream vectors.

## Completion evidence still required

Obtain the original PVD media corresponding to a reference AVI, establish a runnable vendor decoder (and writer if one exists), capture BGR24 oracle frames, recover the reference and picture formats, and establish actual AVI/MOV mapping and metadata. Then implement the codec in managed code, add pixel/round-trip/oracle tests and viewer coverage, and update the support table and missing-formats ledger. Do not remove the missing-format entry or register a placeholder codec in the meantime.
