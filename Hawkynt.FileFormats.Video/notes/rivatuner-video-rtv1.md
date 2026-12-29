# RivaTuner Video (RTV1)

- Rung 1: FFmpeg's LGPL-2.1-or-later `rtv1.c` (Paul B Mahol, 2023) and MIT texture DSP, reusing this package's Hap BC1 compressor and palette.
- [Packet specification](https://github.com/Hawkynt/PNGCrushCS/blob/main/Hawkynt.FileFormats.Video/Codecs/RTV1.md): bottom-up padded raster, solid, repeat, raw and BC1 commands; a 16-channel-value maximum error for the writer, raw fallback where required.
- Synthetic fixtures cover odd dimensions, reserved commands, punch-through, malformed data and writer output. `Rtv1VideoTests` compares AVI output with FFmpeg's native BGR0, ignoring the unused byte. The independent comparison is pending CI; no original recording has been measured.
