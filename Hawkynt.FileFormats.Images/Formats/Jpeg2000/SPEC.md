# High-Throughput JPEG 2000 (HTJ2K, ITU-T T.814 | ISO/IEC 15444-15)

Sources: ITU-T T.814 (06/2019) clauses 7 and A, and OpenJPH (BSD-2-Clause, rung 1: converted,
see Codec/THIRD-PARTY-NOTICE.OpenJPH.txt).

* Markers: `CAP` (0xFF50) is read and written; Pcap bit 15 announces Part 15, Ccap15 carries MAGB.
  `CPF` (0xFF59) is skipped. SIZ `Rsiz` bit 14 is set when writing.
* Code-block style bit 0x40 selects the HT block coder for every code-block of the component.
  HT packet headers: the pass count as in Part 1, placeholder pass sets `(passes - 1) / 3` added to
  the missing MSBs, a cleanup length of `Lblock + floor(log2(3 * sets + 1))` bits and a refinement
  length of `Lblock + (passes > 2)` bits.
* Block decoding: the cleanup pass (MEL, VLC, MagSgn), significance propagation and magnitude
  refinement, as OpenJPH's 32-bit decoder; Kmax up to 30.
* Block encoding: one cleanup pass per code-block, signalled with `Kmax - 1` missing MSBs, which
  carries every bit-plane and so keeps the reversible path lossless.
* Files: JPH (`.jph`, JP2 container with brand `jph `) and bare codestreams (`.jhc`) share the JP2
  detection; `Jpeg2000File.HighThroughput` says which block coder was or will be used.
* Refused by name: HTMIXED (style bit 0x80, Part-1 and HT code-blocks mixed), HT code-blocks that
  contribute to more than one quality layer.

Verification: the 70 files of the OpenJPH conformance set (`jp2k_test_codestreams/openjph`,
BSD-2-Clause) against OpenJPH 0.33's `ojph_expand`: every reversible 8-bit file decodes exactly,
irreversible files within 2 levels (float rounding), 16-bit files within 1; one file is refused by
name (`irv53_bhvhb_low_latency`, 129 decomposition levels) and six YUV files have no RGB reference.
The writer's lossless files (JPH and bare codestream) are read back by `ojph_expand` and
`opj_decompress` 2.5.4 to exactly the source.

Not verified: Kmax above 30 (64-bit path), CPF-dependent profiles.
