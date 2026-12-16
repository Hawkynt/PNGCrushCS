# Feeble Files / ScummVM DXA codec

Sources: [FFmpeg decoder](https://ffmpeg.org/doxygen/trunk/libavcodec_2dxa_8c_source.html)
(Konstantin Shishkov, 2007, LGPL-2.1-or-later, sourcing rung 1),
[DXA format notes](https://wiki.multimedia.cx/index.php/DXA), and
[FFmpeg demuxer](https://svn.ffmpeg.org/doxygen/trunk/libavformat_2dxa_8c_source.html).
ScummVM's GPL decoder ([video/dxa_decoder.cpp](https://github.com/scummvm/scummvm/blob/master/video/dxa_decoder.cpp)) is consulted only for its public method-12 packet behaviour, not copied. Container timing, audio and vertical scaling flags belong to #1249, not the codec.

## Packet contract

The video stream has positive dimensions divisible by four (the reference decoder
refuses other sizes), at most 2048 per axis (native probe limit), and 8-bit indices.
The registry names the codec DEXA (also dxa, padded to four characters, or textual dxa).
A packet consists of an optional CMAP tag and 768 RGB bytes followed by a NULL tag
or FRAM tag, method byte, unsigned big-endian payload length and payload.
NULL or an empty packet repeats the indices; a first NULL yields zero indices.
Palette updates affect even repeated frames. Output is Indexed8 with 256 RGB entries;
the initial palette is black. Returned pictures own their buffers.

Method 2 is a zlib-compressed full index plane. Methods 3 and 5 inflate a plane
and XOR it with the preceding indices. Method 4 is undocumented by the wiki and
the reference decoder does not actually load its payload; methods 4, 6, 7 and
other undocumented methods are refused by name rather than inventing semantics.
ScummVM method 12 instead interleaves each block opcode with its own mask, literals or motion operand in raster order; the documented method-12 opcode set is 0–5 and 10–15. FFmpeg interprets both 12 and 13 as partitioned data, so method 12 accepts either layout: a partitioned stream whose sections account for every byte, otherwise the inline stream, which must also be consumed exactly. Method 13 inflates separate block opcode, literal, motion and mask streams:
three big-endian 32-bit sizes (literal, motion, mask), then one opcode per 4x4
block in row order, then the three streams. The reference derives mask extent
from the actual payload; this decoder requires the three sections and the opcodes to account for every
inflated byte. Opcodes 0/5 copy the prior block, 1 changes pixels
selected MSB-first by a 16-bit mask, 2 fills, 3 supplies 16 literals, 4 copies
from a signed-magnitude nibble vector (horizontal high nibble).
Opcodes 10–15 expand one mask byte with high-nibble shifts 0,8,8,8,4,4
and low-nibble shifts 0,0,8,4,0,4. Opcode 8 divides a block into four 2x2
quadrants with two-bit skip/fill/motion/raw selectors, MSB first. Opcodes
32/33/34 select among 2/3/4 literal colours with a big-endian 16/32-bit mask
consumed LSB first. References always read the previous frame, never the current
partially written picture. Invalid sizes, missing references, invalid indices,
truncation, unknown opcodes and out-of-frame motion are rejected without changing
the reference. Inflate is bounded by the picture size.

## Writer

Write independently decodable method 2 with a complete CMAP on the first frame
and periodically thereafter; choose method 3 when smaller, or NULL when indices
are unchanged. Emit palette changes even for NULL. Preserve opaque Indexed8 input exactly. For any other opaque input use the shared ColorQuantizer, exact for up to 256 distinct colours and explicitly lossy above that limit. Refuse alpha. The codec is lossless relative to the selected palette and indices. Timestamps are frame ticks: the described stream's time base is the frame interval, as the DXA writer requires. No delayed packets.

## Observable behaviour

- Given a CMAP and a compressed index plane, when decoded, then indices and RGB
  entries match the supplied bytes.
- Given a reference plane and a delta or repeat packet, when decoded, then the
  correct previous indices are used and palette changes are independent of them.
- Given a block stream, when decoded, then every supported block opcode produces
  the specified indices, including 2x2 quadrants and colour patterns.
- Given a malformed or unsupported packet, when decoded, then an explicit
  exception is raised and the previous picture is still available.
- Given representable frames, when encoded and decoded (including from a fresh
  decoder at a key frame), then displayed RGB values match exactly. Given RGB input above 256 colours, the result must match the shared quantizer's palette and indices.
- Given native DXA framing, when FFmpeg reads encoded packets, then RGB24 output
  must match the input. Exercise both a constructed header (codec isolation) and
  the registered native muxer when it is available. Given the native container,
  Viewer conversion, saving and stepping a DXA film must preserve representable
  RGB pictures through a lossless AVI round trip. Real samples and external
  execution remain validation requirements, not claimed measurements.
