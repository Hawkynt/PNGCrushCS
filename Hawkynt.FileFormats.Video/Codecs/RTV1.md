# RivaTuner Video (RTV1)

Derived from [FFmpeg's RTV1 decoder](https://ffmpeg.org/doxygen/trunk/rtv1_8c_source.html) and its texture DSP; no vendor bitstream specification or public recording corpus is known.

Each independent picture starts with ASCII DXT1, a 32-bit flag word, width and height (all integers little endian). FFmpeg requires at least 22 packet bytes. Blocks visit columns left to right, then rows bottom to top in a picture rounded up to multiples of four. Each block's four scanlines likewise run bottom to top. The displayed picture is the top-left rectangle of that padded image.

Read two unsigned 16-bit words a and b per block, in this priority order:

* If a equals b and flags is nonzero, the block is solid with all selectors zero.
* If a = 1 and b = 65535, read 48 bytes of BGR triples in block scan order; the unused fourth byte is zero.
* If a = 0 and b is nonzero, repeat the last stored BC1 block b times, including this position, across row boundaries if needed. The stored block initially contains eight zero bytes; raw tiles do not replace it.
* Otherwise read four bytes of BC1 selectors. FFmpeg substitutes zero selectors if fewer than four bytes remain. The implementation rejects a truncated selector word instead of concealing it.

The texture DSP writes its RGB byte sequence into a BGR0 picture, so the high five endpoint bits represent displayed blue and the low five displayed red. The three-color fourth selector is opaque black in FFmpeg. The unused byte is 255 for BC1 and zero for raw tiles; the public image uses Bgr24 to discard that non-color byte. An oracle comparison must ignore only the unused byte.

The writer accepts eight-bit RGB-family input convertible to Bgr24; alpha is discarded. It emits independent key frames using the existing Hap BC1 compressor with exchanged red/blue interpretation and edge replication, solid shorthand, runs, and raw tiles when BC1 collides with reserved words or exceeds a maximum per-channel error of 16. Pad short packets to 22 bytes. Positive dimensions are required; cap decoded output at 256 MiB. Empty packets are not pictures. Malformed headers, incomplete commands and runs exceeding the frame are rejected. Trailing padding is ignored. No temporal references or additional metadata are defined by the reference.

## Observable behavior

* Given asymmetric coded rows and odd dimensions, when decoded, then only the top-left displayed rectangle is returned in top-down order.
* Given normal, solid, raw and repeated blocks, when decoded, then their colors match FFmpeg's BGR channels, including black selector 3.
* Given a truncated command or invalid geometry, when decoded, then a format error is raised without out-of-bounds access.
* Given a supported picture, when encoded and decoded (including through AVI), then every channel differs by at most 16 and each packet can be decoded independently.
* Given an AVI containing generated RTV1 frames, when FFmpeg reads it, then visible BGR bytes agree exactly with this decoder.
