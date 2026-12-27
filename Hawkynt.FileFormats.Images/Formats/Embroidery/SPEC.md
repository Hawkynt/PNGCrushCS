# Minor embroidery machine formats

The stitch-list formats in the folders named below share one model, `EmbroideryPattern` in this
folder (the package's shared `EmbroideryStitch`/`EmbroideryThread` list with a label): absolute positions in 0.1 mm, Y pointing down, commands numbered as pyembroidery numbers
them (STITCH 0, JUMP 1, TRIM 2, STOP 3, END 4, COLOR_CHANGE 5, SEQUIN_MODE 6, SEQUIN_EJECT 7,
NEEDLE_SET 9). Every reader is a conversion of the pyembroidery 1.5.1 reader of the same name
(MIT, rung 1; see `THIRD-PARTY-NOTICE.pyembroidery.txt`) and reads the stitch list pyembroidery
reads from the same bytes, apart from the two deviations marked below. Readers stop at the first
record they cannot classify, as pyembroidery does, and refuse a file that sews nothing.

Drawing: `EmbroideryCanvas` with `EmbroideryRendering.StopAsColorBlock`: one-pixel lines on white
for every sewn move. COLOR_CHANGE and STOP move to the next thread; NEEDLE_SET n selects thread n
(1-based) of the file's list. A file without colours is drawn from the Brother chart, as DST is.
The canvas is the stitch extent together with the start point.

## Layouts

Signed means two's complement; "sign flags" means unsigned magnitudes whose signs the control
byte carries. pyembroidery's Y is the negated file Y.

| Format (folder) | Ext. | Header | Record | Notes |
|---|---|---|---|---|
| Toyota 10o (`Toyota10o`) | .10o | none | 3: ctrl, \|y\|, \|x\| | ctrl&0x20 x<0, &0x40 y<0; low5 0 stitch, 0x10 jump; 0x8A start, 0x85 colour, 0x82 stop, 0x81 trim, 0x87 end. The `.00o` sidecar is not needed. |
| Toyota 100 (`Toyota100`) | .100 .101 | none | 4: ctrl, ?, x, y | magnitude > 0x80 is negative (x-0x80); ctrl 0x61 stitch, odd jump, else colour change. |
| Bits & Volts BRO (`BitsVoltsBro`) | .bro | 0x100, `55 01 00` name | 2: signed x, y | `80 ??` then control: 00 skip, 02/E0 end, 7E/03 jump (int16 x, y), E1–EF needle n-0xE0 + jump. |
| Elna EMD (`ElnaEmd`) | .emd | 0x30, `JEMD0` | 2: signed x, y | `80` then: 80 jump (2 more bytes), 2A colour, 7D skip, AD/90 trim, FD end. |
| Eltac EXY (`EltacExy`) | .exy .e00–.e02 | 0x100, 128 × `0` | 3: DST | DST record decoding and trim recovery (three jumps). |
| Fortron FXY (`FortronFxy`) | .fxy .f00–.f02 | 0x100, as EXY | 3: Z | Z records, below. |
| Gold Thread GT (`ZskDsz`) | .gt | 0x200, DST text | 3: Z | byte for byte the DSZ layout; read by the DSZ reader. |
| Inbro INB (`InbroInb`) | .inb | 0x2000, name | 3: \|x\|, \|y\|, ctrl | ctrl&0x40 x<0, &0x20 y<0; low4 0 stitch, 1 colour change with move, 2 jump; else end. |
| Mitsubishi MIT (`MitsubishiMit`) | .mit | none | 2: x, y | 5-bit magnitude in 0.2 mm, sign bit 7, ctrl = (b0 bits 5–6) << 2 \| (b1 bits 5–6): 1100 jump, 1000 colour change after a 0111, 0000 end (reading continues), else stitch. |
| Ameco NEW (`AmecoNew`) | .new | 2: count | 3: \|x\|, \|y\|, ctrl | &0x40 x<0, &0x20 y<0; low5 0 stitch, 0x11 end, bit 1 colour, bit 0 jump, else skipped. |
| Gunold STC (`GunoldStc`) | .stc | 0x28, `DESIGN:` | 3: signed x, y, ctrl | 1 stitch, 0 jump, 25 end, else needle ctrl-2. |
| Data Stitch STX (`DataStitchStx`) | .stx | `STX1.`; stitch offset uint32 at 0x14 | 2: EXP | Melco EXP records (`80` escapes: 80 trim, 02 stitch, 04 jump, 01 colour + optional jump), decoded by the EXP reader's lenient mode. |
| Happy TAP (`HappyTap`) | .tap | none | 3: DST | DST records from byte 0; Wilcom's start with all-zero records. |
| Zeng Hsing ZHS (`ZengHsingZhs`) | .zhs | `HSING11`; stitch offset 0x0F, thread offset 0x13 | 3: ctrl, b1, b2 | x = b1&0x55 \| b2&0xAA, y = b2&0x55 \| b1&0xAA, signed, ±63 and beyond widened by one; ctrl 10 checksum, 02 stitch, 01 jump, 04 colour, 80 end, others accumulate. Threads: count, 24-bit BE colours, uint16 length, text `&$chart&#description&#catalog..`. |
| Janome JPX (`JanomeJpx`) | .jpx | stitch offset uint32 at 0, colour count at 0x20, indices from 0x3C | 2: signed x, y | `80` then 2 bytes: 02 jump, 01 colour (+ jump only if x and y both non-zero), 10 end. Colours are Janome chart indices. |
| SPX (`SpxEmbroidery`) | .spx | 0x11E, `%spx%` | 9 | ?, ?, int16 BE y (negated), int16 BE x, int8 subtracted from y, ?, ?. Stitches only, no end. |
| Tajima TBF (`TajimaTbf`) | .tbf | 0x600: `3.00`, `LA:` at 0x80, needle order at 0x10A, `0x45 R G B 0x20` threads at 0x20E | 3: signed x, y, cmd | 80 stitch, 90 jump (0,0 is a trim), 81 needle (next entry of the order; 0 means stop), 40 stop, 86 trim, 8F end. |
| ZSK DSZ (`ZskDsz`) | .dsz | 0x200, DST text | 3: Z | Z record: \|y\|, \|x\|, ctrl; &0x40 x<0, &0x20 y<0; low5 0 stitch, 1 jump; 0x82 stop, 0x9B trim, 0x83–0x9A needle (ctrl-0x83)>>1. |
| ZSK DSB (`ZskDsb`) | .dsb | 0x200, DST text | 3: B | B record: ctrl, \|y\|, \|x\|; &0x40 y<0, &0x20 x<0; low5 0 stitch, 1 jump, 7 trim, 8 stop, 9–23 needle low5-8, 24 end. **Deviation 1**, below. |
| ZSK ZXY (`ZskZxy`) | .zxy .z00–.z02 | blocks `F0`, uint16 BE length, payload | 3: ctrl, \|x\|, \|y\| | &0x08 x<0, &0x04 y<0; ctrl&~0x0C 0 stitch, bit 1 jump, bit 5: x byte FF end else needle = y byte. **Deviation 2**, below. |

Detection: STC, STX, EMD, ZHS, SPX and TBF by their leading text; ZXY by `F0 01 CA 00 01`. DSZ and
DSB share DST's header, so the registry first finds DST from the first 64 bytes and then looks at
up to 64 KiB: when the first 32 records after the header do not all carry DST's two set bits and
fit exactly one of the Z and B encodings, the file is that one. TAP shares its extension with
Oric tapes and is chosen when the whole file is DST records ending in an end record. JPX shares
its extension with JPEG 2000, which has its own signature, and is chosen when its header offsets
fit the file. The rest are known by extension only.

## Deviations from pyembroidery

1. **DSB controls without sign bits.** pyembroidery compares the control byte whole (E7, E8,
   E9–F7, F8). The EmbroidePy `*-me.dsb` files write the same controls with the sign bits clear
   (0x89–0x8F, 0x98) and pyembroidery stops at the first of them, keeping 7–18 entries of about
   250. Read by the low five bits they draw what the DSZ of the same design draws (tested). A low
   five value of 2 occurs only in those files and is read as a jump: a hypothesis, the reading
   under which the files agree with their DSZ twins.
2. **ZXY thread blocks.** pyembroidery skips the first block only. Files from Wilcom and the "-me"
   producer add one block per needle, `F0 00 49 02 00 n R G B …`, which pyembroidery reads as
   stitches (designs up to five times too large). Every leading `F0` block is skipped here, which
   reads files without thread blocks exactly as pyembroidery does, and each needle's colour is
   taken from its block (equal to the TBF of the same design; tested).

## Writing

TBF and TAP have writers, the two formats an open implementation writes (pyembroidery's
`TbfWriter`, libembroidery's `writeTap`). A picture is digitized as for DST: one sewn segment per
same-colour run, one block per colour. TBF changes to needle n before the n-th block and lists
the colours as its threads; long moves are split into steps of at most 127. TAP is the DST
writer's record part, so it carries no colours. The other formats are read-only: no open writer
exists, and their headers (EXY, FXY, INB, ZHS, JPX, SPX) hold fields nobody has documented.

## Wilcom EMB (`WilcomEmb`)

An OLE compound file. The design (`DesignDocument`) is encrypted and no open description or
implementation exists, so stitches are not read. The previews are: `TRUEVIEW_ICON`, a uint32 LE
length and a zlib stream of a JPEG (256×256 in the samples), and `DESIGN_ICON`, the same packing
of a 100×100 8-bit BMP. The picture is the TrueView preview, else the design icon. `Contents` is
packed the same way and holds design properties and colourway names, not stitches. Seen in the
samples from e1 to e2006: `\x05SummaryInformation`, `\x05WilcomDesignInformationDDD`, `AUX_INFO`,
`Contents`, `DESIGN_ICON`, `DesignDocument`, `TRUEVIEW_ICON` (the e4 sample has no `Contents`).

## Sources

* pyembroidery 1.5.1 readers and `TbfWriter.py` (MIT, rung 1), converted; also the oracle.
* libembroidery `format-tap.c` (zlib, rung 1) for the TAP writer's layout.
* EMB: the public samples themselves (EmbroidePy, MIT; Embroidermodder `Star.EMB`, zlib),
  inspected with olefile; no vendor software was analysed.
