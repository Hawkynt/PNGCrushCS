#!/bin/bash
# Writes the .obu streams beside this script and expected.txt, one line per stream: name, pictures, MD5 of
# all samples (plane after plane, two bytes little-endian above 8 bits, luma only for monochrome).
# aomdec and dav1d must agree on a stream before it is listed. Needs ffmpeg, aomenc, aomdec, dav1d, SvtAv1EncApp.
set -eu
cd "$(dirname "$0")"
w=$(mktemp -d "$HOME/tmp/av1.XXXXXX"); trap 'rm -r "$w"' EXIT
src() { # name size pix_fmt frames filter
  ffmpeg -v error -y -f lavfi -i "$5=size=$2:rate=25" -frames:v "$4" -pix_fmt "$3" -strict -1 "$w/$1.y4m"
}
# A picture that turns and grows, so that warped, global and overlapped motion pay off.
turn="testsrc2=size=128x128:rate=25,rotate=0.06*n:ow=96:oh=80,scale=96:80,noise=alls=6:allf=t"
ffmpeg -v error -y -f lavfi -i "$turn" -frames:v 10 -pix_fmt yuv420p "$w/turn.y4m"
ffmpeg -v error -y -f lavfi -i "$turn" -frames:v 6 -pix_fmt yuv422p12le -strict -1 "$w/turn422.y4m"
ffmpeg -v error -y -f lavfi -i "$turn" -frames:v 6 -pix_fmt yuv420p10le -strict -1 "$w/turn10.y4m"
src screen 96x64 yuv444p 5 testsrc
src gray 70x50 gray 5 testsrc2
src small 50x38 yuv420p 4 testsrc2
aom() { local n=$1 i=$2; shift 2; aomenc --quiet --obu --cpu-used=0 --threads=1 --passes=2 --lag-in-frames=8 -o "$n.obu" "$w/$i.y4m" "$@" > /dev/null & }
aom inter turn --end-usage=q --cq-level=40 --enable-tx64=1
aom grain10 turn10 --end-usage=q --cq-level=44 --film-grain-test=4 --profile=0
ffmpeg -v error -y -i "$w/turn422.y4m" -c:v libaom-av1 -crf 48 -cpu-used 1 -g 100 -f obu high422.obu &
aom screen444 screen --profile=1 --tune-content=screen --end-usage=q --cq-level=30
aom superres turn --superres-mode=1 --superres-denominator=13 --superres-kf-denominator=11 --end-usage=q --cq-level=44
aom resized turn --resize-mode=1 --resize-denominator=12 --end-usage=q --cq-level=44
aom mono gray --monochrome --end-usage=q --cq-level=40
aom lossless small --lossless=1
aom qmatrix turn --enable-qm=1 --qm-min=2 --qm-max=9 --deltaq-mode=1 --aq-mode=1 --end-usage=q --cq-level=50 --error-resilient=1 --tile-columns=0
aom realtime turn --rt --cpu-used=7 --passes=1 --lag-in-frames=0 --end-usage=cbr --target-bitrate=60 --aq-mode=3
wait
SvtAv1EncApp -i "$w/turn10.y4m" -b "$w/svt.ivf" --preset 0 --rc 0 --crf 45 --film-grain 12 --enable-overlays 1 > /dev/null 2>&1
ffmpeg -v error -y -i "$w/svt.ivf" -c copy -f obu svt.obu
# Lossless RGB, coded as green, blue and red with the identity matrix, and the picture itself.
ffmpeg -v error -y -f lavfi -i testsrc2=size=32x24 -frames:v 1 -pix_fmt gbrp -c:v libaom-av1 -crf 0 -aom-params lossless=1 -f obu rgb.obu
ffmpeg -v error -y -f lavfi -i testsrc2=size=32x24 -frames:v 1 -vf format=gbrp,format=rgb24 -f rawvideo rgb.raw
for e in mp4 mkv; do ffmpeg -v error -y -fflags +genpts -r 25 -i inter.obu -c copy -bitexact inter.$e; done
: > expected.txt
for f in *.obu; do
  aomdec --rawvideo -o "$w/a" "$f"; dav1d -q -i "$f" -o "$w/d.yuv"
  cmp "$w/a" "$w/d.yuv"
  n=$(ffprobe -v error -count_frames -show_entries stream=nb_read_frames -of csv=p=0 "$f" | tr -d ',')
  echo "${f%.obu} $n $(md5sum < "$w/a" | cut -d' ' -f1)" >> expected.txt
done
