# Canon Cinema RAW Light (CRAW) — acceptance specification

Issue [#1557](https://github.com/Hawkynt/PNGCrushCS/issues/1557). Status: research,
not implemented. This specifies the required observable behaviour and records
which parts of the wire format are established; it is not a complete bitstream
specification and does not advertise support.

## Scope and separation of responsibilities

- Decode Canon Cinema RAW Light HQ, ST and LT, with 10- and 12-bit Bayer
  samples as supported by the originating camera. Preserve the CFA layout,
  original precision, active image geometry and recorded Canon Log 2/3
  metadata. Do not equate the sample-entry depth with sensor precision.
- The explicit decode-only exception in the issue applies to writing:
  there is no verified managed encoder or published encoding specification.
  Do not advertise a CRAW encoder. Copying an existing compressed sample
  or trimming an existing CRM clip is not encoding a picture.
- CRM demuxing, sample tables, PCM, timecode, legacy RMF and timed metadata
  extraction are the container's responsibility ([#1558](https://github.com/Hawkynt/PNGCrushCS/issues/1558)).
  This codec must not parse a complete movie merely to decode one packet.
  Integration requires the demuxer to retain the sample description and
  associate each timed metadata sample with its corresponding video frame.
- The registered decoder will consume `MediaStreamInfo` and `CodedPacket`
  through `IVideoCodecDecoder<T>`. Preserve the existing separation between
  codec-private configuration, coded bytes and container-private framing.
  Do not invent a private packet prefix or a Matroska codec ID. Determine
  the precise configuration and metadata contract using actual files before
  registering a decoder.
- Keep a sensor-domain result separate from the developed display image.
  Canon's log selection, white balance, black/white levels, crop, gamut and
  development parameters must not be silently replaced by generic sRGB.
  A comparison of Bayer samples is not a comparison of developed RGB.

## Established wire-format evidence

CRM is an ISO base media file variant using the `crx ` brand and a `CRAW`
video sample entry. The Canon CRX codec configuration is held in its
`CMP1` child, not inferred from dimensions or bitrate. A frame's coded data
is divided into tiles, planes and subbands. The documented markers include
FF01/FF02/FF03 and their later FF11/FF12/FF13 forms. CRX configuration
describes geometry, tiling, planes, CFA, sample precision, encoding type,
wavelet levels and the length of the frame header.

For tested EOS R5 CRM footage, upstream investigations establish encoding
type 3, requiring reconstruction from all four decoded planes rather than
the direct Bayer-plane assembly used by encoding type 0. Extended CMP1
configuration can select a median precision different from the output
precision. Do not assume the median defines the output clamp. Upstream
also reports that some LightRaw footage already incorporates white
balance and that log-enabled footage can have a different sensor-domain
scale. These observations must not be extrapolated to all cinema cameras
without a sample-backed comparison.

The existing `FileFormat.Cr3.CrxDecoder` in the image package already
implements CRX band decoding, quantisation, inverse wavelets and tiling.
The video package already references that image package. Its current
internal decoder explicitly rejects encoding types other than 0. Share
that implementation through a narrowly scoped, validated API rather than
copying or rewriting the same entropy decoder. Preserve existing CR3
behaviour. Type 3 plane reconstruction, distinct precisions, safe
allocation and the per-frame development/metadata path must be
established and tested before enabling CRAW in the video registry.

## Behaviour and acceptance tests

| Given | When | Then |
| --- | --- | --- |
| A camera-original HQ, ST or LT CRM and its matching independent sensor export | A valid packet is decoded | The Bayer sample values, CFA, precision and geometry agree with the reference; test each mode and every legal bit depth represented by that camera |
| A CRM recorded with Canon Log 2 or 3, including differing timed metadata between frames | Frames are decoded and developed | The recorded log mode and frame-specific parameters are preserved; developed pixels match the Canon oracle under explicitly matched settings and a measured, documented tolerance |
| A clip with independently coded pictures | A fresh decoder starts on a later key frame | Its output matches the same frame reached sequentially |
| A clip with a missing or empty packet | The packet is supplied | No fabricated decoded frame, stale picture or unbounded allocation; repeat/concealment is permitted only with evidence of a defined repeat convention |
| The smallest legal, a non-block-multiple and a large legal frame | The packet is decoded | The stated dimensions and crop are respected without reading beyond plane or tile bounds |
| A valid packet and its original configuration | 1,000 deterministic single-byte mutations, and truncations at field/record boundaries, are decoded | Each attempt either yields a bounded valid result or a documented format refusal; no unexpected exception, out-of-bounds access or runaway allocation |
| An invalid or unsupported CMP1 precision, encoding, level or layout | The decoder is created or invoked | A named refusal identifies the offending field; checked size arithmetic precedes allocation |
| A non-CRAW video stream, or a CRAW entry carrying JPEG rather than CRX | Codec selection occurs | The CRX decoder is not selected for an unrelated payload |
| Existing CR3 still-image fixtures | The shared CRX core is changed | The existing image decoder retains its reference outputs |
| A real CRM with video and timed metadata | Crush.Viewer opens, seeks, steps and converts it | Correct frames are produced and can be exported to a supported target; CRAW is not offered as an encoding target |

Tests belong in the existing NUnit codec and viewer suites. Capture the
red test before implementing its behaviour. Record fixture hashes,
camera/firmware, modes, frame indices, packet configuration, oracle
version, output representation and settings. Do not call a generated
packet an independent oracle; it is useful for focused malformed-input
and arithmetic tests only. Do not mark the format implemented in
`README.md`, `REFERENCE.md` or `docs/MISSING-FORMATS.md` until the
corresponding acceptance tests pass.

## Sourcing and licence decision

1. Reuse the repository's [CRX implementation](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Cr3/CrxDecoder.cs)
   and its [provenance notice](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Images/Formats/Cr3/THIRD-PARTY-NOTICE.CRX.txt).
2. [AdrianEddy/canon-raw](https://github.com/AdrianEddy/canon-raw) is MIT or
   Apache-2.0 according to its README. It is not a managed codec algorithm:
   decoding and development call Canon's separately licensed native SDK.
   Its SDK-free container crate is relevant to the separate container issue.
   The native SDK is an oracle candidate, not a package dependency.
3. [LibRaw CRM support](https://github.com/LibRaw/LibRaw/pull/446) and
   [DNGLab CRM support](https://github.com/dnglab/dnglab/pull/100), with
   [their original investigation](https://github.com/dnglab/dnglab/issues/97),
   are behavioural references. As recorded by the existing CRX notice,
   LGPL-2.1-only/CDDL source is not to be converted into this LGPL-3.0-or-later
   package. Derive tests and independently implement the missing behaviour.
4. [Laurent Clévy's CR3/CRM notes](https://github.com/lclevy/canon_cr3) and
   [Aeroquartet's frame header analysis](https://aeroquartet.com/treasured/canon-raw-light.en.html)
   provide descriptions of the container/configuration and coded record
   structure, but not a complete cinema bitstream standard.
5. Canon's [EOS R5 C format overview](https://cinemaeos.canon.ca/products/cinema-eos-cameras/eos-r5-c/),
   [Cinema RAW Development](https://app.ssw.imaging-saas.canon/app/en/crd.html)
   and [Digital Photo Professional RAW movie export documentation](https://cam.start.canon/en/S002/manual/html/UG-11_RAWvideo_0010.html)
   establish format modes and export capabilities. They do not specify
   entropy coding or a new-frame encoder.

No third-party code or dependency is introduced by this specification.

## Corpus acquisition and remaining blockers

| Candidate | Evidence | Limitation |
| --- | --- | --- |
| [DNGLab #97](https://github.com/dnglab/dnglab/issues/97) | R5 StandardRaw/LightRaw and log-mode test-media links, single-frame CRM attachment | Not a proven Cinema EOS HQ/ST/LT matrix; access and redistribution must be checked |
| [RawDB](https://rawdb.dnglab.org/) and [DNGLab expected digests](https://github.com/dnglab/dnglab/tree/main/rawler/data/testdata/rawdb/Canon) | Existing R5 C and other CRM corpus metadata and checksums | Actual compressed bytes are hosted separately; upstream CI uses an authenticated cache; one R5 C sample is about 2 GB |
| [CineD C500 Mark II](https://www.cined.com/canon-c500-mark-ii-lowlight-test-6k-raw-clip-download/) | Camera-original 6K clip download announcement | Mode, depth, rights and oracle results not yet verified |
| [R5 C first-look footage](https://www.youtube.com/watch?v=9XKUqI9frB8) | Download announcement naming HQ, ST and LT | Original sample availability, exact modes and rights not yet verified |

The historic Canon Japan sample URL could not be retrieved. A public
download announcement does not itself permit redistribution. None of the
listed sources has been acquired and verified as a test fixture here.

Before implementing the production codec, acquire rights-cleared short
clips or independently extracted frame packets with their complete CMP1
and relevant metadata for the legal mode/precision/log combinations.
Capture raw sensor-domain outputs from LibRaw or DNGLab, plus Canon
SDK/Development outputs with matched development settings. Use Canon's
DPP segment extraction where suitable to reduce clip size without
re-encoding; record any metadata lost by this operation. Record hashes
and provenance in the fixture manifest, and arrange a repeatable oracle
path or commit permitted reference output.

The actual HQ/ST/LT corpus, independently captured expected pixels,
measured developed-output tolerance, type 3 reconstruction specification,
safe malformed-input tests, codec registration, and the CRM/viewer
integration remain unverified or unimplemented. This document does not
satisfy the issue's implementation or Definition of Done.
