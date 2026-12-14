# Adobe HTTP Dynamic Streaming (HDS)

## References and scope

- [Adobe HTTP Dynamic Streaming 3.0](https://ossrs.io/lts/en-us/assets/files/adobe-hds-specification-8885755a21097e36f659cfb4e6044ad5.pdf), especially Annex C.
- [Adobe Flash Media Manifest 3.0](https://ossrs.net/lts/en-us/assets/files/adobe-media-manifest-specification-e860b7666f9738a3b406d94d3435b031.pdf), especially sections 11.4 and 11.15.
- [Adobe Flash Video 10.1](https://ossrs.io/lts/en-us/assets/files/video_file_format_spec_v10_1-95842d5d9c6e7091c510b72655ea9df7.pdf), FLV tags and F4V boxes.
- [FFmpeg HDS muxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/hdsenc.c), copyright 2013 Martin Storsjo, LGPL-2.1-or-later, named access recorded output and independent fixture generator. FFmpeg has no HDS demuxer.

F4M identifies media renditions and their named-access bootstrap. Resolve relative names using the manifest location, including external bootstrap files and nested manifests. Decode inline base64 bootstrap and optional AMF metadata. Follow local resources only, as other streaming containers do. Treat a live manifest as a finite snapshot, never poll. Reject unsupported DRM, non-HDS delivery, and non-named bootstrap profiles explicitly.

An abst box contains its timescale, media clock and segment/fragment run tables. Each asrt entry gives the first segment and fragments per segment; each afrt entry gives the first fragment, timestamp and duration (zero indicates discontinuity/end and has an additional byte). Compute fragment names as media URL + SegN-FragN using these runs, not lexicographic file order. Select the segment and fragment tables for the requested quality modifier; zero-duration forward gap runs are skipped, terminal markers stop the schedule, and reserved markers are rejected. Reject invalid counts, truncated boxes, zero timescale and unsupported profiles rather than inventing times. A final run ends at the recorded segment count or finite media clock. Bound the number of expanded entries.

An F4F fragment contains FLV tags in mdat, possibly preceded by afra, abst and moof (track information including tfhd). Walk bounded ISO boxes, including extended and end-of-file lengths. FLV tag boundaries are determined by their 24-bit payload size and trailing PreviousTagSize. Reconstruct FLV with its 13-byte header, optional manifest metadata script tag, and original tag bytes. Delegate codec identification, configuration, packet timestamps and key flags to the existing FLV reader. Do not treat metadata or repeated decoder configuration tags as frames. Seek via the bootstrap timeline or key-frame scan where an index cannot be used.

Mux a recorded named-access presentation: one FLV-compatible video/audio rendition per group, fragment names and external or inline bootstrap matching the FFmpeg writer layout. Cut on video key frames (audio-only on packet boundaries), repeat decoder configuration at fragment starts, and retain the original FLV timestamps and composition offsets. A standalone F4F can be written as an mdat containing FLV tags. A manifest and its resources are returned through FinishFiles; Finish returns a standalone F4F only for a single rendition, rather than pretending a single buffer contains a named-access presentation. Unsupported FLV mappings are refused by name. FFmpeg's HDS writer produces mdat-only fragments; complete authoring of optional ISO hint tracks and DRM is not promised.

## Observable behaviour

- Given a valid inline or external bootstrap, when a recorded manifest is opened, then the named fragments are visited in numeric run order with their correct clocks.
- Given an mdat with FLV tags and optional index/track boxes, when reconstructed as FLV, then the tag bytes are preserved and packet data, DTS, PTS and key flags match the FLV reader.
- Given damaged lengths, counts, invalid base64 or unsupported encryption, when read, then the reader rejects the data without trusting unbounded counts.
- Given FLV-compatible packets, when muxed to a recorded presentation and demuxed again, then packets and available stream metadata survive without decoding.
- Given an FFmpeg-generated HDS presentation, when reconstructed as FLV, then ffprobe/FFmpeg can inspect and decode the result; compare against the original FLV packets.
- Given a file-backed manifest, when opened via the registry or viewer, then the manifest retains its resource context.

- Given a movie fragment track header, when its flags declare optional fields, then the reader validates their exact lengths and track ID before using the FLV tags; missing fields, duplicate or absent track headers, and unknown flags are rejected. The ISO sample description is not used to reinterpret the FLV hint payload.

- Given an AFRA local entry, when its offset points into the associated fragment's FLV media tag, then seeking may begin at that tag's preceding PreviousTagSize. Use only video key frames (or audio tags for audio-only streams) with a decode time no later than the requested time. A nonmatching offset falls back to the ordinary key-frame walk; structural AFRA errors are rejected. Global AFRA entries are bounded and validated structurally but not used to request another resource; the manifest's named bootstrap addresses those fragments.

- Given a recorded manifest produced by the writer, when a test resolves its media URL, inspects the bootstrap and extracts the declared mdat payload without the HDS reader, then an ordinary FLV header plus those tags must yield a real decoded frame in FFmpeg. This is a payload interoperability check, not an independent HDS manifest demuxer.
