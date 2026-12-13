# Apple Volume Label

Sourcing rung 1: [reference source](https://github.com/jwilk-mirrors/netpbm/blob/trunk/converter/ppm/ppmtoapplevol.c) (permissive Netpbm notice) and [additional reference](https://refit.sourceforge.net/info/vollabel.html).

rEFIt documents version 1, 16-bit big-endian width, fixed height 12 and a Macintosh palette byte per pixel. The 16 grayscale codes are the published table; all other codes render white, as specified by rEFIt and implemented by Deark. Native codes are preserved on rewrite. Authoring rounds grayscale to the nearest of the 16 shades. Netpbm's writer limits width to 255 but the documented 16-bit field supports 65535. Modern .disk_label_2x is outside this classic-format issue and is not claimed. No real sample corpus is identified; generate reference files with ppmtoapplevol and compare with Deark.

No VerifiedBy claim is made until the independent tool has actually read the writer's output. No external runtime dependencies.
