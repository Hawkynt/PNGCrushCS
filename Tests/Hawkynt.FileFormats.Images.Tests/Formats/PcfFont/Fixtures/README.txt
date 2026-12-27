symb08.pcf
  symb08.bdf of the BDF fixtures, compiled by bdftopcf 1.1.2 (https://gitlab.freedesktop.org/xorg/app/bdftopcf).
  Copyright 1984-1989, 1994 Adobe Systems Incorporated; copyright 1988, 1994 Digital Equipment Corporation.
  The licence is in the comments of symb08.bdf.

cursor.pcf.gz
  From https://gitlab.freedesktop.org/xorg/font/cursor-misc, as Arch Linux packages it in
  xorg-fonts-misc 1.0.4. The author calls these glyphs unencumbered. Every glyph has a size of its own.

symb08-layouts.tsv
  SHA-256 of what bdftopcf makes of symb08.bdf in other layouts, and which: bit order (l, m), byte order
  (L, M), row alignment and scan unit, as its options name them. Left out are the six layouts whose bytes
  are swapped in units larger than a row is aligned to, where bdftopcf writes past its buffer.

pcf-sheets.tsv
  The glyph sheets of 416 fonts: symb08.pcf, all 409 of Arch Linux' xorg-fonts-misc 1.0.4-2, cursor.pcf.gz
  among them, and the six of https://sembiance.com/fileFormatSamples/font/pcf/.
  Columns: SHA-256 of the file; name; width and height of a cell; number of glyphs; SHA-256 of the sheet,
  sixteen glyphs to a row in stored order, one byte a pixel, 1 for ink.
  FreeType drew them through freetype-py 2.5.1, every glyph by its index, whether or not a character
  reaches it.
