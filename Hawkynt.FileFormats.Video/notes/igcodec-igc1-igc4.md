# IgCodec (IGC1–IGC4)

Derived from the vendor driver `igcodec.dll` 1.00: static analysis of its `DriverProc`, then
black-box encoding and decoding of synthetic 16x8 and 320x240 pictures under Wine. Rung 1 for the
FastLZ stage (FastLZ 0.1.0, MIT, converted); the zlib stage is the runtime's. `IgCodecVendorVectors`
holds the captured driver packets and SHA-256 hashes of its decoded RGB32, RGB24, UYVY and YUY2
output. The decoder reproduces every captured output, including zlib packets the driver cut short;
the encoder reproduces the driver's records for RGB32 in all four variants, RGB24 and UYVY, and its
FastLZ packets byte for byte. See the
[specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/IgCodec/SPEC.md).
