# Third-party codec provenance

This package contains managed ports/adaptations of permissively licensed reference-code algorithms. The resulting C# code is maintained in this repository; no native codec library is loaded at runtime.

## AV1 codec

`Formats/Avif/Codec` is a managed AV1 decoder and lossless still-picture encoder derived from two permissively licensed reference implementations.

**libaom** (BSD 2-Clause, Alliance for Open Media), pinned at tag `v3.15.0`, is the source of everything the AV1 specification leaves as a table and of the algorithms whose structure libaom fixes:

- Every constant table under `Formats/Avif/Codec/Tables` is transcribed from libaom's own source, value for value. `Av1DefaultCdfTables` and `Av1CoefficientCdfTables` come from `av1/common/entropymode.c` and `av1/common/token_cdfs.h`; `Av1ScanTables` from `av1/common/scan.c`; `Av1QuantizerTables` and `Av1QuantizerMatrixTables` from `av1/common/quant_common.c`; `Av1CoefficientContextTables` from `av1/common/txb_common.c`; `Av1IntraTables` from `av1/common/reconintra.{c,h}`, `aom_dsp/intrapred_common.h` and `av1/common/blockd.h`; `Av1StructureTables` from `av1/common/common_data.{c,h}` and `av1/common/blockd.{c,h}`; `Av1PostFilterTables` from `av1/common/cdef_block.c` and `av1/common/restoration.c`; `Av1InterCdfTables` from `av1/common/entropymode.c` and `av1/common/entropymv.c`; `Av1InterTables` from the AV1 specification, whose filter, warp, division, wedge, overlap and Gaussian tables are the same numbers as libaom's. A re-derived probability table is simply a wrong one, so these are copies rather than reconstructions.
- `Av1InverseTransform.cs` ports `av1_inv_txfm2d_add_c`, the `av1_idct*`/`av1_iadst*`/`av1_iidentity*` butterflies and `av1_highbd_iwht4x4_16_add_c`, with their cosine, shift and range tables.
- `Av1ForwardTransform.cs` ports `av1_fwht4x4_c`.
- `Av1IntraPrediction.cs` ports `build_intra_predictors` and the directional, smooth, Paeth, recursive-filter and chroma-from-luma predictors from `av1/common/reconintra.c`, `aom_dsp/intrapred.c` and `av1/common/cfl.c`.
- `Av1Deblocking.cs`, `Av1CdefFilter.cs` and `Av1LoopRestoration.cs` port the in-loop filters from `av1/common/av1_loopfilter.c`, `aom_dsp/loopfilter.c`, `av1/common/cdef{,_block}.c` and `av1/common/restoration.c`.
- The syntax and context rules in `Av1TileDecoder*.cs` follow `av1/decoder/decodetxb.c`, `av1/decoder/decodemv.c` and `av1/common/txb_common.h` alongside the specification's own section numbering; where libaom and the specification disagree the specification wins and the disagreement carries a comment.

**rav1e** (BSD 2-Clause) is the source of `Formats/Avif/Codec/Av1RangeEncoder.cs`: the storage and carry-propagation logic of the arithmetic writer follow rav1e's `src/ec.rs`.

Verbatim copies of the two files rav1e distributes with that code are kept beside it, in `Formats/Avif/Codec/RAV1E_LICENSE` and `Formats/Avif/Codec/RAV1E_PATENTS`. The second is not optional boilerplate: AV1 is patent-encumbered, and the Alliance for Open Media Patent License 1.0 is the grant under which an implementation may be distributed at all, so it travels with the code rather than being summarised here. libaom is distributed under the same pair of licences.

### libaom license (BSD 2-Clause)

Copyright (c) 2016, Alliance for Open Media. All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Source: https://aomedia.googlesource.com/aom/ (tag `v3.15.0`)

### rav1e license (BSD 2-Clause)

Copyright (c) 2017-2023, the rav1e contributors
All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
* Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Source: https://github.com/xiph/rav1e

### Alliance for Open Media Patent License 1.0

Reproduced verbatim in `Formats/Avif/Codec/RAV1E_PATENTS`.

## JPEG XL fast-lossless encoder

`Formats/JpegXl/Codec/JxlFastLosslessEncoder.cs` is a managed adaptation of the JPEG XL project's fast-lossless modular encoder (`lib/jxl/enc_fast_lossless.cc`), cross-checked against the Rust `zune-jpegxl` adaptation.

The reader's modular stream structure (`Formats/JpegXl/Codec/JxlModularSpecDecoder.cs`: which channels a stream codes, when it ends at its header, how its arithmetic decoder is set up) follows libjxl's `lib/jxl/modular/encoding/encoding.cc`, and its edge-preserving filter (`Formats/JpegXl/Codec/JxlEdgePreservingFilter.cs`) follows `lib/jxl/render_pipeline/stage_epf.cc` and `lib/jxl/epf.cc`.

