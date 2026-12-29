# Imagination Pilots Matte Animation (Ipma / Ip20)

See [packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/Ipma.md). Daniel Marschall's reverse engineering and Apache-2.0 extractor establish raw GIF LZW, fixed palettes and both matte modes. Encoder reuses repository GIF LZW; bounded decoder independently implements packet semantics. Synthetic vectors only; original drivers and four published sample AVIs remain untested. No external oracle claim or performance measurement.
