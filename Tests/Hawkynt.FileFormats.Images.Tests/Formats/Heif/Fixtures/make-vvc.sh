#!/bin/bash
# Writes the vvc_*.heif files beside this script and, as vvc_*.rgb, what libheif's heif-dec makes of them (RGB24).
# vvc_corpus.heif is vvc32.heif of libheif's fuzzing corpus (fuzzing/data/corpus, LGPL-3.0-or-later).
# HEIF: the bin folder of a libheif 1.23.7 built with -DWITH_VVENC=ON -DWITH_VVDEC=ON.
# VTM: a build of https://vcgit.hhi.fraunhofer.de/jvet/VVCSoftware_VTM (bin/ and cfg/). Also needs ffmpeg and vvencFFapp.
set -eu
cd "$(dirname "$0")"
: "${HEIF:?the bin folder of libheif}" "${VTM:?the folder of VTM}" "${VVENC:?vvencFFapp}"
w=$(mktemp -d "$HOME/tmp/vvic.XXXXXX"); trap 'rm -r "$w"' EXIT
# Colours that change slowly, so that the two ways of spreading halved chroma give nearly the same.
src() { # name WxH format frames
  local e=; [[ $3 == rgb24 ]] && e="-f image2 $w/$1-%d.png" || e="-f rawvideo $w/$1.yuv"
  ffmpeg -v error -y -f lavfi -i "color=size=$2:rate=25,format=gbrp,geq=r='60+X+4*N':g='200-Y':b='128+40*sin((X+Y)/20)'" \
    -frames:v "$4" -vf "scale=out_range=pc:out_color_matrix=bt709" -pix_fmt "$3" $e; }
src small 50x38 rgb24 1; src tiled 64x64 rgb24 1; src film 48x32 rgb24 5
src deep 50x38 yuv420p10le 1; src full 48x32 yuv444p10le 1
ffmpeg -v error -y -i "$w/small-1.png" -pix_fmt gray "$w/grey.png"
enc() { local n=$1; shift; "$HEIF/heif-enc" --vvc "$@" -o "vvc_$n.heif" > "$w/$n.log"; }
enc odd -q 80 "$w/small-1.png"
enc grid -q 80 --cut-tiles 32 "$w/tiled-1.png"
enc grey -q 80 "$w/grey.png"
enc seq -S -q 60 --timebase 10 "$w"/film-[1-5].png
# What heif-enc cannot write: 10 bits, 4:4:4 and the identity matrix (the stream of the Video tests).
"$VVENC" -i "$w/deep.yuv" -s 50x38 --InputBitDepth 10 --InternalBitDepth 10 --ConformanceWindowMode 1 -fr 25 -f 1 -q 24 --Threads 1 -b "$w/deep.vvc" > "$w/deep.log"
"$VTM/bin/EncoderAppStatic" -c "$VTM/cfg/encoder_intra_vtm.cfg" -i "$w/full.yuv" -wdt 48 -hgt 32 -fr 25 -f 1 -q 24 --InputBitDepth=10 \
  --InputChromaFormat=444 --Profile=main_10_444 -b "$w/full.vvc" -o /dev/null > "$w/full.log"
python3 -I vvc-item.py "$w/deep.vvc" vvc_deep.heif 50 38 10 1 1
python3 -I vvc-item.py "$w/full.vvc" vvc_444.heif 48 32 10 3 1
python3 -I vvc-item.py ../../../../Hawkynt.FileFormats.Video.Tests/Fixtures/Vvc/rgb.vvc vvc_rgb.heif 32 24 8 3 0
for f in vvc_*.heif; do
  n=${f%.heif}; s=; [[ $n == vvc_seq ]] && s=-S
  "$HEIF/heif-dec" $s "$f" "$w/$n.png" > /dev/null
  for p in $(ls -v "$w/$n".png "$w/$n"-*.png 2> /dev/null); do ffmpeg -v error -i "$p" -f rawvideo -pix_fmt rgb24 -; done > "$n.rgb"
done
