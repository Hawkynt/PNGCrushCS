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

## Specification: currently established boundary

- In AVI, GLCC is a video codec identity, not a new container. The existing
  AVI reader and writer should preserve the stream's FourCC, format bytes
  (BITMAPINFOHEADER and any trailing private data) and opaque packet bytes.
  This container-level requirement does not specify the GLCC packet payload.
- No MOV/QuickTime sample description, extradata schema, frame header, reference
  addressing, compression, key/delta semantics, repeat-frame semantics, supported
  dimensions, pixel formats or bit depths are established by the sources above.
  The requested BGR24 oracle output is a comparison target, not a specification
  of the compressed data.
- Decode and encode remain unsupported until the missing format behaviour is
  established. Do not register a placeholder decoder or encoder, infer raw
  raster data from packet length, or publish a private format under GLCC.
- No GLCC-specific container aliases are established. Preserve the recorded
  FourCC rather than inventing additional aliases.

### Observable behaviour

| Given | When | Then |
| --- | --- | --- |
| An AVI with the GLCC FourCC, arbitrary private bytes and opaque packets | Demux, remux into AVI and demux again | The FourCC, stream format bytes and packet payloads remain unchanged and no pixel interpretation is necessary |
| A GLCC stream without a supported decoder or encoder | Request decoding or encoding through the registry | Refuse by codec name rather than silently treating it as uncompressed |
| A real sample and its independently decoded frames (future prerequisite) | Decode each packet and seek to an independently established key frame | Match the vendor output and documented state semantics |
| An independently understood writable GLCC variant (future prerequisite) | Encode and decode with the original consumer | Match the specified pixel output, including any external referenced data required by that variant |

An artificial AVI with arbitrary GLCC-tagged bytes tests only the container
contract. It is not a valid GLCC sample, a known-answer vector or evidence
that the video codec is implemented.

## Sourcing and verification

- Rung 1: no licence-compatible GLCC implementation was located. The
  [FFmpeg supported-codec list](https://ffmpeg.org/general.html) does not
  establish a GLCC decoder. Codec identity databases are not implementations.
- Rung 2: the author's product page is archived, but its
  [download page](https://web.archive.org/web/20020806104439/http://www.ceres.dti.ne.jp/~warlock/glcc/download.htm)
  could not be retrieved during this investigation. The original executable
  codec and its licence were not recovered. No vendor execution or binary
  analysis was performed. Treat vendor code as proprietary unless permission
  establishes otherwise; derive a clean-room specification and tests rather
  than porting decompiled code.
- Rungs 3–4: the original author description and wiki establish the facts
  above, not a bitstream grammar. The
  [FFmpeg sample index](https://samples.ffmpeg.org/V-codecs/) contains no
  GLCC-named entry; that does not prove no sample exists elsewhere.

## Remaining work

1. Recover the original Giga Link AV Capture/Codec installer, preferably
   version 1.01 and earlier versions if available; record source, version,
   hashes and licence terms. Retain all referenced companion files.
2. Run the VfW codec in an isolated compatible Windows or Wine environment.
   Enumerate accepted input/output formats and capture small deterministic
   sequences, including repeated frames, changes, odd dimensions where legal,
   and external data dependencies. Save the original AVI and all required
   companion files together.
3. Derive and document the packet/format grammar, state transitions, error
   behaviour and required reference resolution independently. Capture decoded
   BGR24 expected outputs and verify them against real samples.
4. Implement managed decode/encode only for established variants, with bounds
   checks, oracle tests, container mapping and viewer integration. Document
   named refusals and actual capabilities in the package support tables.
5. Keep #1515 and its missing-formats entry open until the codec quality gate
   is met. No codec support or oracle verification is claimed by this document.
