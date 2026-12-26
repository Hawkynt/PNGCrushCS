# STJ stereoscopic image

Issue #618. A stereo pair stored side by side in one baseline JPEG, marked by an APP5 segment. Read
and write.

## Sources

- Rung 4: the dexvert sample corpus ([stjStereoscopic](https://sembiance.com/fileFormatSamples/image/stjStereoscopic/))
  and its catalogue entry; the layout below was read from those files. No specification or open
  implementation is known; Konvertor (closed) is the only known reader.

## Layout

A JFIF baseline JPEG (`FF D8 FF E0 … JFIF`) followed directly by

```
FF E5 00 08 33 44 70 69 63 00      APP5, length 8, "3Dpic" NUL
```

then the usual tables, frame and scan. The samples also carry a COM segment `copy="NO"`, kept as
stored but not interpreted. The picture holds the left view in its left half and the right view in its
right half; both samples are 3600x2664 (two 1800x2664 views, not squeezed).

## Mapping

- Page 0: the whole side-by-side picture (Rgb24).
- Page 1 / 2: the left and right half as stored; with an odd width the middle column goes to the right
  view.
- `FromRawImage` stores a picture that already holds the pair; `FromStereoPair(left, right)` puts two
  views of one size side by side. Both encode a baseline 4:4:4 JPEG at quality 90 and insert the APP5
  segment after APP0, where the samples have it.
- `ToBytes` of a read file returns its bytes unchanged.

## Detection

The JPEG's segments are walked from SOI up to the first frame or scan header; only an APP5 whose
payload starts with `3Dpic\0` claims the file, at priority 50 (before plain JPEG). A plain JPEG, or one
carrying the marker after its frame header, stays a JPEG.

## Refused

- No APP5 `3Dpic` segment before the frame header, no frame header, a JPEG the decoder rejects.

## Unverified

- Both samples hold two different photographs rather than a matching stereo pair; whether files from
  other writers (e.g. squeezed pairs for 3D phones) exist was not established.
- Konvertor was not run (Windows GUI only).

## Verification

The two dexvert samples (not committed; local `STJ_SAMPLES`) are detected by content and decode within
a mean absolute difference below 1 of libjpeg's `djpeg`.
