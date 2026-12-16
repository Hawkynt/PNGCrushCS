# Bethesda Softworks VID version 2

Source: [FFmpeg demuxer](https://ffmpeg.org/doxygen/trunk/bethsoftvid_8c_source.html), [block identifiers](https://ffmpeg.org/doxygen/trunk/bethsoftvideo_8h_source.html), [MultimediaWiki](https://wiki.multimedia.cx/index.php/Bethsoft_VID). FFmpeg code is LGPL-2.1-or-later, copyright 2007 Nicholas Tung (sourcing rung 1).

## File layout

All multi-byte fields are unsigned little-endian. The 15-byte header is `VID\0`, version 2, frame count (16 bits), width, height, global delay and a final 16-bit field (normally 14). Dimensions must be nonzero. The final field and global delay are retained in video stream container-private data (four bytes).

Block identifiers:

- 02: 768 bytes of RGB VGA palette, applied to the next picture. Consecutive palettes replace one another as in FFmpeg.
- 03: intra picture; 01: predicted picture; 04: predicted picture starting at a 16-bit row offset. All begin with a 16-bit additional delay, followed by the row offset for 04.
- Each picture's run byte has a 7-bit pixel count. Zero ends the picture. Low-bit-range nonzero codes carry that many literal indices. High-bit codes carry one repeated index for intra pictures, and no bytes for predicted pictures (skip). Runs may cross scan lines. The walk ends at the full pixel count or zero; a zero immediately after a full run is optional. Reject runs beyond the picture extent and incomplete runs. No index exists.
- 7C: initial audio, two reserved bytes and one Sound Blaster time constant, followed by a 16-bit sample count and that many unsigned 8-bit mono samples.
- 7D: subsequent audio, same count and samples without the initial three bytes.
- 14: end. Unknown blocks and truncated fields are invalid.

## Domain packet contract

Video codec tag VID followed by NUL; audio tag PCM unsigned 8-bit (WAVE PCM tag 1). Stream indices follow first occurrence of audio/video as in FFmpeg. Video time base is 185/sampleRate, using the rate in effect when the first picture appears (default 11111 Hz); audio rate is floor(1000000/(256-timeConstant)) or 11111. Timestamps start at zero per stream, advance by global plus individual delay for video and sample count for audio. Intra and audio packets are key frames.

A picture packet starts with the picture type, row offset if applicable and run bytes (not the container delay); an optional preceding 02 + 768 palette bytes is included as codec data, not a separate picture. Audio packets contain only PCM bytes; the original first-audio prefix is container-private data. This differs from FFmpeg's palette side-data representation but preserves its meaning. Picture decoding/encoding is tracked separately in #1201.

The packet-copy muxer writes the same block grammar, recomputes frame count, retains the global delay and reserved header field when supplied, derives individual delay from packet duration and writes the palette before its picture. A default header uses global delay zero and reserved field 14. It accepts only the native coded video and optional mono unsigned PCM, rejecting unrepresentable clocks, sizes and timestamp gaps. It does not encode arbitrary pictures. No subtitle, index, or descriptive metadata block is defined.

## Observable behaviour

- Given a version-2 header and an intra picture followed by a delta, when demuxed, then stream geometry, run bytes, key flags and accumulated duration are recovered.
- Given a palette and interleaved audio, when demuxed and remuxed, then the palette, PCM and timing survive packet copy.
- Given a complete picture before a truncated literal, when walking packets, then the complete picture is returned before an InvalidDataException.
- Given a foreign VID signature or version, when probed, then it is not claimed.
- Given a version-2 VID whose final header word is not 14 (FFmpeg documents it as always 14; Noctropolis and other Access VID movies share the tag and version), when probed, then it is not claimed; opening it explicitly still works, as FFmpeg ignores the word.
- Given a muxed intra picture and palette, when FFmpeg reads it, then the expanded RGB samples equal the constructed expected pixels.

Real game files, viewer playback and external verification are separate validation gates; do not claim them from synthetic round trips.
