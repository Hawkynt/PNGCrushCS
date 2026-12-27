4x6.psf, 4x6.psfu
  From https://github.com/robhagemans/monobit, tests/fonts, the second with a Unicode table.
  Markus Kuhn's 4x6 font, https://www.cl.cam.ac.uk/~mgk25/ucs-fonts.html, in the public domain.

deark-sheets.tsv
  What Deark (https://github.com/jsummers/deark, module psf) draws of 4x6.psf and of every PSF font
  the kbd package installs. The fonts of kbd carry their own licences and are not copied here.
  Columns: SHA-256 of the unpacked font; name; glyph width, height and count; SHA-256 of the glyph
  sheet, sixteen glyphs to a row in stored order, one byte a pixel, 1 for ink.
  Deark was run with -opt font:tounicode=0 -opt font:noaliases -opt font:charsperrow=16, and its
  grid lines and labels were cut away.
