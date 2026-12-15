# Auravision Aura 2 (AUR2)

## Frame contract

Sources: [FFmpeg aura.c](https://ffmpeg.org/doxygen/trunk/aura_8c_source.html) (LGPL-2.1-or-later), [MultimediaWiki](https://wiki.multimedia.cx/index.php/AUR2), [sample corpus](https://samples.ffmpeg.org/V-codecs/AUR2/). FFmpeg determines the U/V order (the wiki labels them oppositely).

A frame is independent, top-to-bottom, with eight-bit planar Y, U, V (4:2:2). Width must be positive and divisible by four; height must be positive. Packet length is exactly 48 + width * height bytes. The signed 16-entry delta table is carried at offsets 16–31 in each packet; the other two 16-byte fields do not affect reference decoding. No universal fixed table is required. Each row has width bytes, two per pixel pair. Byte zero's high and low nibbles seed U and Y respectively, shifted left four bits. Byte one's high nibble seeds V; its low nibble selects a delta for the second Y. Subsequent pairs use high nibbles for U then V deltas and low nibbles for successive Y deltas. All additions wrap modulo 256. Predictors restart on every row.

## Writer

Emit independent keyframes, using the legal packet-local table of signed multiples of 16 from 0 through 112 and -128 through -16 (nibble index times 16 modulo 256). Quantize native YUV samples to the nearest multiple of 16 in [0,240], ties upward. This yields a maximum absolute error of 15 per native sample (exact for multiples of 16). For other input formats use the existing planar conversion and chroma subsampling; the bound applies after conversion, not to RGB. Copy the table into all three header slots. AVI uses AUR2 and 16 decoded bits per pixel; Matroska VfW uses the same bitmap description where supported.

## Given / when / then

- Given a packet with distinct signed table entries and two rows, when decoded, then all three planes match the specified predictors, wrap and row resets.
- Given a new packet with another table, when decoded, then no previous frame or table is required.
- Given a non-multiple-of-four width or invalid geometry, when creating the codec, then refuse it by name.
- Given a nonempty packet of the wrong length, when decoding, then refuse it before allocating a picture. An empty packet produces no picture.
- Given native samples on the writer's quantization grid, when encoded and decoded (including through AVI and FFmpeg), then every sample is exact; arbitrary native samples differ by at most 15.
- Given a changed frame or a new decoder after seeking, when decoding an encoded keyframe, then it stands alone.

Corpus comparison and viewer playback require separate execution; no real-file measurements are implied by this contract.
