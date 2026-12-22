# AMV video codec (#1418)

## Packet contract

AMV is an intra-only, lossy 8-bit baseline JPEG scan with 4:2:0 sampling (Y 2x2, Cb/Cr 1x1), standard Annex K Huffman tables and the fixed SP5X index 5 quantisation pair (Q60). Packets contain FF D8, a single byte-stuffed JPEG entropy scan, and FF D9; no DQT, DHT, SOF or SOS is transmitted. The container supplies width and height. Pictures are stored bottom-up. No per-packet quality, progressive, restart, alpha or higher-depth syntax exists in the evidenced profile. Do not invent a quality selector: another implicit matrix cannot be distinguished on the wire.

The encoder uses the same fixed tables, without Huffman optimisation, flips the input and removes the ordinary JPEG headers; it uses the managed JPEG encoder. The decoder entropy-decodes the scan with those implicit tables and reconstructs it the way FFmpeg's MJPEG decoder does (dequantised DC predictor starting at 1024, sixteen-bit coefficients, FFmpeg's integer `simple_idct`; `BaselineYuvScan`), then flips the picture and returns its full-range, native 4:2:0 planes. Like FFmpeg, it treats everything between the packet's first and last two bytes as the scan. A zero-length packet produces no new picture; each nonempty packet is independently seekable. Reject bad geometry, incomplete markers and non-stuffed FF bytes inside the scan. Bound geometry to 4096 x 4096 as a defensive implementation limit; ordinary portable-player sizes and partial MCUs are supported. Non-multiple-of-16 heights are accepted by software but not guaranteed on physical players.

The codec's internal tag is AMV followed by a space, case-insensitive, or textual codec id amv. AVI uses AMVF (FFmpeg libavformat/riff.c). The encoder is registered under AMVF, the tag FFmpeg reads, and keeps `AMV ` when that is requested (the native AMV container's video stream). The RIFF AMV container and IMA AMV audio are separate contracts (#1417); MTV files containing raw RGB565 are not this codec.

## Behaviour

- Given a valid independently coded packet and stream dimensions, when decoded, then the picture has those dimensions and top-down orientation.
- Given an asymmetric RGB/gray picture, when encoded, then the packet has SOI/EOI but no JPEG headers, is a key frame and retains the timestamp; decoding restores orientation within lossy tolerance.
- Given partial MCUs or a fresh decoder, when a valid packet is decoded, then it needs no previous frame.
- Given a malformed packet, when decoded, then it fails when marker framing or minimum entropy size is invalid, or when the entropy data is damaged or runs out before the last MCU; nothing is concealed.
- Given an empty packet, when decoded, then no new picture is emitted.

## Sources and validation

- [FFmpeg sp5xdec.c](https://ffmpeg.org/doxygen/trunk/sp5xdec_8c_source.html), [sp5x.h](https://ffmpeg.org/doxygen/trunk/sp5x_8h_source.html), [mjpegenc.c](https://ffmpeg.org/doxygen/trunk/mjpegenc_8c_source.html): LGPL-2.1-or-later, rung 1; fixed numeric tables and packet framing.
- [MultimediaWiki AMV](https://wiki.multimedia.cx/index.php/AMV).
- Hand-coded Annex K DC/EOB packets exercise the fixed quantiser, orientation, repeated/empty packets and geometry from 1x1 to 1920x1080 independently of the managed writer.
- A captured independent decoder vector is embedded in `AmvVideoTests.CapturedFFmpegAmvPacketMatchesReferencePlanes` (118-byte AMV packet, 384 native Y/Cb/Cr samples, matched exactly). Generated with FFmpeg 7.1.5 using the following commands; no managed codec participates in reference generation:

  ```sh
  ffmpeg -f lavfi -i testsrc2=size=16x16:rate=15 -frames:v 1 -c:v amv -threads:v 1 -vtag AMVF -f avi oracle.avi
  ffmpeg -i oracle.avi -map 0:v:0 -c copy -f data packet.bin
  ffmpeg -i oracle.avi -frames:v 1 -pix_fmt yuvj420p -f rawvideo picture.bin
  ```

- Real corpus (opt-in `AMV_SAMPLE_DIR`, `AmvVideoTests.EveryPictureOfTheRealAmvCorpusMatchesFFmpeg`): all 28 AMV films at [samples.ffmpeg.org/amv](https://samples.ffmpeg.org/amv/) (96x64, 128x96, 128x128 and 160x120), read through the native AMV container, decode to FFmpeg n9.1's `yuvj420p` planes exactly: 61152 of 61152 pictures. `AMV_FATE_SAMPLE` with `EncoderOracleTests.AmvFatePenguinJokeMatchesFFmpeg` checks the FATE copy of the Penguin Joke film through an FFmpeg AVI remux.
- Writer: FFmpeg decodes the encoder's AMVF AVI output (`EncoderOracleTests.AmvAviWriterPreservesOrientationAndQuality`, at least 40 dB against the source, and the generic encoder-oracle claim). Physical-player compatibility is not tested.
