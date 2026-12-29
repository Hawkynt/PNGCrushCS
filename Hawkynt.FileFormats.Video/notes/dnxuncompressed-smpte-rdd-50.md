# DNxUncompressed (SMPTE RDD 50)

Avid's uncompressed essence, and the codec here with the least published specification: SMPTE RDD 50
is behind a paywall and was not consulted. The ground truth is the format's own encoded output — the
nine DNxUncompressed films of FFmpeg's FATE suite — and everything in the decoder and encoder was read
from those films and checked against two outside decoders. The two decoders sit at different rungs of
the ladder. FFmpeg's `dnxucdec.c` is LGPL-2.1-or-later, so it could be taken outright, but it was not
converted: it was read as the specification of the packet framing (the size field in front of the
`pack` tag) and the row arithmetic, and the C# here is written fresh against that specification and
against the films, with no FFmpeg code carried across. librempeg's independent `dnxuc` decoder, whose
author checked it against RDD 50, is GPL-3.0-or-later — licence-incompatible with this package's
LGPL-3.0-or-later for code — so it is rung 2 used the way the ladder means it: a third-party oracle
over every FATE sample and over synthetic pictures in all eight layouts, never a source of code. The
constants and bit positions were taken from the FATE files and confirmed against both decoders rather
than derived, because a table somebody works out for themselves is the defect nothing catches until
real files arrive.

**DNxUncompressed has no four-character code.** FFmpeg spells it `dnxuc`, but that is the codec's
*name*, not a tag — `CodecTag.FromCharacters("dnxuc")` throws, because a four-character code is
exactly four characters and `dnxuc` is five. The codec carries `CodecTag.None`, as the other
label-only codecs here do, and is told apart by what the container says about it: in MXF, by its RDD
50 essence container and coding labels. That has a consequence for routing this is worth stating,
because the registry tells code-less codecs apart by their `CodecId` and nothing else. A raw VFW
stream, a v210x stream and an unknown Matroska codec all carry `CodecTag.None` too, so a decoder that
accepted every code-less video stream would steal all of them — which is exactly what an early
revision did, and the suite's uncompressed, v210x and "no code, not uncompressed" tests caught it. The
decoder and encoder therefore match a code-less stream only when its `CodecId` names DNxUncompressed:
the text marker `dnxuc`, the codec's registered name, the RDD 50 coding label's URN, or the URN of the
label the FATE films are authored under.

**The FATE films are authored under a label that is in no codec table.** Their coding label is
`urn:smpte:ul:060e2b34.04010103.0e044101.01010000`, which appears in neither FFmpeg's nor librempeg's
MXF label tables — both identify those films by parsing the `pack` box rather than by the label. This
package's registry has no parser fallback, so it recognises the label by URN to route the vectors at
all. It is *not* the generic uncompressed-picture label (`…04010101.04010202.017f0000`), which is a
different URN and stays with the raw decoder; the two are close enough that the distinction is worth
writing down. A real RDD 50 DNxUC film carries the RDD 50 coding label
`urn:smpte:ul:060e2b34.0401010d.04010202.03070100`, which FFmpeg's MXF table maps to
`AV_CODEC_ID_DNXUC` and which this package recognises too.

**The deep YUV layouts had a byte-offset bug worth recording.** The ten- and twelve-bit YUV 4:2:2
layouts store every sample twice over — an upper plane and a lower-bits plane — and the encoder and
decoder first read and wrote the second pixel of each 4:2:2 pair at the byte offsets a *single*-byte
sample would use (`pair*2+1`, `pair*2+2`) instead of the offsets a 16-bit sample uses
(`pair*4`, `pair*4+2`). For 16-bit samples, sample *k* lives at byte *k·2*, so the second luma of a
pair is at `pair*4+2`, not `pair*2+2`. The symptom was an encoder reading a sample of 0xB00 from a
buffer whose largest value was 0x87 — a value that could not exist in the source. The eight-bit YUV
and all the RGB layouts were unaffected, because the RGB deep layouts index by sample within a row and
the eight-bit YUV is one byte a sample.

**The oracle's own decoder has a linesize defect that bounds where it can be trusted.** librempeg's
unpack functions write each plane as one continuous run of samples and never consult
`frame->linesize`; that is correct only while the frame allocator does not pad the plane's linesize
beyond `width · bytes-per-sample`, which it does for any width whose plane stride is not already a
multiple of the allocator's 64-byte alignment. At those widths the decoder packs the rows tightly
while a harness reading at the padded stride loses everything past the first row. The defect is in the
oracle, not in this encoder — the encoder's `rg10` output is byte-identical to the FATE `cb_rgb_10`
film at 512 wide, a width whose stride is already aligned — so the packet-mode oracle checks the deep
layouts at 64 wide, where the stride is aligned and the oracle is trustworthy, and the bit-packing at
awkward widths is left to the unit tests and the FATE round trip.

What refuses, by name: a packet shorter than the 37-byte header every `pack` box opens with; a box
whose size field claims more than the packet holds, whose tags are not `pack`, `sinf` and `sdat` in
order, whose picture size is not positive, whose stated remaining size does not cover the pixels it
carries, or whose pixels run out before the picture they describe is done; a YUV 4:2:2 layout at an odd
width, which the layout cannot express; and a component tag this package does not read — `y410`/`y412`
(4:4:4), `rg16` (RGB at sixteen bits) and the grey/alpha-only `' y08`/`' a08`/`' y16`/`' a16` exist in
the wild and are named in the refusal rather than decoded as noise. A frame's interlace flag is read
and accepted; the picture decodes the same either way, because the rows are the rows, and `RawImage`
carries no interlace state to put it in.

**Reproducing the oracle.** The runner's FFmpeg lists DNxUncompressed without a decoder, so the oracle
is librempeg's `dnxuc` decoder, built from source at the revision CI pins
(`beab66e933938282803b754aed333016e2c1b076`) and driven by the small harness at
`Tests/Hawkynt.FileFormats.Video.Tests/Tools/dnxuc-dump.c`, which moves bytes and nothing else. Configure
with everything off but what the harness links — the `dnxuc` decoder and parser, the MXF demuxer and the
file protocol — and the hardware backends off too, so the frame allocator's VAAPI/VDPAU/DRM paths are
never compiled in and the harness links against libm and libc alone:

```sh
./configure --disable-everything \
  --enable-decoder=dnxuc --enable-demuxer=mxf --enable-parser=dnxuc --enable-protocol=file \
  --disable-doc --disable-htmlpages --disable-manpages --disable-podpages --disable-txtpages \
  --disable-x86asm --disable-hwaccels --disable-zlib \
  --disable-vaapi --disable-vdpau --disable-libdrm
make -j"$(nproc)"
cc -std=c11 -O2 -Wall -Wextra -I. \
  Tests/Hawkynt.FileFormats.Video.Tests/Tools/dnxuc-dump.c \
  libavformat/libavformat.a libavcodec/libavcodec.a libavutil/libavutil.a \
  -lm -lpthread -ldl -o dnxuc-dump
```

Point `DNXUC_ORACLE` at the resulting `dnxuc-dump` and the librempeg claim in `EncoderOracleTests`
runs it over every layout the encoder writes and over the MXF this package's writer produces; without
the variable the claim reports inconclusive, as the FFmpeg and Hap oracles do when their tools are
absent. The `dnxuc-reference-oracle` job in `.github/workflows/ci.yml` does exactly this on a runner.
