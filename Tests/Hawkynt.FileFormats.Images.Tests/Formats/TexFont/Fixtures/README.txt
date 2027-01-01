Made with Metafont 2.71828182 and gftopk 2.4 of TeX Live 2026 (Arch Linux texlive-bin 2026.0-4).

shapes.mf, shapes.600gf, shapes.600pk
  A font drawn for these tests: runs, repeated and blank rows, a glyph kept as bits, one without pixels, one left of and below
  the origin, two with one code modulo 256, one that moves the pen by parts of a pixel and up, measures without a glyph, texts
  and numbers for other programs.
  mf '\input shapes'
  gftopk shapes.600gf shapes.600pk

cmr10.600gf, cmr10.600pk
  Computer Modern Roman 10 point by Donald E. Knuth for 600 dots to the inch. The fonts may be used and passed on freely; only a
  changed source needs another name. The source was not changed.
  mf '\mode:=ljfour; mode_setup; input cmr10'
  gftopk cmr10.600gf cmr10.600pk
