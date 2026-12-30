Photoshop brushes and what other tools make of them.

photoshop_dynamics.abr
  Exported by Adobe Photoshop 2026, from the tests of abrkit (https://github.com/focale-editor/abrkit, MIT), whose
  NOTICE.txt calls it a self-authored fixture without content of others.
version-*.abr, one-bit.abr, sixteen-bit*.abr
  Made by make_fixtures.py.
written.abr
  Written by this package; the test TheWriter_StillWritesWhatGimpRead makes it again in the folder ABR_WRITTEN names.
gimp.tsv
  What GIMP 3.2.8 makes of these, by capture_oracle.py. It refuses versions 7 and 9, one bit a pixel and packed samples
  of 16 bits, and takes the bytes of unpacked ones in the wrong order, so sixteen-bit.abr is left out here.
ag-psd.tsv
  What ag-psd (26 December 2026) makes of the rest, by capture_ag_psd.js. No tool at hand reads one-bit.abr; what it holds is
  spelled out in the test ABitThatIsSet_Paints.
samples.tsv
  17 real files that are not kept here: the 12 of https://sembiance.com/fileFormatSamples/image/adobeBrush/ (dex/), one of
  Krita's libs/brush/tests/data (krita/), and those with tips of the tests of ag-psd and abrkit (ag/). ABR_SAMPLES names
  the folder that has them. Each line: file, tips, the SHA-256 of a line "width, height, SHA-256 of the paint" for each
  tip, on which GIMP and ag-psd agree, and whether the file is the same when written again ("same") or Photoshop packed
  its tips in tiles ("tiles").
