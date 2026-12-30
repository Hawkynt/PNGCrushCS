# Philips PAR/REC (`.PAR` + `.REC`)

Issue #736. Read and write. A text header (`.PAR`) and the pixels in a file beside it (`.REC`).

## Provenance

- **Rung 1, converted:** nibabel `nibabel/parrec.py` (MIT): splitting the header (`_split_header`), the general
  information line pattern, the image line columns of V4, V4.1 and V4.2 (`image_def_dtds`), the scalings
  (`get_data_scaling`) and the lax slice order with truncated volumes dropped (`_lax_sort_order`,
  `vol_numbers`, `vol_is_full`). See `THIRD-PARTY-NOTICE.nibabel.txt`.
- The scaling formulas are also in every PAR file's own "PIXEL VALUES" comment.
- **Oracle:** nibabel 5.5 (`PARRECHeader`, `parrec.load(..., permit_truncated=True)`).
  `Tests/.../ParRec/Fixtures/expected.tsv` holds what it reads from the fixtures (nibabel's own test files) and
  from the files written here.

## PAR

Lines in order: comments (`#`), one of them ending in `image export tool <version>`; general information lines
`.  key : value`; more comments (the column definitions); the image lines, one a slice, until the next comment;
the trailer comment. Blank lines are skipped. Lines end in CR LF.

Image line columns used here (from 0): 0 slice number, 1 echo, 2 dynamic, 3 cardiac phase, 4 image type,
6 index in REC file, 7 pixel bits, 9–10 recon resolution, 11 rescale intercept (RI), 12 rescale slope (RS),
13 scale slope (SS), 22 slice thickness, 23 gap, 25 slice orientation, 28–29 pixel spacing, 30 echo time,
33 b-factor. V4 has 41 columns, V4.1 48, V4.2 49. Other versions are refused.

## REC

Every slice width × height pixels of 8, 16 or 32 bits, little-endian, unsigned. A slice starts at its
`index in REC file` × its size when those indices are a permutation of the slices, else at its line's place.
nibabel always takes the line's place; the two agree for every fixture with a REC file.

## Scaling

PV is the stored number. DV = PV × RS + RI (what the console shows; nibabel's default). FP = DV / (RS × SS).

## Order

A slice's volume number is how many times its slice number came before it. A volume is full when it holds
every slice number from 1 to "Max. number of slices/locations". Slices are sorted full volumes first, then by
volume number, then slice number; slices beyond (number of slice numbers × number of full volumes) are dropped.

## Writing

The header and trailer lines as read, every image line as read while its values are unchanged. A picture becomes
one V4.2 slice of 8 or 16 bits with a header nibabel reads; numbers that do not fit 16 unsigned bits are spread
over them with the RS and RI that undo it. The REC file is written beside the PAR file, its extension in the
PAR file's case.

## Pictures

Every slice in the order above, showing DV, as `ScientificVolume/VolumeSamples` describes.
