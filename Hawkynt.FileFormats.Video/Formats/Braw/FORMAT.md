# Blackmagic RAW container (.braw)

Scope: issue #1551. This is the packet container, not the sensor-image decoder (#1552).

## Sources and evidence

- [Apple QuickTime file format](https://developer.apple.com/documentation/quicktime-file-format): movie, track, media and sample-table atoms; sample descriptions and indexing.
- [FFmpeg MOV BRAW demux proposal, April 2025](https://ffmpeg.org/pipermail/ffmpeg-devel/2025-April/342223.html): extension and tags brxq, brhq, brst, brlt, brvl, brvm. These identifiers are factual interoperability constants, not implementation code.
- [Blackmagic RAW](https://www.blackmagicdesign.com/products/blackmagicraw): constant-bitrate and constant-quality profiles, embedded metadata, editable JSON sidecars and colour processing.
- [Aero Quartet bitstream observations](https://aeroquartet.com/treasured/blackmagic-raw.en.html): QuickTime structure with video, audio and timecode, and frame-local metadata ahead of coded imagery.
- [Vendor sample downloads](https://www.blackmagicdesign.com/event/blackmagicrawinstaller) and [URSA Cine gallery](https://www.blackmagicdesign.com/products/blackmagicursacine/gallery/): candidate camera corpus, not yet measured.

Rung 1: the existing managed MOV demuxer provides sample tables and opaque packet
walking. Rung 3: public QuickTime and vendor documentation defines the container
and sidecar contract. No GPL decoder or SDK implementation is incorporated.

## Observable behaviour

- Given a QuickTime atom tree with a video track whose first sample description
  has one of the above tags or the issue-listed braw, brvn, brs2, brxh
  identifiers (the latter four still require camera evidence; brp is only three bytes and is not accepted without evidence of its fourth byte), when detecting the complete file, then identify it as Braw
  irrespective of extension or location of moov. Never identify it from a tag
  string in mdat or an unrelated track. An incomplete header without the
  sample description is inconclusive, not proof of BRAW.
- Given a clip with indexed video, PCM, timecode or metadata samples, when
  demuxing it, then use the MOV sample tables for sizes, offsets, timestamps
  and sync flags; preserve the original FourCC, complete sample description
  and bytes of each packet. Do not interpret profile ratios from the FourCC:
  no authoritative one-to-one mapping of all camera modes is available.
- Given a missing movie or an ordinary MOV with no BRAW video track, when
  explicitly opening as BRAW, then refuse it. Truncated or invalid sample
  tables follow the existing MOV reader's bounded packet-walk behaviour.
- Given a movie-level QuickTime metadata atom with a keys table and indexed ilst,
  when reading clip metadata, then preserve each key namespace, key name,
  type indicator, locale and value bytes; expose UTF-8 text through the
  standard metadata model. Unknown value types remain opaque. The
  [Apple metadata atom contract](https://developer.apple.com/documentation/quicktime-file-format/metadata_atoms_and_types)
  and [keys table](https://developer.apple.com/documentation/quicktime-file-format/metadata_item_keys_atom)
  define this structure. No private colour-science meaning is inferred.
- Given an explicitly supplied sidecar, when reading metadata, then parse
  the JSON separately without changing embedded metadata or guessing how
  SDK colour science applies overrides.
- Given opaque BRAW packets, when requesting a BRAW decoder or BRAW muxer,
  then refuse by name. Do not advertise writing: no published BRAW writing
  contract is available and a generic MOV file is not proof of a valid BRAW.

## Limits and validation

Constructed QuickTime fixtures exercise the container contract independently
of image reconstruction. They are not real encoded camera frames. The shared
reader currently exposes the first sample description, not description changes
within a track; compressed movie-header detection, private clip metadata atom
semantic interpretation, camera-specific compression/colour science, sidecar override
semantics, and random-access API beyond indexed packet enumeration are not
claimed. The existing byte-array reader also cannot open clips exceeding its
addressable array size. SDK/ffprobe comparisons and viewer playback require
real camera samples and the separate codec implementation. BRAW encoding
and BRAW-specific remuxing are not claimed.
