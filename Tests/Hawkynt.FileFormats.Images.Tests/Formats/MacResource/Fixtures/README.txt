Resource forks of classic Mac OS, and what other tools make of them.

*.rsrc but written.rsrc
  Made by make_fixtures.py from noise, without anything of this package.
written.rsrc
  Written by this package; the test TheWriter_StillWritesWhatTheOraclesRead makes it again in the folder
  MAC_RESOURCE_WRITTEN names.
oracle.tsv
  What rsrcdump (https://github.com/jorio/rsrcdump, 29 December 2026) and deark 1.7.3 make of these, by
  capture_oracle.py; on every picture that both read they agree. The PICT 130 of pictures.rsrc draws a line, which
  rsrcdump leaves out; here such a picture is not shown at all. Neither tool draws patterns in black and white: what
  they hold is spelled out in the test PatternsInBlackAndWhite_AreTheBitsOfTheResource.
samples.tsv
  The files with pictures among those of https://sembiance.com/fileFormatSamples/ (archive/macBinary, archive/rsrc and
  archive/appleSingle), which are not kept here. Each line: file, its name there as part of an address, pictures, the SHA-256 of a line "type,
  number, index, width, height, SHA-256 of the RGBA pixels" for each. The digests are of what this package reads;
  rsrcdump and deark gave the same pixels for all of theirs. MAC_RESOURCE_SAMPLES names the folder that has the files.
