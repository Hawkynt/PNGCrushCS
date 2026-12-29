# AMV video (#1418)

- Fixed SP5X Q60 tables, Annex K Huffman codes and bottom-up 4:2:0 scans; see [packet specification](../Codecs/Amv.md).
- The AVI `AMVF` alias permits an independent FFmpeg writer comparison. The constructed grayscale-bar oracle requires at least 40 dB PSNR; it has not yet been executed.
- Native AMV container integration depends on #1417; FATE and player samples have not been compared. Decoder preserves native full-range YUV420P8 planes. A generated FFmpeg AMVF AVI corpus comparison allows at most four sample levels of IDCT rounding difference; this test is not yet executed. The shared JPEG reader may conceal malformed entropy after valid packet framing.
