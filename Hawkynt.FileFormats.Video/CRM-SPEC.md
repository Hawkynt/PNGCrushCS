# Canon Cinema RAW Light (CRM) / Cinema RAW (RMF)

Issue [#1558](https://github.com/Hawkynt/PNGCrushCS/issues/1558). Status:
incremental implementation and acceptance specification. The requirements
below are not claims of conformance.

## Scope and provenance

CRM is an ISO base media movie containing Canon RAW video, PCM sound, timecode
and timed metadata. RMF is the earlier frame-per-file format, not a CRM movie
with a different extension. Canon DPP can save a segment of an existing RAW
movie, which is not evidence that arbitrary new CRM files can be constructed
from public documentation. CRM is therefore written only as a packet copy of
an original movie (see "Packet-copy writer" below); a new CRM and any RMF
output are refused.

Sourcing ladder: rung 1 for the container, using the existing managed MP4
sample-table implementation and the following compatible references. No
external code has been copied and no new dependency is required.

- [crm-container workspace license](https://github.com/AdrianEddy/canon-raw/blob/main/Cargo.toml)
  and [parser package](https://github.com/AdrianEddy/canon-raw/blob/1eb3a197ce756198c423fe9ec4ea1b8183182406/crm-container/Cargo.toml):
  MIT OR Apache-2.0, unlike the original issue's license classification.
  Use the MIT option if adapting source and retain its notice. The parser
  can operate independently of the proprietary SDK.
- [FFmpeg MOV demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mov.c):
  LGPL-2.1-or-later source; verify the precise file revision and preserve
  attribution if adapting code. Use ffprobe as a packet/stream oracle.
- [C200 box-tree capture](https://github.com/lclevy/canon_cr3/blob/b908ef32d73254ca8d7446158cd428e0f7f84159/output/crm.txt):
  factual observations from a real file, not a normative specification.
- [FFmpeg stream output from a different C200 clip](https://ffmpeg.org/pipermail/ffmpeg-user/2017-October/037539.html):
  independent evidence of seven tracks and the codecs.
- [Canon DPP RAW movie documentation](https://cam.start.canon/en/S002/manual/html/UG-11_RAWvideo_0010.html)
  and [Cinema RAW Development](https://app.ssw.imaging-saas.canon/app/en/crd.html):
  vendor behavior and potential independent decode oracle.
- [DCAJ/METI report, April 2013, appendix 5, printed page 236](https://www.dcaj.or.jp/project/report/pdf/2012/dc_12_02.pdf#page=241):
  RMF metadata field names, widths and values; it does not establish the
  frame header, metadata offset or clip assembly rules.

## Observed CRM structure and required behavior

Identify CRM from a bounded ISO box header and Canon movie evidence, not
merely the extension. The observed major brand is `crx ` (including the
space), with compatible brand `isom`. CR3 still images share the brand and
must not be identified as movies just because of that brand: validate the
movie structure and Canon movie-specific metadata or track evidence.
An ambiguous header must not cause a generic MP4, CR3 or RealMedia file to
be reclassified. An explicitly requested CRM with invalid structure must
fail rather than silently produce another format.

ISO sample table integers are big-endian. Track media time bases are distinct
from the movie clock. Use stsd, stts, ctts (when present), stsc, stsz/stz2,
stco/co64 and stss (when present) to locate and timestamp packets; chunk
offsets are absolute. Keep an index independent of the raw-frame decoder.
Do not require a registered CRAW decoder to enumerate streams or packets.
Read sample-entry and unknown metadata bytes verbatim. Validate all declared
lengths, counts, offsets and arithmetic against parent and file bounds;
never allocate an array proportional to an unvalidated declared count.

The `vide` handler and `CRAW` sample entry carry CRX frames. Preserve
the full visual sample entry (including CMP1 compression geometry and
CDI1/IAD1 active-area data) for the decoder. Display dimensions and coded
readout dimensions are not interchangeable. Do not interpret the standard
visual sample-entry depth field as the sensor's bit depth; CMP1 holds codec
bit-depth information. HQ/ST/LT and sensor variants must survive packet
enumeration without transcoding or pretending to decode them.

The movie metadata UUID is 85c0b687-820f-11e0-8111-f4ce462b6a48 in on-disk
byte order. It encloses Canon metadata boxes including CNCV and CMT1–4;
the C200 trace also shows CTBO, THMB and additional private boxes. Preserve
these bounded blobs, including unknown children and additional top-level
UUIDs, even if a particular maker-note tag is not interpreted. Do not treat
UUID contents as ordinary child boxes before skipping the 16-byte identifier.

Preserve each audio track separately, including codec tag, channel count,
sample rate, bit depth, byte order and its original sample description.
For QuickTime PCM, table sample counts can describe audio sample frames
rather than literal byte counts: the C200 capture has mono 16-bit `twos`
with stsz constant size 1, but 8,008 audio frames occupy 16,016 bytes in
each first chunk. Do not blindly use that stsz value as a byte stride.
Resolve the sample-entry version and PCM layout against the MOV reference;
compare the physical byte ranges and packet grouping with ffprobe, not
merely the sample count. Do not assume one audio packet per video frame.

Preserve `tmcd` timecode and `CTMD` timed metadata as separate data
tracks with their own timestamps, sample descriptions and exact payloads.
Unknown tracks must remain visible or be refused by name. Do not parse
arbitrary unknown payloads as CRAW.

The existing MP4 reader is array-backed and returns memory slices. It
already handles opaque sample entries, track ordering, and sample tables,
but ignores Canon UUID metadata, does not fill the audio description, and
cannot address ordinary multi-gigabyte camera clips through a byte array.
Reuse its domain abstractions and table logic where feasible. Establish
a bounded, seekable file-backed packet path for real CRM-sized recordings;
do not narrow co64 offsets to int or load the entire mdat in FromFile.

## Captured structural expectations (not executed tests)

These values are independently published observations and are to be used
as expected structural values once the corresponding fixture is available.
They are deliberately not labeled as a packet-level oracle.

| C200 capture field | Expected |
| --- | --- |
| File length | 0x21a36e70 bytes |
| ftyp | major crx-space, minor 1, compatible crx-space/isom |
| moov | starts at 0x18, length 0x4120 |
| Canon metadata UUID | at 0x20; CMT1, CMT2, CMT3, CMT4 present |
| Video | CRAW, 4096 x 2160 display, 4112 x 2176 coded |
| Video count and time base | 270; 1/60000 |
| Video sample duration | 1001 ticks (60000/1001 fps) |
| Audio | 4 independent twos mono tracks, 48000 Hz, 16 bits |
| Audio sample count | 216216 per track, 8008 per chunk |
| Timecode | tmcd, 270 samples of 4 bytes |
| Timed metadata | CTMD, 270 samples of 1616 bytes |
| Chunk offsets | co64; 27 chunks per track |
| First video offset | 2097216 |
| First four audio offsets | 22604752, 22620792, 22636832, 22652872 |
| First timecode / CTMD offset | 22668912 / 22668976 |

The independent FFmpeg report describes another clip, not this fixture:
4096 x 2160, approximately 59.94 fps, CRAW, four 48 kHz mono pcm_s16be
streams, tmcd and CTMD, duration approximately 49.05 seconds. Never combine
its duration with the 270-frame trace.

## Behavior-driven acceptance scenarios

| Given | When | Then |
| --- | --- | --- |
| CRM movie with the captured structure | registry probes and opens it | select CRM and expose all seven tracks |
| CR3 still, ordinary MP4/MOV or RealMedia RMF | registry probes it | retain its own identity, not CRM |
| Each real HQ/ST/LT fixture | enumerate streams and packets | match the recorded oracle for dimensions, clocks, lengths, positions, flags, timestamps and payload hashes |
| CRAW entry with CMP1 and CDI1/IAD1 | inspect the stream | preserve complete entry; expose display dimensions and correctly distinguished sensor geometry |
| Canon UUID with CMT1–4 and unknown children | inspect metadata | preserve the exact bounded bytes and report the known structure |
| Multiple PCM tracks including twos/in24 and any additional corpus variants | read samples | preserve every track, byte order, physical sample extent and timing; match FFmpeg packet grouping |
| Timecode and CTMD tracks | enumerate all packets and an individual track | preserve exact data and order; no dropped tracks |
| Valid co64 offsets above 2 GiB | open and seek to a frame | read indexed packet bytes without loading the complete media or overflowing |
| Truncated or malicious boxes, out-of-range sample offsets, oversized counts and inconsistent indexes | open or enumerate | refuse with a named bounded failure, or recover only explicitly documented safe cases |
| Legacy RMF clip with sibling frames and associated files | open the clip | identify the correct variant and order from verified layout; preserve metadata and audio or refuse specific unsupported structures |
| Valid CRM with CRAW decoder unavailable | enumerate and request decode | demux succeeds; decoder request names the missing codec |
| Streams and packets read from a CRM, with its metadata | muxed as CRM | a movie our reader and ffprobe read back with the same tracks, sample entries, Canon UUID and sample bytes |
| Streams without the original Canon metadata UUID, or without a CRAW track | muxed as CRM | refuse by name; Canon metadata is not synthesised |
| RMF output requested | registry checks writability | refuse: no RMF layout is established |
| Existing CRM and decoder once #1557 is available | viewer opens, steps and converts | decoded frames and timing match the SDK export |

Implement the executable NUnit cases before the corresponding production
change. The synthetic box fixtures should independently construct table
values and payloads, including malformed inputs. They supplement, not
replace, real-file tests. Compare exact packet payloads with ffprobe hashes
where supported and compare box structure with ExifTool/another independent
parser. Use the existing external-tool categories, and record oracle version,
source, sample SHA-256, license and expected outputs.

For each actual clip capture:

```sh
ffprobe -v error -show_format -show_streams -show_packets -show_data_hash sha256 -of json clip.CRM
exiftool -v3 clip.CRM
```

Record Canon Cinema RAW Development version and frame count/duration;
once the codec is available, export corresponding TIFF/DPX frames for
pixel comparison. Preserve the captures with the test fixtures when
redistribution permits. Do not publish evaluation-only original footage.

## Corpus gate and outstanding evidence

- C200: structural trace and separately published stream summary found; neither
  original binary nor complete packet hashes acquired.
- [C500 Mark II evaluation sample](https://www.cined.com/canon-c500-mark-ii-lowlight-test-6k-raw-clip-download/):
  camera-original 5952 x 3140, 25 fps, 12 bit, evaluation only. The article
  is accessible; the actual clip has not been downloaded, hashed or probed.
- [Historical Canon C200/C700 sample page](https://cweb.canon.jp/cinema-eos/raw-sample/download.html):
  could not be retrieved. Find an accessible vendor mirror or obtain
  originals with explicit test/redistribution permission.
- HQ/ST/LT, other audio layouts, large files, and RMF frame and companion-file
  sets: no acquired fixtures. The RMF metadata appendix is not a binary
  layout specification and cannot justify offsets, magic or sequence
  assembly guesses.
- Neither ffprobe nor Cinema RAW Development has been executed on the
  candidate corpus. No captured packet JSON, hashes or decoded frame
  comparisons exist yet.

Keep #1558 open until the evidence gate and implementation acceptance tests
are satisfied. An initial bounded CRM demuxer may be exposed separately from
unverified RMF, with limitations clearly recorded; synthetic tests based on
the published C200 layout are not a substitute for real clip verification.

ExifTool distinguishes the two Canon RAW types using the CNCV compressor
version prefix: CanonCRM for video and CanonCR3 for stills. Require the
Canon metadata UUID and a complete CNCV prefix within the bounded box walk,
not an arbitrary substring of the file. See https://exiftool.org/TagNames/Canon.html
and the pinned C200 capture above.

The first increment handles unfragmented CRM clips with
one sample description per track; it uses the shared ISO sample-table walk.
PCM version 0/1 descriptions with a known integer PCM tag and stsz=1 use
physical bytes per audio sample frame (channels × bytes per sample); preserve
individual ISO audio samples, not FFmpeg's implementation-specific packet
grouping. Unverified PCM entry versions/layouts are refused by name. Preserve
the complete Canon movie UUID on the typed container. The typed FromFile reader retains only ftyp and moov (128 MiB cap), reads
individual packets by absolute 64-bit offset (256 MiB packet cap), and opens
one source stream per packet enumeration. Registry file-based stream/metadata queries use the typed path; registry
byte-array and viewer access, full metadata interpretation, RMF and real-clip validation remain
acceptance requirements, not claims of this increment.

The typed reader exposes CMP1 version, coded and tile dimensions, nominal and
median bit depth, plane count, CFA selector, encoding type, wavelet levels and
media header size. IAD1 uses inclusive 16-bit bounds at payload offsets
16/18/20/22; the active area is reported only when it is within the CMP1
readout and matches the display size. Missing or inconsistent bounds are not
invented. The complete Canon UUID and each child payload are retained, but
individual maker-note tags and additional top-level UUIDs are not interpreted.

Run the opt-in camera-original ffprobe test with CRM_SAMPLES pointing at a
directory of acquired CRM clips. The test compares descriptors, SHA-256 packet
payloads, timestamps, durations and video key flags. PCM samples are aggregated
only for comparison to FFmpeg packet boundaries. No original file has been
checked by this test yet.

The CRM path refuses truncated top-level boxes, missing/duplicate size or
chunk-offset tables, out-of-bounds table counts, inconsistent timing totals,
invalid chunk runs/description indexes, and packet ranges outside an mdat
payload. The shared non-CRM MP4 reader retains its existing recovery policy.

### Indexed packet access

`CrmContainer.ReadPacket(streamIndex, sampleIndex)` returns the original coded
packet at a zero-based track sample index, with the same timestamps and sync
flag as sequential enumeration. Locate the containing chunk through stsc runs,
then calculate the byte offset from the fixed sample stride or the preceding
sample lengths within that chunk. Derive time from stts and ctts runs and sync
status from stss. Do not enumerate or read preceding media payloads. Out-of-range
indexes throw ArgumentOutOfRangeException; malformed sample ranges and
unrepresentable offsets or timestamps throw InvalidDataException. Memory and
file-backed readers have the same behavior.

## Packet-copy writer

`CrmWriter` remuxes the streams and packets of an existing CRM. `CrmContainer.Metadata` carries the
whole Canon metadata UUID as the container entry `CRM` / `Canon metadata UUID`; the writer requires it,
with its CNCV `CanonCRM` box, and a CRAW video track, and refuses otherwise. It writes the layout of
the C200 capture where that is known: `ftyp` major brand `crx `, minor version 1, compatible `crx ` and
`isom`; a `moov` that opens with the Canon UUID, copied byte for byte; every track's sample entry
copied verbatim (CRAW with CMP1/CDI1/IAD1, `twos`, `tmcd`, `CTMD`); the timecode track with QuickTime's
`tmcd` handler, the others `vide`, `soun` and `meta`. The sample tables are the shared MP4 writer's: one
sample per chunk, `stsz` with each sample's byte length (so PCM is no longer written with the legacy
stsz=1 table; the reader takes both), 32-bit `stco`, `mdat` before `moov`, under 4 GiB.

Verified: the structural fixture remuxes to a movie our reader reads back with identical tracks,
sample entries, timestamps, durations, flags, sample bytes and Canon UUID, and ffprobe (FFmpeg's
QuickTime demuxer) reports the same tracks, codec tags and sample bytes for the original and the
remux. Not established: whether Canon's software reads the remux. The Canon UUID's `CTBO` table
records box offsets of the original file and is copied unchanged, so after a remux it points into
the original layout; other top-level UUID boxes of the original (XMP, previews) are not carried. No
Canon tool was available to check either.

