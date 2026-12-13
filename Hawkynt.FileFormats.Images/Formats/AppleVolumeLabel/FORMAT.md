# Apple Volume Label

Sourcing rung 1: [reference source](https://github.com/jwilk-mirrors/netpbm/blob/trunk/converter/ppm/ppmtoapplevol.c) (permissive Netpbm notice) and [additional reference](https://refit.sourceforge.net/info/vollabel.html).

rEFIt documents version 1, 16-bit big-endian width, fixed height 12 and a Macintosh palette byte per pixel. The 16 grayscale codes are the published table; all other codes render white, as specified by rEFIt and implemented by Deark. Native codes are preserved on rewrite. Authoring rounds grayscale to the nearest of the 16 shades. Netpbm's writer limits width to 255 but the documented 16-bit field supports 65535. Modern .disk_label_2x is outside this classic-format issue and is not claimed. All six files of the [sample corpus](https://sembiance.com/fileFormatSamples/image/appleVolumeLabelImage/) (widths 32 to 88) decode pixel-identically to Deark 1.7.3 and rewrite byte-identically, and Deark reads the writer's output back pixel for pixel. Set APPLEVOLUMELABEL_CORPUS to the downloaded directory to run that comparison (`AppleVolumeLabelOracleTests`).

No `[VerifiedBy]` claim yet because `WriterOracleTests` has no Deark runner. No external runtime dependencies.
