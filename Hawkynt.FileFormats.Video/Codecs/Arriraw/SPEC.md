# ARRIRAW and HDE (#1556)

Status: decode and encode of packed and HDE essence; packed and HDE decoding verified bit for bit against ARRI-recorded twins (below). No ART verification.

## Sources and scope

- [RDD 30:2014](https://pub.smpte.org/doc/rdd30/20140816-pub/rdd30-2014.pdf), sections 6.1 and 6.2: legacy V3 single-frame ARI, header and payload.
- [RDD 31:2014](https://pub.smpte.org/doc/rdd31/20140816-pub/rdd31-2014.pdf): deferred demosaicing and colour processing.
- [RDD 51:2020](https://pub.smpte.org/pub/rdd51/rdd51-2020.pdf), sections 5–7: HDE elementary stream.
- [RDD 54:2022](https://pub.smpte.org/doc/rdd54/20220505-pub/rdd54-2022.pdf), sections 6–8: packed and HDE essence in MXF; [RDD 55](https://pub.smpte.org/doc/rdd55/) describes metadata.
- [ARRI sample footage](https://www.arri.com/en/learn/camera-systems/camera-sample-footage-reference-image): paired ALEXA LF ARI/ARX, Mini LF and ALEXA 35 MXF RAW/HDE, one-frame MXFs and colour reference outputs.
- [ARRI Reference Tool](https://www.arri.com/en/software/postproduction-software/arri-reference-tool) is an external oracle, not a library dependency.

Sourcing rung 3: implementation-independent vendor disclosures. No licence-compatible reference implementation located; no SDK code or third-party expressive implementation is incorporated.

## Domain contract

The essence layer returns the original approximately-logarithmic photosite code values, not linear RGB. Legacy ARI starts in GRBG phase; MXF can declare any of the four CFA phases (RDD 54 section 7.4.1). The unpacker accepts an explicit CFA phase and preserves sensor order without spatial rearrangement. Legacy callers may use GRBG by default. A sensor mosaic is top down, right-justified in little-endian 16-bit samples with the actual precision recorded in CfaInfo. Linearization, active-area cropping, white balance, demosaic and LogC3/LogC4 colour transforms are separate processing steps; simply interpreting the sensor codes as linear RGB is not a conforming render.

Packed essence has three explicit modes, never inferred from the payload length alone. Ordinary 12-bit packing (legacy RDD 30, AR12) reads complete little-endian 32-bit words as an MSB-first bitstream and swaps adjacent decoded values. Reverse-packed 12-bit (AR1R) and 13-bit (AR13) fill each little-endian 32-bit word from its least significant bit, in sensor order. RDD 54 section 6.2.2 prose says "starting from the MSB" for all modes; ARRI camera files contradict it for the two non-legacy modes: the ALEXA 35 13-bit and the ALEXA Mini / Mini LF reverse 12-bit recordings decode to exactly the mosaic of their HDE twins only when read LSB-first (an MSB-first reading gives no match and a visibly scrambled raster). Legacy ARI frames from ALEXA XT, LF and 65 are smooth only under the MSB-first-and-swap reading. The initial core accepts complete word-aligned rasters only; other padding arrangements are refused until established by samples. The number of stored samples must equal width times height, with positive dimensions and bounded output size. Extra or missing payload bytes are invalid; empty packets are not repeat frames. Each valid packet is independent.

HDE is disclosed, not an undocumented format. The elementary stream starts HDE0, version 1. Row groups contain 16 values, including possible filler at the right boundary. A row predictor starts at zero and is shared across its groups; raw groups set the predictor to their last value. Differential groups reconstruct signed zigzag differences; reordered groups use the 16-bit selection mask to restore original order. Row size, parity, index, plane configuration and plane dimensions must be checked before assembly. Unknown versions, reserved indicators and impossible sample values must be refused explicitly. RDD 51 Table 8 in the public PDF omits indicator values 16–28. They continue the table's triangular pattern (large size 5 for 16–21, large size 6 for 22–28, small size rising from zero); see "Camera verification".

Linearization is a separate operation following RDD 54 section 6.2.3, equation (1): for code values below 1024 return the code unchanged; otherwise take the upper bits as the exponent and the lower nine as the mantissa, returning ((1025 + 2 * mantissa) << (exponent - 2)) - 1. Return an int rather than silently truncating to ushort or clipping to a nominal sensor range. Reject codes outside the declared 12/13-bit precision. This is not a LogC colour transform.

### HDE elementary Bayer streams

The 13-byte global header is followed by four 10-byte plane descriptors (big-endian sizes). Accept version 1, group shape 0 and Bayer configuration 1, with four planes and either row interleave mode. Plane slots 0,1,2,3 map to the upper-left, upper-right, lower-left, lower-right CFA sites respectively. The IDs G,R,B,g distinguish the four colour roles; use the declared phase to validate them. Plane dimensions must match the corresponding alternating coordinates of the output raster, including odd dimensions; precision must match the requested 12 or 13 bits.

Each row starts with an eight-byte header: RO, big-endian wrapping row index (initially zero), 24-bit payload size, parity. Check all seven Table 6 masks. Require exactly ceil(planeWidth/16) groups and consume exactly the row payload length. Indicator 0 holds sixteen raw samples; equal widths hold sixteen zigzag differences; unequal widths hold a big-endian selection mask with eight set bits, then eight large and eight small differences. Mask MSB selects the first spatial value, set means large. All groups occupy complete bytes. Reject indicators 172–255 (reserved). Large size n covers indicators 1 + n(n+1)/2 through 1 + n(n+1)/2 + n, small size rising from zero; the last of each run is the equal-width form. Validate real samples against their precision; discard unspecified right-edge filler. No error concealment. Require exact packet consumption and reject dimensions exceeding representable output or impossible given the minimum row/group overhead.

### Codec seam

The legacy reader in #1555 (PR #1633) describes its stripped packed payload as AR12 / ARRIRAW with 12 bits per pixel, or AH12 / ARRIRAW HDE for the directly framed HDE payload. Accept the earlier ARRI / ARRIRAW spelling too. Ordinary legacy packing uses GRBG; legacy HDE must identify its four CFA planes. Accept these exact textual IDs separately from the MXF UL contract. For MXF the sibling container PR #1633 supplies AR12, AR1R, AR13, AH12 and AH13, respectively, with the original RDD 54 Table 3 UL as CodecId and picture-start padding already removed. Require the exact tag, UL and depth combination. Packed MXF requires the 16-byte Table 4 CFA layout UL in CodecPrivateData (no default phase); HDE can infer phase from its four plane IDs when no CFA UL is supplied, otherwise cross-check it. The container-side extraction of that CFA UL from the processing subdescriptor is a dependency of packed MXF integration. Unknown or contradictory metadata is refused. The registered encoder accepts the legacy packed contract and the legacy AH12 / ARRIRAW HDE contract. Expose explicit elementary-payload decoding methods for the three packing modes and HDE, with declared geometry, precision and CFA phase; the caller must strip wrappers first. The registry row is partial. A packed elementary encoder produces only raw payloads for existing CFA code values and fixture construction, not camera files or metadata. Its registered stream contract is the same legacy 12-bit contract; explicit packing supports reverse 12-bit and 13-bit as well. Require exact Cfa16 storage, explicit matching phase and precision, positive word-aligned geometry and in-range codes; do not convert RGB into fabricated camera capture values. An HDE encoder (below) and a legacy ARI/ARX frame writer (#1555) are provided; no MXF writer.

### HDE encoder

The inverse of the decoder above, for 12- and 13-bit mosaics in any of the four phases (odd sides allowed): version 1, group type 0, four planes, interleave type 1 (rows of the four planes alternate, as in every camera file examined), Bayer configuration 1. Each group of sixteen takes the cheapest Table 7 form: raw (16 x precision bits), equal-width zigzag differences, or reordered (16-bit mask, eight values at the large width, eight at the small width, where the small width is that of the eighth-smallest difference). Ties prefer raw, then equal width. Right-edge filler repeats the last real sample of the row, so its differences are zero. The parity byte is the one value satisfying all seven Table 6 masks. RDD 51 section 6.1 has Codex assign the four-byte encoder ID; none has been assigned to this implementation, so it writes the unassigned, self-chosen ID "PNGC" rather than borrow one (camera files carry "CXS1"). On the three camera twins the re-encoded HDE decodes to the identical mosaic.

### Explicit colour processing

Use RDD 31 sections 5.2–5.6 for legacy ALEV III: expand stored AL codes, subtract the fixed black level 256, apply red/blue white balance (green unity), then bilinearly interpolate each missing component from available neighbouring sites of that colour in the 3x3 neighbourhood. Preserve known samples and do not replicate a different CFA colour at image edges. Matrix multiplication operates on black-subtracted linear values; the black addition in section 5.4 and subtraction in 5.5 cancel. Use the supplied row-major sensor-to-AWG3 matrix and scale by 0.18 * EI / (65535 * 4). Encode relative exposure using the eleven published EI parameter sets in section 5.6. Reject other EI values rather than interpolate undocumented parameters.

For ALEV 4, use the same phase-aware bilinear interpolation and explicit black level and white balance. The caller supplies the calibrated sensor-to-relative-scene-AWG4 matrix, including exposure gain and normalization. Encode each resulting scene-linear value with ARRI's [LogC4 specification, 2025-01-23, section 4.1](https://www.arri.com/resource/blob/278790/f3318e8c9c65617d8c5ca3f8b3e32051/2023-05-arri-logc4-specification-data.pdf), equations (2) and (3). These operations return interleaved floating-point RGB in the named log colour space, not display RGB; do not clamp negative or super-white values. A camera-specific calibration matrix is mandatory. No invented matrix, generic RGB conversion, automatic camera metadata selection or claim of matching ART's proprietary demosaic. The legacy fallback CCT/ND matrix tables and ALEV 4 calibration extraction remain separate integration work.

## Observable behaviour

- Given a valid sensor mosaic, when encoded as a packed elementary payload, then the documented packing vector is reproduced exactly and decoding restores every code. Given non-CFA, mismatched phase/depth, invalid sample values or invalid geometry, when encoding, then refuse.
- Given each of the five RDD 54 coding labels and matching stream metadata, when the registry decodes an elementary packet, then it dispatches the correct packing or HDE mode. Given missing packed CFA metadata or contradictory labels, then refuse instead of silently assigning a phase.
- Given either legacy packed tag, when the registry constructs a decoder and receives the stripped packet, then it returns the same mosaic as the packed-essence primitive. The encoder preserves that stream tag. Given the legacy AH12 / ARRIRAW HDE contract, decode the HDE0 payload and infer its phase from the plane IDs; encode HDE in the frame's own phase. Do not treat an MXF UL as a legacy textual ID.
- Given an unknown stream identity or depth, when requesting that legacy decoder, then refuse rather than guess.
- Given a word-aligned 12-bit packed packet, when decoded, then adjacent values are restored to sensor order, including values spanning word boundaries.
- Given the same bitstream in reverse-packed mode, when decoded, then no adjacent swap occurs.
- Given a 13-bit packed packet, when decoded, then values above 4095 and across word boundaries survive exactly.
- Given insufficient, excess or non-word-aligned data, invalid dimensions or an unsupported depth, when decoding, then fail before allocating an output raster.
- Given the four supported CFA phases, when unpacking the same payload, then only CFA metadata changes, not sample bytes.
- Given AL codes around the linear threshold and exponent transitions, when linearized, then the integer result equals equation (1), including values above 65535; reject codes outside the declared precision.
- Given independent valid packets in any order, when decoded, then their output is independent of previous packets.
- Given a synthetic HDE Bayer frame with raw, equal-width differential and reordered groups, when decoded, then the original CFA values match across both row interleave modes and predictor boundaries.
- Given truncated, inconsistent or reserved HDE structures, when decoded, then fail explicitly and do not read beyond the row.
- Given a two-by-two constant-colour sensor mosaic in each CFA phase, when demosaiced using explicit black and white balance, then all four pixels have identical expected RGB before logarithmic encoding.
- Given published LogC3 EI values and LogC4 relative exposure, when encoded, then black and 18% grey match the published functions; the LogC4 inverse preserves negative and positive exposure values within floating-point tolerance.
- Given missing calibration, wrong precision, malformed sample data or unsupported exposure index, when rendering, then refuse.
- Given the vendor's matching RAW/HDE footage, when extracted and decoded, then every stored sample matches exactly. Record source, camera, sample identifiers and hashes before claiming conformance.
- Given vendor reference renderings, when the separate colour pipeline is implemented, then compare the same metadata, crop and processing parameters with ART. Report measured error rather than declaring an arbitrary tolerance.

## Independent corpus comparison

For opt-in oracle testing, set ARRIRAW_ORACLE_DIR to a directory of independently extracted camera frames. Each case subdirectory contains a UTF-8 frame.json descriptor (Width, Height, Precision, Phase as one of Grbg/Gbrg/Bggr/Rggb, SwapPairs, Provenance), expected.cfa16 (right-justified little-endian 16-bit samples from an independent raw export), and packed.bin and/or hde.bin (stripped camera elementary payload). Provenance must identify the camera clip/frame and the export/extraction tool and version. Keep the source files and their SHA-256 hashes with the corpus; do not generate expected.cfa16 using this codec. Match the same camera frame and stored raster (not the cropped, demosaiced EXR).

The EncoderOracleTests corpus case compares every sample exactly, and, for packed.bin, compares the re-encoded expected mosaic with the original bytes. This is opt-in: absence of the corpus reports an inconclusive/ignored test, not successful independent verification. Supply both depths and both packing orders and paired HDE captures before claiming conformance. The public Frame.io collections and FTP workflow evaluation material are listed in ARRI's sample page; no footage has been acquired for this change.

## Camera verification

ARRI's public sample footage (ftp2.arri.de, listed on the ARRI sample page) supplies packed and HDE recordings of the same takes. They are commercial media and stay out of the repository; the conformance test `ArrirawCameraSampleTests.CameraPackedAndHdeTwinsDecodeToTheSameMosaic` reads them from `ARRIRAW_TWINS` and compares the first decoded mosaic with the SHA-256 captured below. The digests were captured from a separate decoder written for this purpose directly from RDD 51/54, whose packed and HDE decodes agreed sample for sample before any of this code changed.

| Take (packed / HDE file) | Camera, raster | Packing | SHA-256 of first mosaic (CFA16 LE) |
|---|---|---|---|
| SM0001C024_231013_144155_a12SO / _h12SO | ALEXA 35, 4608x2592 RGGB | 13-bit (AR13), RDD 54 labels | 6a54586f59572f3508c749ccb577e9f940445e1feaa9589e27d756fa51028d95 |
| F004C028_190925_MN99 .ARRIRAW / .HDE | ALEXA Mini LF, 3840x2160 GBRG | reverse 12-bit, ARRI-private labels | 3216878b914aae2ae22a89ebaeea7bcb937ab026ae67d54e2c0e056ed1528f6b |
| M003C005_161207_R00H .ARRIRAW / .HDE | ALEXA Mini, 2880x1620 BGGR | reverse 12-bit, ARRI-private labels | b9af6be4afb39e4aaa13a4287a4781d5d60e92aa9d41bdae76ad263f8d0c7be9 |

The ALEXA 35 HDE frame alone uses indicators 16–28 about 330,000 times; all 11,943,936 samples match the packed twin, which fixes the extrapolated rows of Table 8. The same holds for the two 12-bit takes. ARRI-recorded legacy ARI frames (ALEXA XT 3424x2202, LF 4448x3096, 65 6560x3100) were read independently by dcraw 9.28, which agreed with this reader on every sample of the XT frame.

## Remaining integration and verification gates

Not verified: the ARRI Reference Tool (art-cmd) has not read the encoder's HDE or the writer's frames, and no 13-bit HDE ARX or AR12-in-MXF camera file was available. Automatic camera calibration and an MXF writer remain open.

Legacy packed ARI writing is enabled by the maintainer's decision on #606 and provided by the Images package; the elementary codec remains a packed-payload encoder. RDD 51 discloses the bitstream, not an encoder's choices; the group selection above is this implementation's. Do not claim ART verification. No third-party SDK, native runtime or NuGet dependency is required.
