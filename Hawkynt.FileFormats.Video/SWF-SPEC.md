# SWF embedded media (#1420)

References: [Adobe SWF v19](https://studylib.net/doc/18347728/swf-file-format-specification), [FFmpeg demuxer](https://ffmpeg.org/doxygen/trunk/swfdec_8c_source.html), [muxer](https://ffmpeg.org/doxygen/trunk/swfenc_8c_source.html).

## Contract

The eight-byte header holds FWS/CWS/ZWS, version and little-endian uncompressed length including the header. CWS uses a zlib body; ZWS uses LZMA with a separate compressed length and five property bytes. RECT is an MSB-first signed bitfield in twips; frame rate is unsigned 8.8 and frame count UI16. Tags have a UI16 code/length (10/6 bits), with UI32 length when the short length is 63. End terminates the timeline; ShowFrame advances its clock.

DefineVideoStream (60) declares character ID, frame count, width, height, flags, codec (2 FLV1, 3 FSV1, 4 VP6F, 5 VP6A, 6 FSV2). VideoFrame (61) carries character ID, frame number and opaque codec bytes. Frame number is the video timestamp in units of 256/frame-rate-field seconds. Unknown codecs retain numeric identity. SoundStreamHead/2 (18/45) declares rate, sample size, channel count, compression and nominal samples per block. SoundStreamBlock (19) carries the coded sound; MP3 adds UI16 sample count and SI16 seek samples outside the payload. Audio timestamps count samples. DefineBitsJPEG2 (21) is a character ID followed by image bytes; JPEG3 (35) adds a UI32 image length and separate zlib alpha. Images are not vector-rendered.

## Observable behaviour

- Given a valid movie with several declared video characters, when enumerating streams and packets, then IDs route opaque payloads to the proper stream with the declared dimensions and exact fixed-point timing.
- Given FWS and its CWS and ZWS equivalents, when reading them, then packets and stream descriptions agree.
- Given a truncated tag, when walking packets, then complete earlier packets are returned and the incomplete tag raises InvalidDataException.
- Given supported coded packets on an exact SWF timeline, when muxed and demuxed, then bytes and timestamps survive without a codec.
- Given a stream or feature not representable by the writer, when muxing, then a named refusal occurs rather than silently dropping a media stream.

The muxer writes a fresh media timeline, not a reconstruction of the original interactive movie. Vector shapes, scripts and arbitrary display-list semantics are outside scope. No index is defined for embedded video; packet scanning is the fallback. External sample and oracle comparisons are required before claiming complete support.

## Implementation boundaries

The reader limits inflated bodies to 256 MiB and enumerates root and nested sprite tags (maximum depth 64). ZWS supports the raw LZMA1 properties and the compressed-length conventions including or excluding those properties. Video frame numbers are character-local timestamps; JPEG packets are ordered by definition, not display-list evaluation. Audio timestamps count samples from the stream header; MP3 block counts and signed seek prefixes are retained. The writer emits FWS version 8, supports exact common 8.8 video rates, and buffers packets to determine counts. A JPEG sequence requires successive timestamps, with alpha preserved but not decoded. ADPCM and unknown audio framing can be copied with their original sound headers. Nested sprite tag lists are scanned without instantiating or executing sprites; each sprite has its own streaming sound context. DefineSound (14) exposes a single character-local audio packet with its UI32 sample count and optional MP3 SI16 seek field. Metadata (77) is exposed as a UTF-8 XMP text entry named SWF:XMP and written with the FileAttributes HasMetadata flag. The muxer can copy DefineSound definitions and their packet prefix, but does not reconstruct sprite placement, event triggers, arbitrary display-list playback, scripts or general shape rendering. It refuses multiple streaming audio tracks; the one supported streaming track is written into the root timeline. No CWS or ZWS writer mode is exposed. Screen Video 2 keyframe flags cannot currently be recovered reliably from the raw payload; JPEG3 alpha is retained verbatim on packet copy. On decode, its zlib stream must contain exactly one opacity byte per JPEG pixel. JPEG3 RGB is premultiplied; clamp components to opacity and convert to straight RGBA (zero opacity yields zero RGB). A malformed alpha plane is an explicit decode error. Ordinary Motion JPEG streams do not interpret container-private bytes as alpha. External samples and end-to-end conformance remain to be verified.

LZMA implementation provenance: [LZMA SDK](https://www.7-zip.org/sdk.html), Igor Pavlov, public domain.
