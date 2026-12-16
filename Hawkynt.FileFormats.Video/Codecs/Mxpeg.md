# Mobotix MxPEG video packets

Sources: [Mobotix SDK](https://developer.mobotix.com/help/zips/paks/doc/zips/paks/docs/zips/paks/paks/paks/README), [FFmpeg MxPEG decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/mxpegdec.c) (copyright 2011 Anatoly Nenashev, LGPL-2.1-or-later), [FATE sample](https://fate-suite.ffmpeg.org/mxpeg/m1.mxg). FFmpeg reads MXM in COM (FF FE), **not** APP13 as the issue summary suggests.

A packet contains JPEG markers and one interleaved eight-bit baseline YCbCr 4:2:0 scan. SOF0 defines the dimensions; a delta may omit SOF0 and reuse the prior frame header. DQT/DHT can be inherited. MXM begins with three ASCII bytes, then one reserved byte, little-endian tile columns and rows (16x16 luma), four further header bytes and ceil(columns*rows/8) mask bytes. Bits are MSB first, tiles in raster order. A set bit consumes six JPEG blocks (four Y, Cb, Cr); a clear bit consumes no entropy and retains the previous spatial samples. DC predictors start at zero per scan, advance only for coded blocks. A full scan without MXM replaces the reference. Partial scans without a complete reference do not produce a displayable frame until all visible tiles have arrived. An initial partial scan without SOF is dropped. A new complete picture can change dimensions. Padding tiles are cropped to the visible dimensions. Output is tightly packed full-range YUV420P8 with ceiling-rounded chroma dimensions.

## Observable behaviour

- Given a complete baseline picture, when decoded, then its visible samples match the managed JPEG reconstruction, without RGB conversion.
- Given a previous picture and a sparse MXM scan, when decoded, then only selected tiles change.
- Given no reference, when a delta arrives without SOF, then no frame is returned.
- Given a malformed mask, unsupported sampling/precision, or truncated marker, when decoded, then refuse the packet without changing the displayed reference.
- Given RGB input, when encoded, then the first packet is a complete baseline JPEG and subsequent compatible pictures can omit unchanged tiles. Output is lossy; RGB comparison permits JPEG quantisation and chroma subsampling.
- Given an empty packet after a reference, when decoded, then repeat the reference.

APP13 carries audio, while COM MXF carries video timestamps in FFmpeg's MXG demuxer. Audio and timing comments belong to the separate MXG container issue #1465; packet codec does not synthesize audio. Oracle verification requires FFmpeg and the FATE sample. A local four-character identity MXPG and the string mxpeg identify the codec in the registry; no external AVI or MOV tag is established. APP13 MXM is accepted as an alias on read only. The codec does not claim support for progressive, arithmetic, interlaced or non-4:2:0 JPEG.