### libjxl license (BSD 3-Clause)

Copyright (c) the JPEG XL Project Authors.
All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Source: https://github.com/libjxl/libjxl

### zune-jpegxl license used for cross-checking (MIT option)

MIT License

Copyright (c) zune-image developers

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

Source: https://github.com/etemesi254/zune-image/tree/dev/crates/zune-jpegxl

## BPG decoding (libbpg)

`Formats/Bpg/Codec/BpgStreamDecoder.cs` (the sequence parameter set a BPG header stands for, the alpha stream split, frame durations) and `Formats/Bpg/Codec/BpgColourOutput.cs` (chroma interpolation filters, colour conversion, alpha division) are converted from Fabrice Bellard's libbpg 0.9.8, `libbpg.c`.

### libbpg license (MIT)

Copyright (c) 2014 Fabrice Bellard

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

Source: https://bellard.org/bpg/

## JPEG XR decoder (jxrlib)

`Formats/JpegXr/JxrLib` is a managed conversion of the decoder in Microsoft's jxrlib (`image/sys`, `image/decode`, and the container and copy logic of `jxrgluelib/JXRGlueJxr.c`); the files it was converted from are listed in `Formats/JpegXr/JxrLib/THIRD-PARTY-NOTICE.JxrLib.txt` together with the licence.

### jxrlib license (BSD 2-Clause)

Copyright © Microsoft Corp.
All rights reserved.

Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

Source: https://github.com/4creators/jxrlib

## JPEG XR reference-code port

`Formats/JpegXr/Reference` vendors the pure-managed JPEG XR codec core from `SharpAstro/Codecs`, `src/SharpAstro.Jxr`, pinned at commit `7cad99deda0e6c68f68e1c9c64d442c5b85d48a2`. SharpAstro describes that code as a faithful managed port of Microsoft's JXRLib reference implementation and validates it against JXRLib/Windows WIC. Hawkynt imports the T.832 codec core only; its T.833 container and `RawImage` adapters remain local code.

The pinned SharpAstro source is dedicated to the public domain under the Unlicense. A verbatim copy of that license and a pinned-source attribution note are kept beside the vendored files in `Formats/JpegXr/Reference/UNLICENSE` and `Formats/JpegXr/Reference/UPSTREAM.md`.

### SharpAstro.Jxr license (Unlicense / public domain dedication)

This is free and unencumbered software released into the public domain.

Anyone is free to copy, modify, publish, use, compile, sell, or distribute this software, either in source code form or as a compiled binary, for any purpose, commercial or non-commercial, and by any means.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

Sources:
- https://github.com/SharpAstro/Codecs
- https://github.com/4creators/jxrlib

## DjVu ZP arithmetic coder

`Formats/DjVu/Codec/ZpDecoder.cs` and `ZpEncoder.cs` are managed adaptations of the MIT-licensed clean-room `djvu-zp` crate from `matyushkin/djvu-rs`, pinned at commit `ae9b8434c077f6ecd65cec93f5ce8e167ddefa96`. The format-defined probability/state tables are interoperability constants from the public DjVu v3 material. DjVuLibre is used only as a behavioral oracle, not as an implementation source.

The pinned MIT license is reproduced verbatim in `Formats/DjVu/Codec/DJVU_RS_LICENSE`; implementation and specification provenance is recorded in `Formats/DjVu/Codec/UPSTREAM.md`.

Source: https://github.com/matyushkin/djvu-rs/tree/ae9b8434c077f6ecd65cec93f5ce8e167ddefa96/crates/djvu-zp

## PDF renderer

The PDF page renderer under `Formats/Pdf` is written from ISO 32000 except for these parts, converted from or containing third-party material. The full notices and licence texts sit beside the code:

