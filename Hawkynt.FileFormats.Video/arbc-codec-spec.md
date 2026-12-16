# Gryphon Software ARBC

Derived from [FFmpeg arbc.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/arbc.c) (Paul B Mahol, 2019, LGPL-2.1-or-later; source blob 537af4d455fbf74e805ad84564cac6c0c89d3751). No vendor bitstream specification was located. [Corpus](https://samples.ffmpeg.org/V-codecs/ARBC/) contains ED.AVI, LOBBY1.AVI, LOBBY2.avi, LOBBY3.avi, LOBBY4.avi, MAPWsND.avi and PUMBAK24.avi.

## Packet contract

AVI FourCC ARBC (case-insensitive), RGB24, positive dimensions. Integers are little endian.

* Eight opaque header bytes, followed by a 16-bit segment count. Zero segments yield no new picture (the previous reference remains); an empty container packet likewise yields no new picture.
* Each segment begins with R, ignored byte, G, ignored byte, B, ignored byte, then a resolution bit mask. Bits 4 through 0 select square tile sizes 1024, 256, 64, 16, 4 respectively, processed in that order. Higher bits are ignored by the reference reader.
* For each selected size: a 16-bit tile count, then that many records of byte Y, byte X, and a 16-bit coverage mask. Coordinates count whole tiles from the bottom-left. Mask bit 15 selects the bottom-left subcell; bits proceed left to right, then upward. Each subcell measures tile size / 4 on each axis. Clip fills to the image; later fills overwrite earlier ones.
* Pixels not written retain the previous picture, initially black. Output is packed RGB, top row first. Packet key flags do not change prediction; a true key frame covers every pixel. Fresh decoder instances can read complete key frames independently.
* Truncated headers, counts or records and tile counts above the reference's (width / size + 1) * (height / size + 1) bound are rejected without changing the prior reference. Trailing bytes are ignored. Geometry is bounded to 64 million pixels for allocation safety.

## Writer

Write independent key frames using the size-4 mode: collect the exact RGB colours of each tile and emit one mask per colour and tile, grouping records by colour. Header bytes and ignored colour bytes are zero. No colour quantization, alpha is not encoded. Reject dimensions above 1024 in either direction (byte coordinates cannot address individual pixels beyond this), and more than 65535 colour segments after splitting tile counts into 16-bit chunks. These are limits of the simple writer, not of the reader or every possible ARBC encoding.

## Observable behavior

* Given a colour record of any supported resolution, when decoded, then exactly its selected subcells are painted in bottom-up order and clipped at the borders.
* Given a previous picture, when a delta paints only a subset, then all other pixels are unchanged; malformed packets do not alter the reference.
* Given a representable RGB picture, when written and decoded in a fresh decoder, then every RGB sample matches, including odd dimensions. FFmpeg must also read AVI-wrapped output sample for sample.
* Given unsupported writer geometry or excessive colours, refuse rather than lose information.
* Given zero segments or an empty packet, no new picture is emitted.

The original driver and corpus have not been executed; no claim of sample parity or vendor acceptance is made until measured.
