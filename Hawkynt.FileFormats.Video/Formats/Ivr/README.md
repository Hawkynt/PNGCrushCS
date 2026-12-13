# RealNetworks Internet Video Recording (IVR)

Sources: [FFmpeg rmdec.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/rmdec.c) (LGPL-2.1-or-later, sourcing rung 1), [MultimediaWiki IVR](https://wiki.multimedia.cx/index.php/IVR). Public recordings are listed at https://samples.mplayerhq.hu/real/ivr/ (GallatinForest.com2.ivr, Opener_rm_hi.ivr, SherwinWilliamsCommercial.ivr). They are not redistributed here.

## Wire contract

All integers are unsigned big-endian. A single record begins with `.REC`, byte zero, and a 32-bit property count. Each property has a one-byte type, 32-bit key length, key bytes, 32-bit value length and value bytes. Types 3, 4 and 5 are a four-byte integer, binary bytes and string respectively. Keys and strings may have a trailing NUL. The record's StreamCount determines the number of stream headers (opcode 1, then property count and properties). Stream OpaqueData contains RealMedia codec descriptions; use MIME type and the description to identify the codec. Time base is 1/1000. Preserve unknown codecs as coded data. MLTI wraps a 16-bit rule count and rule-to-description table, then a 16-bit description count and length-prefixed descriptions. A single description is unwrapped (every rule must name description zero). Multiple alternatives require rule selection not established for IVR packet headers and are refused by name rather than guessed.

Opcode 6 ends the headers: 12 bytes of ancillary fields followed by a 64-bit offset relative to the REC signature. The offset points to opcode 8 followed by eight ancillary bytes. Opcode 2 holds timestamp (4), stream ordinal (2), flags (4), payload length (4), ancillary/checksum field (4), then RealMedia payload. FFmpeg ignores the flags and passes zero packet flags into its RealMedia parser; no key-frame claim is made from the undocumented IVR flags. Opcode 7 with eight zero bytes ends the stream; nonzero values are continuation markers, not seek targets, as in FFmpeg. Seeking scans the packet walk; undocumented index contents are not interpreted.

A collection starts with `.R1M\0\1\1`, a length-prefixed name, five ancillary bytes and a zero-terminated list of absolute 64-bit entry offsets. As FFmpeg does, open the last listed entry: opcode 1 with length-prefixed metadata, opcode 2 and 16 ancillary bytes followed by a REC header. Earlier recordings are not part of this selected timeline; collection authoring and enumeration of earlier recordings are not provided by the single-timeline API.

The reader retains raw typed properties and exposes textual recording metadata through the common metadata API. RealAudio versions 3, 4 and 5 expose their codec tag, sample rate and channel count from the opaque header. Complete packet payloads are read lazily, with the shared RealMedia video fragment assembly and unchanged audio interleaver blocks. Invalid lengths, offsets, stream numbers, unsupported opcodes and truncated packets produce InvalidDataException; already yielded packets remain valid.

The fixture writer emits a single REC with typed record/stream properties, no index, a patched data offset, and a terminating opcode 7. It accepts RealMedia video/audio descriptions and coded packets, not arbitrary codec transcodes. Millisecond timestamps must fit uint; distinct DTS is not representable. It writes zero ancillary fields and does not claim compatibility with proprietary checksum validation. Arbitrary binary/header properties and collection metadata are not representable by the generic mux API. The format-specific writer overload accepting an opened IvrContainer retains its selected record's original property blocks and supports opaque non-video streams; it writes the selected record, not the collection wrapper. Unknown non-audio/video stream authoring is refused by name.

## Observable behaviour

- Given a handcrafted record with video and audio streams, opening it exposes codec tags and millisecond timing and walking it yields the complete packets in storage order.
- Given a collection wrapping that record, opening it selects the last entry.
- Given a truncated packet, complete packets before it are yielded and the next move reports invalid data.
- Given supported stream descriptions and packets, mux then demux retains bytes, timing and slice boundaries; a flipped signature is not recognized.
- Given an unknown stream ordinal or impossible offset, reading fails without allocating the claimed length.

## Corpus validation

Set `IVR_SAMPLES` to the directory containing the three named recordings and run the `IvrCorpusTests` fixture with FFmpeg installed. It compares each audio/video stream's FFmpeg frame hashes (RGB24 or PCM S16LE) before and after the format-specific packet-copy mux. The samples are not fetched implicitly by tests. A packed RealMedia payload's subsequent frames do not have a separate outer timestamp in the shared assembly contract; the mux refuses packets whose timestamps cannot be established.

Independent FFmpeg validation is required before claiming VerifiedBy; local round-trip alone is not evidence. Real sample and viewer playback results are not yet measured.
