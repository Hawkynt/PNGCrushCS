#!/bin/bash
# Writes the scalable .hevc streams beside this script and expected.txt, one line per stream and layer: name, layer,
# pictures, MD5 of all samples in output order (plane after plane, two bytes little-endian above 8 bits).
# double: 64x48 under 128x96. ratio: 70x50 under 106x76, 8 under 10 bits, reordered pictures, offset region.
# views.hevc is mv_nuh_layer_id.bit of the FFmpeg test suite, two views; views.mp4 is the same put into MP4 by FFmpeg.
# Its lines state what FFmpeg decodes. The base layer is the view it numbers 1.
# SHM: a build of SHM 12.4, https://vcgit.hhi.fraunhofer.de/jvet/SHM (bin/ and cfg/). MV: mv_nuh_layer_id.bit.
set -eu
cd "$(dirname "$0")"
: "${SHM:?the folder of SHM}" "${MV:?mv_nuh_layer_id.bit}"
w=$(mktemp -d "$HOME/tmp/shvc.XXXXXX"); trap 'rm -r "$w"' EXIT
src() { ffmpeg -v error -y -f lavfi -i "testsrc2=size=212x152:rate=25,rotate=0.03*n,scale=$2:flags=area" -frames:v 9 -pix_fmt "$3" -f rawvideo "$w/$1.yuv"; }
shm() { # name frames config small large depth options...
  local n=$1 f=$2 c=$3 s=$4 l=$5 d=$6; shift 6
  cp "$SHM/cfg/layers.cfg" "$w/$n.cfg"
  "$SHM/bin/TAppEncoderStatic" -c "$SHM/cfg/$c" -c "$w/$n.cfg" -f "$f" -b "$n.hevc" -o0 /dev/null -o1 /dev/null \
    --InputFile0="$w/$n-0.yuv" --InputFile1="$w/$n-1.yuv" --FrameRate0=25 --FrameRate1=25 --InputBitDepth0=8 --InputBitDepth1="$d" --InternalBitDepth0=8 --InternalBitDepth1="$d" \
    --SourceWidth0="${s%x*}" --SourceHeight0="${s#*x}" --SourceWidth1="${l%x*}" --SourceHeight1="${l#*x}" --RepFormatIdx0=0 --RepFormatIdx1=1 \
    --IntraPeriod0=16 --IntraPeriod1=16 --ConformanceMode0=1 --ConformanceMode1=1 --LayerPTLIndex0=1 --LayerPTLIndex1=2 --Level0=3 --Level1=3 --Level2=3 \
    --QP0=32 --QP1=32 "$@" > "$w/$n.log" 2>&1 || { tail -5 "$w/$n.log"; echo "failed: $n"; exit 1; }
}
src double-0 64x48 yuv420p; src double-1 128x96 yuv420p
src ratio-0 70x50 yuv420p; src ratio-1 106x76 yuv420p10le
shm double 4 encoder_lowdelay_scalable.cfg 64x48 128x96 8 &
shm ratio 9 encoder_randomaccess_scalable_8_10.cfg 70x50 106x76 10 \
  --NumRefLocationOffsets1=1 --RefLocationOffsetLayerId1=0 --ScaledRefLayerOffsetPresentFlag1=1 --ScaledRefLayerLeftOffset1=2 --RefRegionOffsetPresentFlag1=1 --RefRegionBottomOffset1=3 &
wait
for n in double ratio; do
  for o in 0 1; do
    "$SHM/bin/TAppDecoderStatic" -b $n.hevc -ls 2 -olsidx $o "-o$o" "$w/$n$o.out" > "$w/$n$o.log" 2>&1
    grep -q "MISMATCH" "$w/$n$o.log" && echo "$n: picture hash differs"
    d=$([ $n$o = ratio1 ] && echo 2 || echo 1); z=$(case $n$o in double0) echo 4608;; double1) echo 18432;; ratio0) echo 5250;; ratio1) echo 12084;; esac)
    echo "$n $o $(($(stat -c %s "$w/$n$o.out") / z / d)) $(md5sum < "$w/$n$o.out" | cut -d' ' -f1)"
  done
done > expected.txt
cp "$MV" views.hevc
ffmpeg -v error -y -i views.hevc -c copy -tag:v hev1 -movflags +faststart views.mp4
for v in 0 1; do
  ffmpeg -v error -y -i views.hevc -map "0:v:0:view:$((1 - v))" -f rawvideo "$w/v$v.out"
  echo "views $v $(($(stat -c %s "$w/v$v.out") / 24576)) $(md5sum < "$w/v$v.out" | cut -d' ' -f1)"
done >> expected.txt
