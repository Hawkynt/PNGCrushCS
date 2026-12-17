# Apple QuickTake 100/150 (.qtk) — reader contract

Issue #605, read-only (the issue's writing scope explicitly excludes a writer).

## Container and sensor

* Identify by ASCII `qktk` (100) or `qktn` (150), with the latter's version bytes 4 and 5 zero. QuickTake 200 is not the 150 and is refused.
* Read the big-endian height and width at offsets 544 and 546. The two camera modes are 640×480 and 320×240. Portrait headers transpose these fields; the sensor remains in landscape order. The data begins at 738 if the big-endian word at 552 is 30, otherwise at 736. These rules follow dcraw/LibRaw and are confirmed against the headers of TEST100.QTK and TEST150.QTK.
* Decode an MSB-first bitstream. QT100 first predicts green photosites with weighted neighbours and 4-bit residual indices, then the red/blue sites with adaptive 2-bit residual indices. Reconstruct the chroma sites using adjacent greens, then apply the fixed 256-entry linearisation curve (10-bit result).
* QT150 uses the Kodak RADC codec: each four-row group starts with three six-bit nonzero multipliers. Each of three planes restores scaled predictor history, then decodes context-selected prefix codes, absolute samples or predictor runs, scanning pairs right to left. The green plane has two passes; other planes one. Interleave the samples in GRBG order, reconstruct chroma with adjacent greens and apply the piecewise linear Kodak curve (14-bit result). The shared codec operates on an MSB-first payload independently of the QTK header, so Kodak readers can reuse it.
* Return unscaled sensor samples in CameraRawSensor, with GRBG CFA (1,0,2,1), zero black and white 1023/16383. Render the picture through the existing SensorRenderer. Header-only ImageInfo describes the rendered RGB24 image.
* Refuse invalid dimensions, corrupt header, zero RADC multipliers, truncated symbols or compressed data. Bound allocations by the known geometry.
* Do not claim a writer. The camera serial protocol transfers a separate 80×60 thumbnail (2400 bytes), but neither the two cited QTK sample headers nor dcraw identifies an embedded thumbnail location. Do not treat arbitrary header bytes or sensor-derived previews as embedded thumbnails; this portion needs further format evidence.

## Behaviour and tests

* Given either valid signature and a supported header, when detecting or reading image info, then the registered reader reports the mode without decoding the payload.
* Given a constructed QT100 stream or QT150 stream, when decoded, then the sensor values match known predictor/linearisation results and the rendered image has the expected geometry.
* Given an externally supplied real corpus, when compared with LibRaw's unprocessed_raw -T, then every sensor sample and the dimensions agree.
* Given unrelated BMP, PNG, JPEG, unsupported version, invalid dimensions or truncated/corrupt payload, when passed to the reader, then it refuses.
* Given a QTK file, when converting through the registry/viewer, then the picture can be written to ordinary image formats, but QTK is not a write target.

## Provenance

Rung 1: Dave Coffin, dcraw 9.28, non-Foveon code explicitly free for all uses: https://github.com/ImageMagick/dcraw/blob/main/dcraw.c (quicktake_100_load_raw, kodak_radc_load_raw, identify). Cross-check behavior and corruption guards with https://github.com/LibRaw/LibRaw/blob/master/src/decoders/kodak_decoders.cpp and https://github.com/LibRaw/LibRaw/blob/master/src/metadata/identify.cpp (LGPL-2.1 or CDDL-1.0).
Header signature: https://github.com/file/file/blob/master/magic/Magdir/images.
Camera thumbnail transfer (not file layout): https://github.com/gphoto/libgphoto2/blob/master/camlibs/quicktake1x0/qtk-thumbnail-decoder.c.
Corpus (external, not redistributed): https://github.com/colinleroy/a2tools/tree/master/src/quicktake/tests — set CAMERA_RAW_CORPUS to the downloaded folder. Oracle: unprocessed_raw -T.
