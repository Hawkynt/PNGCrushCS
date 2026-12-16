# Black Diamond STR — container evidence and implementation contract

Issue [#1204](https://github.com/Hawkynt/PNGCrushCS/issues/1204) concerns the PC game's Black Diamond STR, not PlayStation CD-XA STR.

## Established wire facts

A chunk starts with a four-byte tag followed by a four-byte size field.

| Bytes at chunk start | Meaning |
| --- | --- |
| 4D 52 46 49 (`MRFI`) | Intra-frame video |
| F8 F8 F7 F7 (little-endian 0xF7F7F8F8) | IMA ADPCM audio |

The size field's byte order, whether it counts the prefix, padding and alignment are not established by the available text. Do not select any of these conventions without independent evidence. A tag may occur in compressed data; scanning for the next tag is not a substitute for framing.

The video is a proprietary intra-only vector-quantized format, not a standard Cinepak bitstream. Its documented frame methods are 5 and 6. The frame carries palette-index and YUV codebooks together. Audio uses IMA ADPCM, but its packet-specific header, predictor initialization and nibble/channel layout are not established. The game uses external scene information: 160×120 and 320×240 images and approximately 11 kHz stereo or 22 kHz mono audio can occur in the same file. The exact scene boundaries, time base and audio rate are not established by the descriptions alone. Do not invent metadata or pass the proprietary payloads to a standard Cinepak or IMA-WAV decoder.

## Observable behaviour

- Given a prefix starting with either exact tag, when the signature is inspected, then the corresponding chunk kind is identified without needing the payload.
- Given fewer than four bytes, a changed first tag byte, or a tag at a nonzero offset, when the signature is inspected, then it is not recognized.
- Given a valid video or audio tag and at least eight bytes, when the prefix is inspected, then the size field is available as four uninterpreted bytes; a truncated prefix is refused.
- Once the size convention is established, given complete chunks followed by a truncated chunk, when packets are enumerated, then complete packets precede a controlled truncation error and no allocation is based on an unchecked size.
- Once scene metadata and framing are established, given mixed video/audio chunks, when demuxed, then packet bytes, order, stream parameters and timing agree with the independent oracle; all video packets are intra frames.
- Given demuxed packets, when remuxed, then their byte content and order are preserved, and all metadata which cannot be represented is refused rather than silently discarded.
- Given unsupported scene metadata or codec modes, when playback or writing is requested, then a named refusal replaces speculative output.

## Evidence and gate

- [MultimediaWiki: Black Diamond STR](https://wiki.multimedia.cx/index.php/Black_Diamond_STR): tag and size fields, video header, codebook arrangement.
- [Kostya Shishkov: CinEApak, 2025-02-11](https://codecs.multimedia.cx/2025/02/cineapak/): intra frames, external scene selection, mixed audio modes; the comment on February 13 explicitly leaves companion index interpretation unresolved.
- [NihAV Game Tool](https://nihav.org/game_tool.html): support since 0.3.0; issue identifies 0.6.0 as a GPL-3.0 oracle (sourcing rung 2, no implementation reuse). Source archive could not be retrieved; no standalone sample was located. No compatible implementation was located. The current evidence is rung 4 published reverse-engineering material.

The implemented scope is prefix inspection only. Keep the container out of the generated registry and the support table until framing is proven. Keep the missing-formats entry. Obtain a reference archive or real STR plus companion scene data; measure sizes and boundaries, establish scene timing and audio headers, then compare packets and frames with `na_game_tool -f psy-str`. A self-round-trip is not interoperability evidence. Writing is limited to packet-copy or fixture production as specified in the issue; no game-compatible authoring is claimed.


## Reproducing the missing framing evidence

The upstream release page links directly to the [0.6.0 source archive](https://nihav.org/na_game_tool-0.6.0.tar.bz2) and the [0.3.0 source archive](https://nihav.org/na_game_tool-0.3.0.tar.bz2), the first release listing Psychic Detective support. Both downloads failed through the available web retrieval; direct HTTPS retrieval failed at DNS resolution. The [upstream Git index](https://git.nihav.org/) lists the main NihAV projects, not a separate game-tool repository. Searches for a mirror did not yield the game-tool source.

For a reproducible continuation on a machine that can retrieve the archives:

1. Download one of the source archives, record its SHA-256 and inspect its license, `FORMATS.md` and `README.md`. Locate the Psychic Detective format by its registration name or chunk tags.
2. Derive wire facts without porting the GPL implementation: size-field endianness and extent, any alignment, segment termination, video dimensions and audio predictor/channel metadata. Record whether each fact comes from the reader or from a real file.
3. For each distinct scene mode, record actual chunk start offsets, next-chunk offsets, tag and raw size field. Check the interpretation against both audio and video chunks; a single matching offset is not evidence that padding or size conventions hold generally.
4. Build the reference tool separately with `cargo build --release` and export a complete scene using the invocation documented by that release. Record the command, source version, sample SHA-256, frame count, dimensions, frame timing, PCM sample count and checksums. If scene-selection parameters are required, record them too.
5. Turn the measured boundaries and metadata into independently constructed NUnit fixtures, including truncation after at least one complete packet. Test the actual reference tool against written fixture chunks before adding a writer to the registry.

The companion index remains a separate unresolved problem: the author's February 13, 2025 comment explicitly states that its contents had not been decoded at that point. A reader must not claim that one guessed width, height or audio configuration describes an entire multi-scene STR. If the oracle requires external scene selection, document that requirement explicitly rather than silently synthesizing global stream metadata.
