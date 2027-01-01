# Elementary stream containers (`H261Video`, `Mpeg4Video`, `DvVideo`, `Vc1Rcv`, `Vc1Video`, `DnxHdVideo`, `DiracVideo`, `Av1AnnexB`, `VvcVideo`, `ApvVideo`)

All ten elementary stream demuxers and muxers were derived from the normative specifications (ITU-T
H.261, ISO/IEC 14496-2, IEC 61834 / SMPTE 314M / SMPTE 370M, SMPTE 421M Annex E/G/L, SMPTE ST
2019-1, SMPTE ST 2042-1, AV1 Specification Annex B, ITU-T H.266, IETF `draft-lim-apv`) and
cross-checked against FFmpeg n9.1 (`ffmpeg` / `ffprobe`):

- **`H261Video` (`.h261`):** Probes a byte-aligned 20-bit PSC (`0x00010`) at offset 0 followed by
  valid PTYPE, PEI and 16-bit GBSC (`0x0001`) + valid group number. Pictures are split as FFmpeg's
  LGPL-2.1-or-later `h261_parser.c` splits them (converted, rung 1): real encoders do not byte-align
  picture start codes, so the code is searched at every bit and the cut falls on the byte FFmpeg cuts
  at, leaving up to seven of the code's leading zeros on the picture before. The decoder takes those
  zeros as implied, as FFmpeg's does. Packet sizes match `ffprobe -f h261` on FFmpeg-encoded QCIF/CIF
  streams and on all five `samples.ffmpeg.org` `V-codecs/h261/h261-raw/` streams (1,367 pictures); a
  byte-aligned split had found only 186 of those; output of `H261VideoEncoder` + `H261VideoWriter`
  decodes cleanly in `ffmpeg`.
- **`Mpeg4Video` (`.m4v`, `.cmp`, `.xvid`, `.mpg4`):** Splits at VOS/VO/VOL/GOV/VOP start codes,
  detects DivX/XviD packed-bitstream user data (`00 00 01 B2`), rejects Apple MP4 `.m4v` and MPEG-1/2
  `00 00 01 B3`. Simple/Core Studio VOLs (object types 14/15) are read for their rectangle and
  Studio VOPs for their coding type, after FFmpeg's `decode_studio_vol_header`. Packet sizes match `ffprobe -f m4v` with B-frames; `Mpeg4VideoWriter` prepends
  VOS/VO framing to bare VOL packets so FFmpeg's `m4v` probe and `EncoderOracleTests` decode every
  frame cleanly.
- **`DvVideo` (`.dv`, `.dif`):** Identifies DV25/DV50/DVCPRO HD profiles via `DvProfile.Identify`,
  extracts subcode Title Time Code (`0x13`) and VAUX/AAUX recording date/time (`0x62`/`0x63`/`0x52`/`0x53`),
  and de-shuffles 16-bit linear and 12-bit nonlinear (IEC 61834-2 Table 15) audio DIF blocks bit-exact
  against `ffmpeg -i in.dv -map 0:a:0 -f s16le`. `DvVideoWriter` populates sequential subcode timecode
  packs on frames lacking them so raw output decodes cleanly in `ffmpeg -f dv`. A file cut mid-frame
  ends at its last whole frame (FFmpeg hands the stump out as one more packet). Packets match
  `ffprobe -f dv` on `samples.ffmpeg.org` `DV-raw/` and on FATE's DVCPRO HD 1080i50/720p50 clips
  remuxed to raw DV.
- **`Vc1Rcv` (`.rcv`):** Reads both RCV v1 (`0x85`, 20-byte header) and RCV v2 (`0xC5`, 36-byte header
  with `STRUCT_B`, millisecond timestamps and key-frame bits); writes RCV v2 from either raw 4-byte
  `STRUCT_C` or VFW `BITMAPINFOHEADER` + `STRUCT_C`. Verified in `EncoderOracleTests` and via
  `ffmpeg -f vc1test` remux/decode round-trip.
