#!/bin/bash
# Writes the AV2 streams beside this script and expected.txt, one line per stream: name, pictures, MD5 of all samples
# in output order as avmdec writes them (plane after plane, two bytes little-endian above 8 bits, luma only for
# monochrome).
# AVM: a build of AVM 1.0.0, https://github.com/AOMediaCodec/avm (avmenc, avmdec, scalable_encoder).
# FORCED: avmenc of the same sources with force.patch; the variables AVH_* make it use tools it hardly ever chooses:
# global motion (GM), inter-intra blocks (II), quantiser offsets (DQ), matrices of its own (QM), motion sampled at every
# second place (STEP), whole-sample motion (INT). Also needs ffmpeg.
set -eu
cd "$(dirname "$0")"
: "${AVM:?the folder of avmenc and avmdec}" "${FORCED:?avmenc built with force.patch}"
w=$(mktemp -d "$HOME/tmp/av2.XXXXXX"); trap 'rm -r "$w"' EXIT
turn="testsrc2=size=160x160:rate=25,rotate=0.05*n:ow=128:oh=104,noise=alls=6:allf=t"
src() { ffmpeg -v error -y -f lavfi -i "$2" -frames:v "$4" -pix_fmt "$3" -strict -1 "$w/$1.y4m"; }
src turn "$turn" yuv420p 9
src turn422 "$turn" yuv422p10le 4
src screen "testsrc=size=98x66:rate=25,scroll=h=0.0408" yuv444p 4
src gray "testsrc2=size=70x50:rate=25,noise=alls=12:allf=t" yuv420p 4
ffmpeg -v error -y -f lavfi -i testsrc2=size=32x24:rate=25 -frames:v 1 -pix_fmt gbrp -f rawvideo "$w/rgb.yuv"
ffmpeg -v error -y -f lavfi -i testsrc2=size=32x24:rate=25 -frames:v 1 -vf format=gbrp,format=rgb24 -f rawvideo rgb.raw
ffmpeg -v error -y -f lavfi -i "$turn" -frames:v 4 -pix_fmt yuv420p -f rawvideo "$w/layers.yuv"
enc() { # name source frames options...
  local n=$1 s=$2 f=$3; shift 3
  "${ENC:-$AVM/avmenc}" --obu -y -q --threads=1 --cpu-used=5 --limit="$f" "$@" -o "$n.obu" "$w/$s" > "$w/$n.log" 2>&1 || { tail -3 "$w/$n.log"; echo "failed: $n"; }
}
low="--lag-in-frames=0"
deep="--bit-depth=10 --input-bit-depth=10"
enc random turn.y4m 9 --qp=150 --lag-in-frames=9 &
enc lowdelay turn.y4m 4 --qp=170 $low --sb-size=64 --enable-qm=1 --qm-min=2 --qm-max=9 &
enc chroma422 turn422.y4m 4 --qp=170 $low --i422 $deep --film-grain-test=10 &
enc screen screen.y4m 4 --qp=130 $low --i444 --tune-content=screen &
enc mono gray.y4m 4 --qp=70 $low --monochrome &
enc tiles turn.y4m 3 --qp=170 $low --sb-size=64 --tile-columns=1 --tile-rows=1 --num-tile-groups=2 --disable-loopfilters-across-tiles=1 &
enc resized turn.y4m 4 --qp=170 $low --resize-mode=1 --resize-denominator=12 --resize-kf-denominator=10 &
wait
enc still gray.y4m 1 --qp=120 --full-still-picture-hdr &
enc rgb rgb.yuv 1 --width=32 --height=24 --i444 --lossless=1 --matrix-coefficients=identity --full-still-picture-hdr &
"$AVM/scalable_encoder" 128 104 "$w/layers.yuv" layers.obu 4 2 2 0 0 0 30 > "$w/layers.log" &
AVH_GM=3 ENC=$FORCED enc global turn.y4m 4 --qp=170 $low --enable-global-motion=1 &
AVH_II=1 ENC=$FORCED enc interintra turn.y4m 4 --qp=170 $low &
AVH_DQ=1 AVH_QM=1 ENC=$FORCED enc quantiser turn.y4m 3 --qp=160 $low --enable-qm=1 &
wait
# The second stream in the containers avmenc writes.
for e in ivf webm; do "$AVM/avmenc" --$e -y -q --threads=1 --cpu-used=5 --limit=4 --qp=170 $low --sb-size=64 --enable-qm=1 --qm-min=2 --qm-max=9 -o lowdelay.$e "$w/turn.y4m" > /dev/null 2>&1 & done
wait
: > expected.txt
for f in *.obu; do
  n=${f%.obu}
  "$AVM/avmdec" --rawvideo --summary -o "$w/a.yuv" "$f" > "$w/$n.dec" 2>&1 || { echo "avmdec cannot decode $n"; continue; }
  count=$(tr '\r' '\n' < "$w/$n.dec" | sed -n 's,.*/\([0-9]*\) showed frames.*,\1,p' | tail -1)
  # avmdec writes both layers, one after the other; a film shows the higher one.
  if [ "$n" = layers ]; then
    mv "$w/a.yuv" "$w/both.yuv"; count=4
    for i in 0 1 2 3; do tail -c +$((i * 24960 + 4993)) "$w/both.yuv" | head -c 19968; done > "$w/a.yuv"
  fi
  echo "$n $count $(md5sum < "$w/a.yuv" | cut -d' ' -f1)" >> expected.txt
done
