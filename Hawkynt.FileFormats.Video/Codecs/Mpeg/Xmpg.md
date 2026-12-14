# Xing MPEG I-frame video (XMPG)

## Evidence and scope

[MultimediaWiki](https://wiki.multimedia.cx/index.php/XMPG) and the [historical AVI overview](https://www.jmcgowan.com/avicodecs.html) identify Xing editable MPEG as I-picture-only MPEG in AVI. Contrary to the original issue description, [FFmpeg's RIFF codec table](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/riff.c) explicitly maps XMPG to MPEG-1 video. That file is LGPL-2.1-or-later; only the factual tag mapping is used. The existing managed ISO/IEC 11172-2 engine supplies the coding implementation; no third-party implementation is copied.

The supported subset is start-code-delimited MPEG-1 intra pictures (8-bit 4:2:0). Xing's own files carry no sequence header in their packets: it is stored once in the AVI stream's `strd` chunk (the AVI specification's stream header data for the driver), which FFmpeg reads as the stream's extradata. The AVI reader hands `strd` over as the stream's `ContainerPrivateData` and the AVI writer writes it back, so the decoder can take the sequence header from there. The container's BITMAPINFOHEADER may state another size (320x240 in all four public films, which code 160x120); the sequence header decides. Matroska's VfW mapping preserves the tag but has no place for `strd`, so a film remuxed there keeps decodable only when its packets carry their own sequence headers, as this encoder's do. QuickTime reading can route the tag, but synthesizing a Xing-specific QuickTime sample entry is not supported.

## Behaviour

- Given XMPG or xmpg video, when a packet contains a complete MPEG-1 I-picture with a sequence header, a previously established one, or one in the stream's `strd` data, then decode one RGB24 image immediately. An empty packet repeats the last decoded picture, if any; an empty first packet produces no image.
- Given a packet with no picture, more than one picture, a truncated picture header, or a non-I picture, reject it by name. MPEG-2 extensions are outside this subset. The underlying MPEG decoder checks slice completeness.
- Given valid MPEG-1 dimensions and frame rate, when encoding a frame, emit one MPEG-1 sequence header, one I-picture and a sequence end. Every packet is independently decodable, with no reorder delay; preserve the supplied timestamp. Input undergoes MPEG-1's lossy quantization and 4:2:0 conversion. Unknown tags are not claimed.
- Given an AVI or Matroska VfW stream, when muxed and demuxed, preserve XMPG and the packet payload.

## Verification

FFmpeg n9.1 is the oracle. All pictures of the four public films from [samples.ffmpeg.org](https://samples.ffmpeg.org/V-codecs/xmpg/) (ap11demo.avi 917, cha_demo.avi 650, ridedemo.avi 381, v2demo.avi 298) agree with FFmpeg's decode, compared after FFmpeg's YCbCr planes go through this package's MPEG-1 colour conversion: 59.65 to 60.84 dB PSNR per film and no sample more than 4 away, the spread MPEG-1's decoder-chosen inverse-transform rounding allows; the opt-in `XmpgRealSampleOracleTests` does this when `XMPG_SAMPLES` names their directory. FFmpeg decodes what the encoder writes (the generic encoder claim test). The original Xing VfW/QuickTime decoder has not been run, so its acceptance of the encoder's packets, which repeat the sequence header in every packet instead of using `strd`, is not established.