- **`Vc1Video` (`.vc1`):** Parses Annex E start codes (`00 00 01 0F/0E/0D/0C/0B/0A`), Annex E
  `00 00 03` emulation-prevention insertion/removal, and Advanced Profile sequence headers. Dimensions,
  profile, level and packet boundaries match `ffprobe -f vc1`, also on the FATE suite's SMPTE
  `SA00040`-`SA20021` and `ilaced_twomv` streams. `rtvc1.vc1` from `samples.ffmpeg.org` is not
  claimed: it opens with eight bytes that are no start code, and FFmpeg takes it only by extension.
- **`DnxHdVideo` (`.dnxhd`, `.dnxhr`, `.vc3`):** Splits classic HD frames by SMPTE ST 2019-1 Annex C
  CID table (`DnxHdProfile`) and variable-size DNxHR frames by `0x600DC0DE` EOF-marker + header scan.
  Verified against `ffmpeg -c:v dnxhd` (HD CID 1251 and DNxHR SQ CID 1273) and `DnxHdVideoEncoder`.
- **`DiracVideo` (`.drc`, `.vc2`):** Validates the 13-byte `BBCD` parse-info `next_parse_offset` /
  `prev_parse_offset` chain, decodes interleaved Exp-Golomb sequence headers, and remuxes FFmpeg
  `vc2` streams byte-identically with full FFmpeg decode verification. A packet is every parse unit up
  to and including the next picture, the trailing end-of-sequence unit a packet of its own, as
  FFmpeg's `dirac_parser.c` gathers them; packet sizes match `ffprobe -f dirac` on the Dirac core and
  VC-2 low-delay samples of `samples.ffmpeg.org` and the FATE suite. An end-of-sequence unit that
  another sequence follows (as FFmpeg's own `vc2` encoder writes between pictures) opens the next
  packet here, where FFmpeg's parser drops it because the next sequence header's `prev_parse_offset`
  is zero; those packets are 13 bytes longer than ffprobe's and a remux keeps every byte. Key frames
  follow the parse code (a picture with no references), not FFmpeg's display-order guess. The fragments
  of a VC-2 version 3 picture are one packet together, as only the last of them completes a picture.
- **`Av1AnnexB` (`.av1`, `.obu`):** Parses LEB128 `temporal_unit_size` / `frame_unit_size` /
  `obu_length` nesting with `obu_has_size_field == 0`, cleanly disambiguated from low-overhead
  `Av1Video` (`.obu`), converting OBUs to/from canonical low-overhead framing. Verified against
  `libaom-av1`, `ffprobe -f av1`, and `ffmpeg -f av1` decode.
- **`VvcVideo` (`.vvc`, `.266`, `.h266`):** Parses 2-byte VVC NAL headers (disjoint from H.264/H.265),
  extracts dimensions and bit depth, and splits access units as `ffprobe -f vvc` does on single-layer
  streams. The SPS walk skips the 71 constraint bits of `general_constraints_info()` and the subpicture
  layout, with field widths taken from FFmpeg's `cbs_h266_syntax_template.c`. The reported size is the
  first picture's: the PPS its picture header names states it, which under reference picture
  resampling (`RPR_A_4`) is smaller than the SPS maximum. Picture units are gathered into access units
  by `nuh_layer_id` (H.266 clause 7.4.2.4.4); on multi-layer streams (`OPI_B_3`, `VPS_A_3`) FFmpeg's
  parser instead hands each base-layer picture out with the previous instant's enhancement layer, so
  packet boundaries differ there while the bytes are the same. Checked on the FATE suite's `vvc/` and
  `vvc-conformance/` (JVET) streams, 47 files, 16-bit range-extension streams included.
- **`ApvVideo` (`.apv`):** Splits `u32be au_size` + `"aPv1"` access units, validates PBU framing,
  parses primary frame `frame_info()` geometry/profile/bit depth, rejects Apac3 `.apv` still images,
  and matches `ffprobe -f apv` packet sizes.