- `Formats/Pdf/Fonts/` — the CFF, Type 1 and TrueType font program parsers are converted from **pdf.js** (Apache License 2.0, Copyright 2012 Mozilla Foundation): `cff_parser.js`, `type1_parser.js`, `font_renderer.js`, `charsets.js`. See `Formats/Pdf/Fonts/THIRD-PARTY-NOTICE.pdfjs.txt`.
- `Formats/Pdf/Filters/` — the CCITT fax decoder is converted from pdf.js `ccitt.js`, itself a port of xpdf's CCITTFaxStream that Glyph & Cog, LLC relicensed under Apache 2.0 for pdf.js; the JBIG2 decoder from pdf.js `jbig2.js` and `arithmetic_decoder.js` (Apache License 2.0). See `Formats/Pdf/Filters/THIRD-PARTY-NOTICE.pdfjs.txt`.
- `Formats/Pdf/Fonts/Data/` — encoding tables and standard-14 widths from pdf.js (Apache License 2.0), the **Adobe Glyph List** (BSD 3-Clause, Adobe), the Adobe Core 14 AFM metrics (redistributable under their own terms), all reproduced in `Formats/Pdf/Fonts/Data/THIRD-PARTY-NOTICE.txt`; and the unmodified **Liberation** Sans, Serif and Mono 2.1.5 fonts (SIL Open Font License 1.1, Red Hat), bundled as substitutes for non-embedded standard fonts, with the licence in `Formats/Pdf/Fonts/Data/Substitutes/OFL-Liberation.txt` and `THIRD-PARTY-NOTICE.Liberation.txt`.
- `Formats/Pdf/Rendering/Icc/` — the ICC profile evaluation (tag parsing, matrix/TRC and LUT pipelines, black-point compensation) is converted from **Little CMS** 2 (MIT, Marti Maria Saguer), the colour engine poppler itself uses. See `Formats/Pdf/Rendering/Icc/THIRD-PARTY-NOTICE.lcms2.txt`.
- `Formats/Pdf/Fonts/Data/CMaps/` — Adobe's **cmap-resources** predefined CMaps (BSD 3-Clause, Adobe), repacked; licence in `LICENSE-cmap-resources.txt`. Adobe's **mapping-resources-pdf** CID-to-Unicode maps of the four CJK collections (BSD 3-Clause, Adobe), repacked as `cid2unicode.br`; licence in `LICENSE-mapping-resources-pdf.txt`.
- `Formats/Pdf/Fonts/Data/Substitutes/` — a substitute for non-embedded Symbol and ZapfDingbats subset from **Noto** fonts (SIL Open Font License 1.1, Google; no Reserved Font Names), licence in `OFL-Noto.txt`.
- The DeviceCMYK conversion uses the sixteen CMYK cube corner colours published with xpdf, as constants; poppler (GPL) was used only as a rendering oracle.

## H.264 CABAC (OxideAV)

`Codecs/H264` is the H.264 decoder core that AVCI still images and the video package's H.264 decoder share. Its CABAC arithmetic decoder and context tables are adapted from [OxideAV/oxideav-h264](https://github.com/OxideAV/oxideav-h264)'s `src/cabac.rs` and `src/cabac_ctx.rs`, under the MIT licence. The verbatim licence and the statement of what was taken are in `Codecs/H264/THIRD-PARTY-NOTICE.OxideAV.txt`.

## Iterated Systems fractal images (FIF / FTC)

`Formats/Fif` is a conversion into C# of `fractalImageFormat.py` from the dexvert project (Sembiance), a decoder released under the Unlicense, corrected wherever it disagreed with the reference: Iterated Systems' own `DECO_32.DLL` 6.1, run under Wine. The corrections are recorded in the code — per-region colour conversion and its edge clamp, doubled-precision error-UV interpolation, linear domain addressing, averaged FTT template sampling, the FTC 3.3 refined quantizers, and the deblocking filters. The writer is original.

`Formats/Fif/FifProgressiveTables.cs` holds the FIF1 prefix-code books, which are constants of the format: 10136 bytes, copied verbatim from `DECO_32.DLL`.

### dexvert license (Unlicense / public domain dedication)

This is free and unencumbered software released into the public domain.

Anyone is free to copy, modify, publish, use, compile, sell, or distribute this software, either in source code form or as a compiled binary, for any purpose, commercial or non-commercial, and by any means.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

Source: https://github.com/Sembiance/dexvert

## Basis Universal and KTX2 supercompression

`Formats/Basis` and the BasisLZ, UASTC and ASTC HDR paths of `Formats/Ktx` are converted from Binomial's **basis_universal** v2.50.0 (Apache License 2.0, commit `c9891ef68870d5e9e46b4ba73a9d7be960e2a019`): the `.basis` header, slice and key/value layout and its CRC-16, the UASTC LDR 4x4 unpacker and every table it is defined by, the ASTC block decoder of `basisu_astc_helpers.h` (LDR and HDR, all 2D footprints), the ETC1S codebook, Huffman and slice decoder, and on the writing side `pack_uastc` and the ETC1S backend's stream layout and canonical Huffman coder. Block fitting for both encoders and the ETC1S codebook clustering are original. The file-by-file list, basis_universal's NOTICE and the licence text are in `Formats/Basis/THIRD-PARTY-NOTICE.BasisUniversal.txt`.

The Zstandard codec under `Codecs/Zstd`, used for KTX2 supercompression scheme 2, is this author's own implementation of RFC 8878 carried over from the sibling CompressionWorkbench project; KTX2's zlib scheme uses the runtime's `ZLibStream`. basisu and KTX-Software's `ktx` (Apache License 2.0) were used as test oracles only.

## JPEG transforms and Huffman coders (IJG)

