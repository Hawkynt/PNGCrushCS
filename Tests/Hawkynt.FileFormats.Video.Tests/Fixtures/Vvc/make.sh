#!/bin/bash
# Writes the .vvc streams beside this script and expected.txt, one line per stream: name, pictures, MD5 of all
# samples in output order (plane after plane, two bytes little-endian above 8 bits, luma only for monochrome).
# VTM and VVdeC must agree on a stream before it is listed; VTM alone speaks for what VVdeC refuses.
# layers.vvc is ILRPL_A_2 of the JVET conformance streams: two layers. VTM 24.0 refuses it, so the line for
# its higher layer states the MD5 published with the stream.
# rgb.vvc has no line, VTM refusing what it calls a wrong matrix; its picture is rgb.raw.
# VTM: a build of https://vcgit.hhi.fraunhofer.de/jvet/VVCSoftware_VTM (bin/ and cfg/). Also needs ffmpeg, vvencFFapp, vvdecapp.
set -eu
cd "$(dirname "$0")"
: "${VTM:?the folder of VTM}" "${VVENC:?vvencFFapp}" "${VVDEC:?vvdecapp}"
w=$(mktemp -d "$HOME/tmp/vvc.XXXXXX"); trap 'rm -r "$w"' EXIT
# A picture that turns and grows, so that affine blocks, refinement and geometric partitions pay off.
turn="testsrc2=size=160x160:rate=25,rotate=0.05*n:ow=128:oh=104,noise=alls=6:allf=t"
src() { ffmpeg -v error -y -f lavfi -i "$2" -frames:v "$4" -pix_fmt "$3" -strict -1 -f rawvideo "$w/$1.yuv"; }
src turn "$turn" yuv420p10le 17
src turn8 "$turn" yuv420p 4
src turn422 "$turn" yuv422p12le 3
src screen "testsrc=size=96x64:rate=25" yuv444p 4
src gray "testsrc2=size=70x50:rate=25" gray 5
src rgb "testsrc2=size=32x24:rate=25" gbrp 1
ffmpeg -v error -y -f lavfi -i testsrc2=size=32x24:rate=25 -frames:v 1 -vf format=gbrp,format=rgb24 -f rawvideo rgb.raw
vtm() { # name source size frames config options...
  local n=$1 s=$2 z=$3 f=$4 c=$5; shift 5
  "$VTM/bin/EncoderAppStatic" -c "$VTM/cfg/$c" -i "$w/$s.yuv" -wdt "${z%x*}" -hgt "${z#*x}" -fr 25 -f "$f" --ConformanceWindowMode=1 \
    -b "$n.vvc" -o /dev/null --SEIDecodedPictureHash=0 "$@" > "$w/$n.log" 2>&1 || { tail -3 "$w/$n.log"; echo "failed: $n"; } &
}
ra=encoder_randomaccess_vtm.cfg; ld=encoder_lowdelay_vtm.cfg; ai=encoder_intra_vtm.cfg; c="$VTM/cfg"
small="--MaxBTLumaISlice=32 --MaxTTLumaISlice=32 --MaxBTNonISlice=32 --MaxTTNonISlice=32 --MaxBTChromaISlice=32 --MaxTTChromaISlice=32"
vtm random turn 128x104 9 $ra -q 34 --InputBitDepth=10 --IntraPeriod=32
vtm lowdelay turn8 128x104 4 $ld -q 36 --InputBitDepth=8 --InternalBitDepth=8 --CTUSize=64 --MaxBTNonISlice=64 --MaxTTNonISlice=64 --WeightedPredP=1 --WeightedPredB=1 -c "$c/scaling_list/sample_scaling_list.cfg" --ScalingListFile="$c/scaling_list/sample_scaling_list_file.txt"
vtm tiles turn8 128x104 3 $ld -q 38 --InputBitDepth=8 --CTUSize=32 --Log2MaxTbSize=5 $small --EnablePicPartitioning=1 --TileColumnWidthArray=2 --TileRowHeightArray=2 --RasterScanSlices=1 --RasterSliceSizes=1 --WaveFrontSynchro=1 --DisableLoopFilterAcrossTiles=1
vtm chroma422 turn422 128x104 3 $ra -q 34 --InputBitDepth=12 --InternalBitDepth=12 --InputChromaFormat=422 --Profile=main_12_444 --IntraPeriod=32
# The palette stays off: with it VTM 24.0 stops in its own encoder.
vtm screen screen 96x64 4 $ld -q 30 --InputBitDepth=8 --InputChromaFormat=444 --Profile=main_10_444 -c "$c/per-class/classSCC.cfg" --PLT=0
vtm mono gray 70x50 5 $ld -q 34 --InputBitDepth=8 --InputChromaFormat=400 --Profile=main_10
vtm rgb rgb 32x24 1 $ai --InputBitDepth=8 --InternalBitDepth=8 --InputChromaFormat=444 --Profile=main_10_444 -c "$c/lossless/lossless.cfg" -c "$c/lossless/losslessRGB.cfg" --PLT=0 --InputColourSpaceConvert=UNCHANGED --VuiParametersPresent=1 --ColourDescriptionPresent=1 --MatrixCoefficients=9 --ColourPrimaries=1 --TransferCharacteristics=13 --VideoFullRange=1
vtm resized turn 128x104 7 $ld -q 36 --InputBitDepth=10 -c "$c/rpr/scale2.0x.cfg" --FractionNumFrames=1 --SwitchPocPeriod=2
"$VVENC" -i "$w/turn.yuv" -s 128x104 --InputBitDepth 10 --InternalBitDepth 10 -fr 25 -f 17 --preset slow -q 36 --Threads 1 -b vvenc.vvc > "$w/vvenc.log" 2>&1 || echo "failed: vvenc" &
wait
# VTM 24.0 refuses to write matrix 0 (identity) for 4:4:4, the one format it is allowed in, so it is put in afterwards.
python3 - rgb.vvc <<'PY'
import sys
data = open(sys.argv[1], 'rb').read()
bits = ''.join(f'{b:08b}' for b in data)
old, new = ('00000001' '00001101' + m + '1' for m in ('00001001', '00000000'))
assert bits.count(old) == 1
bits = bits.replace(old, new)
open(sys.argv[1], 'wb').write(bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8)))
PY
# The first stream as other programs pack it, one time stamp per picture in decoding order.
ffmpeg -v error -y -i lowdelay.vvc -c copy -bitexact "$w/plain.mp4" 2> /dev/null
for e in mp4 mkv ts; do ffmpeg -v error -y -i "$w/plain.mp4" -c copy -bitexact -bsf:v setts=pts=N*40:dts=N*40:time_base=1/1000 lowdelay.$e; done
: > expected.txt
for f in *.vvc; do
  n=${f%.vvc}
  if [ "$n" = layers ]; then echo "layers 5 11c409b19b9e68b534ae39ac372c91bc" >> expected.txt; continue; fi
  "$VTM/bin/DecoderAppStatic" -b "$f" -d 0 -o "$w/a.yuv" > "$w/$n.dec" 2>&1 || { echo "VTM cannot decode $n"; continue; }
  if "$VVDEC" -b "$f" -o "$w/b.yuv" > /dev/null 2>&1; then cmp "$w/a.yuv" "$w/b.yuv"; else echo "VTM alone: $n"; fi
  echo "$n $(grep -c '^POC' "$w/$n.dec") $(md5sum < "$w/a.yuv" | cut -d' ' -f1)" >> expected.txt
done
