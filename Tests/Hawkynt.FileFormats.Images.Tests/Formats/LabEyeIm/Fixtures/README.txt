hopper.im is Pillow's, from Pillow 13.0.0 Tests/images (https://github.com/python-pillow/Pillow),
MIT-CMU licence; see THIRD-PARTY-NOTICE.Pillow.txt beside the reader.
make_fixtures.py makes pil-*.im with Pillow 13.0.0 and lays out the others by hand as Pillow's
reader expects them. written-*.im are what LabEyeImTests.cs writes (UPDATE_IM_WRITTEN names a
folder to write them to anew).

expected.tsv is what Pillow 13.0.0 reads from all of them but b4.im, captured with
capture_oracle.py. Pillow cannot read b4.im: with a coloured lookup table it reads the 4-bit
indices as bytes and finds the file too short.

IM is deprecated in Pillow 13 and removed in Pillow 15; run the scripts with a Pillow below 15.
