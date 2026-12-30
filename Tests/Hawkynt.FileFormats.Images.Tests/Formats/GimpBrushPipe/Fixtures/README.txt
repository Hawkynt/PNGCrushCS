GIMP brush pipes and what GIMP makes of them.

confetti.gih, Chalk-03.gih, Pencil-03.gih
  From GIMP's own data (https://github.com/GNOME/gimp-data, brushes/), which its LICENSE asks to be CC0 or
  equivalent. confetti.gih is among the older files, whose licence it says cannot be stated for certain.
gimp-grey.gih, gimp-color.gih
  Written by the export of GIMP 3.2.8, cut out of a grid and in two dimensions, and from layers in colour.
  This GIMP writes "placement:(null)" when it is not run with its dialog.
mask-and-pattern.gih, version-1.gih, cinepaint.gih, three-dimensions.gih
  Made by make_fixtures.py: the forms GIMP reads but no longer writes.
written-*.gih
  Written by this package; the test TheWriter_StillWritesWhatGimpRead makes them again in the folder that
  GIH_WRITTEN names.
expected.tsv
  What GIMP 3.2.8 opens each of these as, by capture_oracle.py.
samples.tsv
  The same for 40 real pipes that are not kept here: the 26 of gimp-data (data/), the 11 of
  https://sembiance.com/fileFormatSamples/image/gimpAnimatedBrush/ (dex/) and the 3 of Krita's libs/brush/tests/data
  (krita/). GIH_SAMPLES names the folder that has them. Each line: file, brushes, name, spacing, and the SHA-256 of
  the file's lines of brushes as capture_oracle.py writes them, without the file name.
