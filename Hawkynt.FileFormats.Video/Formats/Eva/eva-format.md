# EVA animation (Tetsushi Yamamoto)

This specification covers HP 100LX and 200LX EVA3, EVA4 and EVA5. EVA3 stores raw 2-bit pictures, EVA4 compresses the same packed pictures and EVA5 adds unsigned PCM. The original converters identify the native 96 × 92 profile. The main sources are Yamamoto's 1996 format document and converter sources, and Ryoko Ichiro's A2E DOS converter. The archived source has no compatible reuse licence identified and was used as a rung-2 reference. [Yamamoto format and source archive](https://casio.ledudu.com/HPLX/eva5fmt.zip) [A2E converter archive](https://casio.ledudu.com/HPLX/a2e02a3.zip).

## File layout

Write the four-byte version tag, comment bytes and a literal `0x1A` terminator. All multibyte values are little-endian. Store the header below immediately after that terminator. Carry the original comment bytes without character-set conversion. The canonical native converters emit an empty comment. A fresh comment may contain arbitrary bytes other than the terminator.

| Field in disk order | EVA3 and EVA4 | EVA5 |
| --- | --- | --- |
| Frame count | u16 | u16 |
| Width, height | implicit 96, 92 | two u16, native profile 96, 92 |
| Bits per pixel | implicit 2 | u8, native profile 2 |
| Timing or aspect byte | u8 frames per second | u8 aspect parameter, native `0x18` |
| Audio sample depth selector | absent | u8, 0 for 8-bit and 1 for 4-bit |
| Audio sample rate in Hz | absent | u16 |
| Audio bytes per frame | absent | u16 |
| Reserved | u8 | u8 |

EVA3 stores 2208 bytes per frame, with 24 bytes per row. EVA4 prefixes each compressed frame with u16 byte count. EVA5 puts one fixed-length audio block before that u16 and the compressed picture. There are no alignment pads, trailer fields or index chunks in the verified layout. The reserved byte is zero in fresh reference files. Preserve it in native copies.

In EVA5 the aspect byte represents `0x18 / 16 = 1.5` in the reference profile. Derive time per picture as `samplesPerByte * audioBlockBytes / audioSampleRate` seconds, using two samples per byte for 4-bit and one for 8-bit. Preserve that rational time base. The tested authoring tools fill positive rate and block size. A2E on the tested AVI without an audio stream wrote an incomplete file and reported an audio-chunk error. A valid EVA5 profile with zero rate or block size remains unverified. Use the existing EVA3 or EVA4 video-only layouts for fresh silent files when those provide the needed video profile. Yamamoto's player document specifies a 16 KiB PCM FIFO and recommends at least two pictures per second.

## Packed picture authoring

Use a top-down raster. Pack each horizontal group of four grayscale indices from most significant pair to least significant. A2E mapped input levels `255,170,85,0` to indices `3,2,1,0` in that order. The tested source rows are byte aligned. Begin an independent frame by emitting everything needed to fill its packed pixel buffer. Reset the command cursor to byte zero for each frame and retain the previous packed buffer. Skipped regions keep their prior values. All repeat counts are in packed bytes.

| Control bits in file order | Operation |
| --- | --- |
| `00aaabbb` | Skip a bytes, then read and copy b literal bytes. |
| `01aaaaaa` | Skip a bytes. |
| `10bbbbbb` | Read and copy b literal bytes. |
| `11aaaccc` | Skip a bytes, then repeat the packed byte immediately before the current cursor c times. |

The last form has no following operand. A repeat after a skip sees the preserved value at the preceding position. A nonzero repeat with cursor zero is invalid. All counts are literal, including zero. Stop after the declared number of compressed bytes. The original expansion routine retains positions after the final command. Use a nonempty skip packet for a hold. Bound the cursor and read lengths against the declared frame size before applying a packet.

For a fresh writer, emit literals for changed packed bytes, skip matching spans and reuse the preceding byte when a repeat saves space. Split at the encoded command limits. Native EVACV may encode trailing skips explicitly. A compact writer can end a packet once all remaining bytes match the reference buffer. Preserve original packet boundaries and data in a packet-copy writer.

## PCM authoring

Use unsigned mono PCM. For 8-bit carry one sample per byte. For 4-bit pack the earlier of two samples in the high nibble and the later in the low nibble. A2E packed the 8-bit inputs `10 30 50 70 90 b0 d0 f0` into `13 57 9b df`; `-8` kept the eight source bytes in the original order. Midpoint silence is `0x80` for 8-bit and nibbles `8,8` for 4-bit.

Choose samples per picture from the required audio rate and playback period. For 4-bit choose an even sample count and write half as many bytes. Use that actual count to report playback timing. The original EVA4to5 source rounds `15600 / inputFps / 2` down to the integer block length. A2E instead produced 649 and 1299 byte blocks from a 12 fps AVI with an 83,333 μs frame period at 15600 Hz. Match the desired duration from the resulting rational values. For byte-exact remux keep each existing audio block and the declared rate, length and selector.

The A2E converter exposes ordered and error-diffusion dither, tone curves, frame range and decimation, 4-bit amplitude adjustment and sampling-rate reduction. Those are source conversion choices. The EVA header carries the resulting geometry, aspect and PCM parameters, and the payload carries their resulting samples. A DOS run with `-8 -A1 -v2` wrote rate 7800 and a 1298-byte PCM block. This provides a concrete reduced-rate specimen.

## Independent fixtures

Yamamoto's EVACV 2.01 and EVA4to5 sources were built for local reference execution. The original expansion routine checked their packed picture output and three independently authored files. Source adaptation was limited to the DOS text terminator, host includes and a command-line wrapper.

Use three 96 × 92 packed pictures with comment ASCII `fixture`. Picture one is 2208 copies of `1b`. In picture two overwrite packed positions 9 through 19 with `5a`. In picture three extend that range through position 26. Write these compressed bodies in order.

- `01 1b`, then 315 bytes `c7`, then `c2`
- `49 01 5a c7 c3`
- `54 c7`

The last packet skips 20 bytes and repeats the preserved `5a` at position 19. Its final `c7` is the whole instruction. The original expansion routine reproduced all packed frames, with concatenated SHA-256 `cc513aca4e00ba395fa8c039bd4a6dbbe8ed07a6904a7a7de81f0bd984594e27`. Use 12 fps in EVA4. Use 15600 Hz and either 1300 bytes of `80` or 650 bytes of `88` per frame in EVA5.

| Fixture | Bytes | SHA-256 |
| --- | ---: | --- |
| EVA4 | 347 | `8e8a026d970b8df9886946c20a3d471ce23772230ab5d31e9cd33fe4debb0adc` |
| EVA5 8-bit | 4257 | `e497d1fe692c7604531b76643032eae86a3d213bfba24614e6c0503f77c73025` |
| EVA5 4-bit | 2307 | `0b1946d935231bed8af5acac018c0d293ba592e6aa73cbfec0b59bc318f87ef3` |

For the historical EVACV run use EVA3 with the first two pictures above followed by a duplicate second picture. EVACV produced blocks 318, 40 and 36 bytes, an empty comment and SHA-256 `693f921efe19189194fb9cb0c20372f59d633d37cc3420bfc58ff8e857136f22`. Add 1950 input bytes of `88` via EVA4to5 to reproduce its SHA-256 `a2aaff97c6853444786ac450fd78710094f427f4636810a604abbef68700eba3`.

A2E 0.2A was run offline in DOSBox against an uncompressed 96 × 92 8-bit grayscale AVI with bottom-up storage and 8-bit PCM. The tested executable SHA-256 is `fae05b72bcc08a65a02ddea4915a1c7bbe05a4f6122607de383ab96d3d8505c6`. Its default and `-8` outputs decoded to the same packed pictures through Yamamoto's routine. The PCM nibble order and field values above come from those outputs.

## Implementation handoff

The current managed EVA5 reader interprets the aspect byte as a frame rate. The EVA4/5 picture decoder expects an extra byte after a repeat command. Both interpretations need to follow the verified layout before registering a writer. Given a fresh sparse-repeat fixture, the reader and writer should preserve the full prior buffer and consume exactly the command bytes. Given a 12 fps EVA5 with independent audio rate and length, the decoded timestamps should follow the PCM block duration. Original palmtop player checks for additional geometries, the undocumented no-audio EVA5 case and other aspect values remain open.