`Formats/Jpeg/JpegScaledDct.cs`, which decodes a JPEG at 1/2, 1/4 or 1/8 of its size by producing 4x4, 2x2 or 1x1 samples straight from each 8x8 block, is converted from `src/jidctred.c` of libjpeg-turbo (commit `639af4659d27f267b6aad19107d22a23ae8922e7`), which carries that file from the Independent JPEG Group's libjpeg. The constants, the butterfly arithmetic and the descaling are the original's; what changed is the language, the dequantisation (done up front from the zigzag-ordered coefficients this decoder keeps) and the output (one plane per component instead of libjpeg's sample rows).

`Formats/Jpeg/JpegProgressiveEncoder.cs`, which writes the scans of a progressive JPEG, is converted from `src/jcphuff.c` of libjpeg-turbo 3.x, carried there from the IJG's libjpeg: the DC and AC first and refinement coders, the end-of-band run with its buffered correction bits, and the restart handling. One instance either writes a scan or, without a stream, counts the symbols that writing it would use, as libjpeg's `gather_statistics` mode does.

The forward DCT of `Formats/Jpeg/JpegDct.cs` and its eight-lane form in `Formats/Jpeg/JpegForwardTransform.cs` are libjpeg's accurate integer transform, `src/jfdctint.c`, with its constants and descaling. The Huffman coder in `Formats/Jpeg/JpegHuffmanEncoder.cs` walks a block by a bit mask of its non-zero coefficients, as libjpeg-turbo's `src/jchuff.c` does.

This software is based in part on the work of the Independent JPEG Group.

The IJG README, whose copyright and no-warranty notice must accompany any distribution of source derived from the IJG code, is reproduced unaltered in `Formats/Jpeg/THIRD-PARTY-NOTICE.IJG.txt`.

Source: https://github.com/libjpeg-turbo/libjpeg-turbo

## Kodak camera raw sensor decoders (LibRaw)

`Formats/CameraRaw/Kodak/KodakSensorDecoder.cs` ports, from LibRaw 0.22 (commit `2dba476`), the Kodak sensor loaders of `src/decoders/kodak_decoders.cpp` (`kodak_65000_decode`, `kodak_65000_load_raw`, `kodak_rgb_load_raw`, `kodak_ycbcr_load_raw`, `kodak_dc120_load_raw`, `kodak_jpeg_load_raw`), `packed_load_raw` and `eight_bit_load_raw` from `src/decoders/generic.cpp`, `linear_table` from `src/utils/curves.cpp`, and the Kodak branches of `src/metadata/identify.cpp`, `src/metadata/tiff.cpp` and `src/metadata/kodak.cpp` that pick a loader and its offsets. The DC120 multipliers and offsets are copied from LibRaw. LibRaw is dual-licensed under the GNU LGPL 2.1 and the CDDL 1.0; this port uses it under the LGPL.

Source: https://github.com/LibRaw/LibRaw (Copyright 2008-2024 LibRaw LLC; based on dcraw by Dave Coffin)

## FLIR temperature compensation (flirpy)

`FlirCameraInfo.ToKelvinCompensated` in `Formats/Flir/FlirCameraInfo.cs` is converted from `raw2temp` in `src/flirpy/util/raw.py` of flirpy (commit `62433290d03ff286766e89a5aef5849a385e9e7a`): the reflected-temperature, two-pass atmospheric and external-window model with its constants. flirpy's own comment calls `raw2temp` "roughly ported from ThermImage" (`R/raw2temp.R` of Thermimage, GPL-3); the model itself is the one Minkina and Dudzik published in *Infrared Thermography: Errors and Uncertainties*, and nothing was taken from Thermimage. The FFF layout itself was derived from ExifTool's FLIR tag tables and flirpy as a specification; no other code is taken.

flirpy's licence file follows verbatim; its closing part is about the ExifTool program flirpy runs, nothing of which is used here.

Copyright 2019-Present Josh Veitch-Michaelis

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

Exiftool is provided under the terms of its license, derived from Perl:



    For those of you that choose to use the GNU General Public License, my interpretation of the GNU General Public License is that no Perl script falls under the terms of the GPL unless you explicitly put said script under the terms of the GPL yourself.

    Furthermore, any object code linked with perl does not automatically fall under the terms of the GPL, provided such object code only adds definitions of subroutines and variables, and does not otherwise impair the resulting interpreter from executing any standard Perl script. I consider linking in C subroutines in this manner to be the moral equivalent of defining subroutines in the Perl language itself. You may sell such an object file as proprietary provided that you provide or offer to provide the Perl source, as specified by the GNU General Public License. (This is merely an alternate way of specifying input to the program.) You may also sell a binary produced by the dumping of a running Perl script that belongs to you, provided that you provide or offer to provide the Perl source as specified by the GPL. (The fact that a Perl interpreter and your code are in the same binary file is, in this case, a form of mere aggregation.)

    This is my interpretation of the GPL. If you still have concerns or difficulties understanding my intent, feel free to contact me. Of course, the Artistic License spells all this out for your protection, so you may prefer to use that.
    -- Larry Wall

Source: https://github.com/LJMUAstroecology/flirpy

## ECW (ecw2tiff)

`Formats/Ecw` converts the decoder of [ecw2tiff](https://github.com/itamarwe/ecw2tiff) (commit `20aab5c`, `src/codec` and `docs/SPEC.md`, MIT, Copyright (c) 2026 Itamar Weiss). The writer is original. The licence text is in `Formats/Ecw/THIRD-PARTY-NOTICE.Ecw2tiff.txt`.

## KOLOR Raw (GDAL)

`Formats/Kro` converts the header layout, the accepted sample depths and the size check of GDAL's KRO driver, `frmts/raw/krodataset.cpp` (MIT, Copyright (c) 2014 Even Rouault). The licence text is in `Formats/Kro/THIRD-PARTY-NOTICE.Kro.txt`.

## STOS memory banks and Picture Packer (Deark)

`Formats/Stos` is converted from Deark 1.7.3 (commit `316a2c5`, MIT, Copyright (C) 2016-2026 Jason Summers): the STOS memory bank module `modules/mbk.c` and the three-stream picture bank unpacker `fmtutil_decompress_stos_pictbank` of `src/fmtutil-rle.c`. The licence text is in `Formats/Stos/THIRD-PARTY-NOTICE.Stos.txt`.

## OpenDocument and StarOffice drawings (LibreOffice)

`Formats/OpenDocumentDrawing` converts custom shapes, gradients, hatches, picture tiles, arrowheads, dashes, dimension lines and the laying out of text from LibreOffice (commit `1302b679`, `svx`, `drawinglayer`, `basegfx` and `xmloff`, Mozilla Public License 2.0). Which file went where and the licence text are in `Formats/OpenDocumentDrawing/THIRD-PARTY-NOTICE.LibreOffice.txt`.

## Windows enhanced metafiles (LibreOffice, Wine)

`Formats/Emf` converts what the EMF and EMF+ records mean from LibreOffice (commit `1302b679`, `emfio/source/reader` and `drawinglayer/source/tools/emfp*`, Mozilla Public License 2.0), and the widening of lines, the hatch patterns and the gradient ramps from the GDI+ of Wine 11.0 (`dlls/gdiplus`, LGPL-2.1-or-later). Which file went where, the copyright notices and the licence text are in `Formats/Emf/THIRD-PARTY-NOTICE.LibreOffice.txt` and `Formats/Emf/THIRD-PARTY-NOTICE.Wine.txt`.

## X-Face (FFmpeg, compface)

`Formats/XFace` converts FFmpeg's X-Face codec (`libavcodec/xface*.c`, LGPL-2.1-or-later, Copyright (c) 1990 James Ashton, 2012 Stefano Sabatini), which is based on James Ashton's compface. The notice is in `Formats/XFace/THIRD-PARTY-NOTICE.FFmpeg.txt`.

## CLIP STUDIO PAINT documents (csp-format, clip_to_psd)

`Formats/ClipStudio` converts the container, the tables, stored pixels, blend modes, corrections, gradients, borders and texts from csp-format (MIT, Copyright (c) 2026 nanikasheila, commit `bc45d0db`), and takes what a gradient does beyond its ends from clip_to_psd (MIT, Copyright (c) 2024, commit `e8db68c7`). The licence texts are in `Formats/ClipStudio/THIRD-PARTY-NOTICE.CspFormat.txt` and `Formats/ClipStudio/THIRD-PARTY-NOTICE.ClipToPsd.txt`.

## Procreate documents (Silicate)

`Formats/Procreate` converts the reading of the archive and of the tiles, the orientations and the first form of the blend modes from Silicate (MIT, Copyright (c) 2021-2026 An Tran, commit `920d484c`). The licence text is in `Formats/Procreate/THIRD-PARTY-NOTICE.Silicate.txt`.

## JPEG XS (SVT-JPEG-XS, oxideav-jpegxs)

`Formats/JpegXs` converts the reading of the codestream (packets, wavelet, transforms, output curves) from SVT-JPEG-XS (BSD-2-Clause-Patent, Copyright (c) 2024 Intel Corporation, commit `0ac67429`), and the boxes and the order of bands and packets from oxideav-jpegxs (MIT, Copyright (c) 2026 Karpelès Lab Inc., commit `763650ae`). The licence texts are in `Formats/JpegXs/THIRD-PARTY-NOTICE.SvtJpegXs.txt` and `Formats/JpegXs/THIRD-PARTY-NOTICE.OxideAvJpegXs.txt`.

## Lottie animations (lottie-web, ThorVG)

`Formats/Lottie` converts keyframes, shapes, modifiers and the layout of texts from lottie-web 5.13.0 (MIT, Copyright (c) 2015 Bodymovin), and the names and defaults of the JSON, slots, the widening of masks and the effects from ThorVG (MIT, Copyright (c) 2020 - 2026 ThorVG Project, commit `75f0860b`). The licence texts are in `Formats/Lottie/THIRD-PARTY-NOTICE.LottieWeb.txt` and `Formats/Lottie/THIRD-PARTY-NOTICE.ThorVG.txt`.

## Microsoft Visio drawings (libvisio)

`Formats/Visio` converts the layout of the binary files, the fields in texts and what the cells of a drawing mean from libvisio (Mozilla Public License 2.0, commit `ddd66129`). Which file went where and the licence text are in `Formats/Visio/THIRD-PARTY-NOTICE.Libvisio.txt`.

## PaintTool SAI documents (libsai, libsai, sai2-parser)

`Formats/Sai` converts the file system, the layers and the packing of the tiles from lemonator32/libsai (MIT, Copyright (c) 2026 Lemonator, commit `7880cc88`), and the key of the cipher and the names of the fields from Wunkolo/libsai (MIT, Copyright (c) 2017-2023 Wunkolo, commit `f07ee887`). `Formats/Sai2` converts the chunks, the packed pixels and the layers from mishiki/sai2-parser (MIT, Copyright (c) 2026 mishiki, commit `6671463e`), and the small picture from Wunkolo/libsai. The licence texts are in `Formats/Sai/THIRD-PARTY-NOTICE.LibsaiLemonator.txt`, `Formats/Sai/THIRD-PARTY-NOTICE.LibsaiWunkolo.txt` and `Formats/Sai2/THIRD-PARTY-NOTICE.Sai2Parser.txt`.

## Text screens (libansilove, FFmpeg)

`Formats/Artworx`, `Formats/IceDraw` and `Formats/BinaryText` convert the layout of the three files, the registers of the 16 colours and the ninth dot of a cell from libansilove 1.4.7 (BSD-2-Clause, Copyright (c) 2011-2026 Stefan Vogt, Brian Cassidy, and Frederic Cambus), and the runs, the width of a screen and the shapes of 19 characters from FFmpeg 8.0 (`libavformat/bintext.c`, `libavformat/sauce.c`, `libavcodec/bintext.c`, `libavutil/xga_font_data.c`, LGPL-2.1-or-later, Copyright (c) 2010 Peter Ross). `Formats/PcBoard` converts the control characters, the wrapping and the codes `@X` and `@CLS@`, `Formats/AnsiArt` the control characters, the wrapping, the clearing and the 24-bit colours, and `Formats/Tundra` the layout of the file, from the same libansilove; the screen animations are played on, the music and the 256 colours are as in FFmpeg (`libavcodec/ansi.c`, LGPL-2.1-or-later, Copyright (c) 2010 Peter Ross); the bits of its commands and the characters behind them are as in PabloDraw (MIT, Copyright (c) 2022 Curtis Wensley). The licence texts are in `Formats/TextMode/THIRD-PARTY-NOTICE.Libansilove.txt` and `Formats/Tundra/THIRD-PARTY-NOTICE.PabloDraw.txt`.

## TheDraw fonts (tdfiglet, retrofont)

`Formats/TheDrawFont` takes the layout of the files and the parts of an outline from tdfiglet (BSD-3-Clause, Copyright (c) 2018 Trollforge) and retrofont (MIT or Apache-2.0). Both notices are in `Formats/TheDrawFont/THIRD-PARTY-NOTICE.Tdfiglet-Retrofont.txt`.

## FIGlet and TOIlet fonts (FIGlet, libcaca, unscii)

`Formats/FigletFont` converts the reading of fonts from FIGlet 2.2.5 (BSD-3-Clause, Copyright (c) 1991-2012 Glenn Chappell, Ian Chai, John Cowan, Christiaan Keet and Claudio Matsuoka), and the colours and the widths of characters from libcaca (WTFPL-2, Copyright (c) 2002-2018 Sam Hocevar). `Formats/FigletFont/Unscii16.dfl` is unscii-16 2.1 by Viznut (public domain, http://viznut.fi/unscii/) without the characters for private use. The notices are in `Formats/FigletFont/THIRD-PARTY-NOTICE.Figlet-Libcaca-Unscii.txt`. The font `standard.flf` of the tests comes with FIGlet under the same licence.

## Pixel enumeration (ImageMagick)

`Formats/MagickText` is converted from ImageMagick 7.1.2-39 (ImageMagick License, Copyright @ 1999 ImageMagick Studio LLC): the lines, the notation and names of colours, and the conversion of its colour spaces to sRGB. The notice is in `Formats/MagickText/THIRD-PARTY-NOTICE.ImageMagick.txt`.

## TeX fonts (gftype, pktype)

`Formats/TexFont` takes the layout of GF and PK fonts and the unpacking of PK fonts from `gftype.web` by David Fuchs and `pktype.web` by Tomas Rokicki, which are free of copyright. The notice is in `Formats/TexFont/THIRD-PARTY-NOTICE.TeX.txt`. The font `cmr10` of the tests is Computer Modern by Donald E. Knuth.

## GNU Unifont HEX and GRUB fonts (Deark, monobit)

`Formats/UnifontHex` and `Formats/GrubFont` follow the readers of [Deark](https://github.com/jsummers/deark) (`modules/unifont.c`, `modules/pff2.c`; MIT, Copyright (C) 2016-2026 Jason Summers) and [monobit](https://github.com/robhagemans/monobit) (`text/hex.py`, `unix/pff2.py`; MIT, Copyright (c) 2019-2023 Rob Hagemans). The notices are in `THIRD-PARTY-NOTICE.Deark-monobit.txt` beside the code. The fonts of the tests are excerpts of GNU Unifont and Terminus, both under the SIL Open Font License 1.1.

## Datum shift grids (GDAL)

`Formats/DatumShiftGrid` follows GDAL's NTv2, GTX, LOSLAS, NOAA_B, BYN and ISG drivers (`frmts/raw`, `frmts/aaigrid`; MIT, Copyright (c) 2010 Frank Warmerdam, 2010-2013, 2018 and 2022 Even Rouault, 2018 Ivan Lucena). The notice is in `Formats/DatumShiftGrid/THIRD-PARTY-NOTICE.GDAL.txt`. Grids of the tests come from the test suites of GDAL and PROJ (MIT) from NOAA (public domain) and from the International Service for the Geoid (CC BY 4.0, authors named in the files).

## Comic book archives (acefile, libarchive, XADMaster, Ppmd7, comicbox)

`Codecs/Archives` holds decoders converted by way of Hawkynt's [CompressionWorkbench](https://github.com/Hawkynt/CompressionWorkbench) (LGPL-3.0-or-later):

| Decoder | Source | Licence | Notice |
|---|---|---|---|
| ACE 1 and 2 | [acefile](https://github.com/droe/acefile), Copyright (c) 2017-2026 Daniel Roethlisberger and contributors | BSD-2-Clause | `Codecs/Archives/Ace/THIRD-PARTY-NOTICE.acefile.txt` |
| RAR 2.9 and 5 | [libarchive](https://github.com/libarchive/libarchive), Copyright (c) 2003-2007 Tim Kientzle, 2011 Andres Mejia, 2018 Grzegorz Antoniak | BSD-2-Clause | `Codecs/Archives/Rar/THIRD-PARTY-NOTICE.libarchive.txt` |
| RAR 1.5 and 2.0 | [XADMaster](https://github.com/MacPaw/XADMaster), Copyright (c) 2017-present MacPaw Way Ltd. | LGPL-2.1-or-later | `Codecs/Archives/Rar/THIRD-PARTY-NOTICE.RarLegacy.txt` |
| PPMd variant H | Ppmd7 by Igor Pavlov, after Dmitry Shkarin | public domain | `Codecs/Archives/Ppmd/THIRD-PARTY-NOTICE.Ppmd7.txt` |

Books of the tests come from [comicbox](https://github.com/ajslater/comicbox) (LGPL-3.0); their pages are from a comic book of 1950 in the public domain.

## Terrain grids (GDAL)

`Formats/TerrainGrid` follows GDAL's BT and ZMap drivers (`frmts/raw`, `frmts/zmap`; MIT, Copyright (c) 2003 Frank Warmerdam, 2007-2012 Even Rouault). The notice is in `Formats/TerrainGrid/THIRD-PARTY-NOTICE.GDAL.txt`. Grids of the tests come from the U.S. Geological Survey (public domain), resqpy (MIT, Copyright (c) BP) and xtgeo-testdata (LGPL-3.0, Equinor).

## Esri compact caches (GDAL)

`Formats/EsriCompactCache` follows GDAL's ESRIC driver (`frmts/esric`; MIT, Copyright (c) 2020 Esri). The notice is in `Formats/EsriCompactCache/THIRD-PARTY-NOTICE.GDAL.txt`. Caches of the tests come from Esri's tile-package-spec (Apache-2.0, Copyright 2019 Esri) and osgEarth (MIT).

## Tile sets (GDAL)

`Formats/TileSet` follows GDAL's MBTiles and GeoPackage drivers (`frmts/mbtiles`, `ogr/ogrsf_frmts/gpkg`; MIT, Copyright (c) 2013 Paul Ramsey, 2012-2016 Even Rouault). The notice is in `Formats/TileSet/THIRD-PARTY-NOTICE.GDAL.txt`. Three maps of the tests come from GDAL's test suite (MIT).

## Exchange grids (GDAL)

`Formats/ExchangeGrid` follows GDAL's GXF, GRASS ASCII and SIGDEM drivers (`frmts/gxf`, `frmts/aaigrid`, `frmts/sigdem`; MIT, Copyright (c) 1998 Global Geomatics, 1998-2001 Frank Warmerdam, 2007-2012 Even Rouault, 2014 Kyle Shannon, 2018 Paul Austin). The notice is in `Formats/ExchangeGrid/THIRD-PARTY-NOTICE.GDAL.txt`. Two grids of the tests come from GDAL's test suite (MIT).

## Heightfields (GDAL, tgter, LibHFZ)

`Formats/Heightfield` follows GDAL's Terragen, Leveller and HF2 drivers (`frmts/terragen`, `frmts/leveller`, `frmts/hf2`; MIT, Copyright (c) 2005-2007 Daylon Graphics Ltd., 2007-2013 Even Rouault), Planetside's `tgter` (MIT, Copyright (c) 2020 Matt Fairclough) and LibHFZ (LGPL-2.1 or later, Copyright (c) 2007-2009 Aaron Torpy). The notice is in `Formats/Heightfield/THIRD-PARTY-NOTICE.Heightfields.txt`. Heightfields of the tests come from GDAL's test suite (MIT) and from assimp (BSD-3-Clause).

## Meta Raster Format, LERC 1 and QB3 (GDAL, Esri)

`Formats/MetaRaster` follows GDAL's MRF driver (`frmts/mrf`; BSD-3-Clause, Copyright (c) 2002-2012 California Institute of Technology; Apache-2.0, Copyright (c) 2014-2021 Esri; MIT for GDAL as a whole). `Codecs/Lerc/Lerc1Decoder.cs` follows Esri's LERC 1 decoder (Apache-2.0, Copyright 2015-2024 Esri), which carries a grant for United States patent 9,002,126. `Codecs/Qb3` follows Esri's QB3 library 2.1.2 (Apache-2.0, Copyright 2020-2026 Esri). The notices are in `THIRD-PARTY-NOTICE.GDAL.txt`, `THIRD-PARTY-NOTICE.LERC.txt` and `THIRD-PARTY-NOTICE.QB3.txt` beside the code. Rasters of the tests come from GDAL's test suite (MIT), alibabacloud-analyticdb-spark and OnEarth (both Apache-2.0).

## Golden Software Surfer grids (GDAL)

`Formats/SurferGrid` follows GDAL's GSAG, GSBG and GS7BG drivers (`frmts/gsg`; MIT, Copyright (c) 2006 Kevin Locke, 2007 Adam Guernsey, 2008-2012 Even Rouault). The notice is in `Formats/SurferGrid/THIRD-PARTY-NOTICE.GDAL.txt`. Three grids of the tests come from GDAL's test suite.

## SNG (sng)

`Formats/Sng` converts the syntax, the chunks and the forms of pixel data from `sng` 1.1.2 (licence of libpng and zlib, Copyright (C) 1999 by Eric S. Raymond). The notice is in `Formats/Sng/THIRD-PARTY-NOTICE.Sng.txt`.

## DOS code page fonts (Deark, monobit)

`Formats/DosCodePageFont` follows the readers of [Deark](https://github.com/jsummers/deark) (`modules/misc-font.c`; MIT, Copyright (C) 2016-2026 Jason Summers) and [monobit](https://github.com/robhagemans/monobit) (`microsoft/cpi.py`; MIT, Copyright (c) 2019-2023 Rob Hagemans). The notices are in `THIRD-PARTY-NOTICE.Deark-monobit.txt` beside the code. The fonts of the tests are from monobit and derive from a font of the X11 misc-fixed family in the public domain.

## Amiga bitmap fonts (monobit)

`Formats/AmigaFont` follows the reader of [monobit](https://github.com/robhagemans/monobit) (`storage/fontformats/amiga.py`; MIT, Copyright (c) 2019-2026 Rob Hagemans). The notice is in `THIRD-PARTY-NOTICE.monobit.txt` beside the code. The fonts of the tests are from [amiga-bitmap-font-tools](https://github.com/smugpie/amiga-bitmap-font-tools) under the SIL Open Font License 1.1, whose text is beside them.

## AV2 (AV2 specification)

`Codecs/Av2` converts the pseudo code and copies the tables of the AV2 Bitstream & Decoding Process Specification 1.0.0 (Copyright 2026, Alliance for Open Media). The notice is in `Codecs/Av2/THIRD-PARTY-NOTICE.AOM.txt`.

## H.266 / VVC (FFmpeg)

`Codecs/H266` converts FFmpeg's H.266 decoder (`libavcodec/vvc`, LGPL-2.1-or-later, Copyright (c) 2021-2023 Nuo Mi, 2022 Xu Mu, 2024 Wu Jianhua, 2024 Intel Corporation), and through it the transform matrices of the VVC Test Model (BSD-3-Clause, Copyright (c) 2010-2021 ITU/ISO/IEC). The notices are in `Codecs/H266/THIRD-PARTY-NOTICE.FFmpeg.txt`.
