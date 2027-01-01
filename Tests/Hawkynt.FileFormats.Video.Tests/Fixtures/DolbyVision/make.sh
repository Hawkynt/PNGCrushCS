#!/bin/bash
# Writes the Dolby Vision films beside this script and NAME.rgb.gz: what libplacebo composes of them, interleaved RGB of 16
# bits, the lower byte first, picture after picture, with bilinear upsampling.
#   profile5.hevc  one layer, two kinds of metadata in turn, reordered pictures
#   fel.hevc       profile 7 in one track, the enhancement layer at half size and not empty, four kinds of metadata in turn
#   profile84.mkv  profile 8.4, metadata written again by FFmpeg; profile104.mp4 the same over AV1
# rpu.bin holds the metadata of all kinds found in real films, each behind a start code; fields.txt is what FFmpeg reads of it.
# The metadata comes from the test assets of dovi_tool, https://github.com/quietvoid/dovi_tool (MIT, notice in Codecs/DolbyVision).
# dovi-p5.mp4 and dovi-p7.mp4 (two tracks) are files of the FFmpeg test suite, fate-suite/mov.
# ASSETS: dovi_tool/assets/tests. FATE: fate-suite/mov. Needs ffmpeg with libplacebo, libx265 and libsvtav1, and their headers.
set -eu
cd "$(dirname "$0")"
: "${ASSETS:?the folder assets/tests of dovi_tool}" "${FATE:?the folder mov of the FFmpeg test suite}"
w=$(mktemp -d "$HOME/tmp/dovi.XXXXXX"); trap 'rm -r "$w"' EXIT
# CPPFLAGS may name a folder of Vulkan headers.
gcc -O2 ${CPPFLAGS:-} -o "$w/compose" compose.c $(pkg-config --cflags --libs libplacebo libavformat libavcodec libavutil)
gcc -O2 -o "$w/fields" fields.c $(pkg-config --cflags --libs libavformat libavcodec libavutil)
film() { # name size filter frames
  ffmpeg -v error -y -f lavfi -i "testsrc2=s=$2:r=24,$3" -frames:v "$4" -pix_fmt yuv420p10le -c:v libx265 -preset fast \
    -x265-params "bframes=2:b-adapt=0:aud=1:info=0:chromaloc=${5:-2}:log-level=none" "$w/$1.hevc"
}
both() { for p; do wait "$p"; done; }
film base 64x48 "rotate=0.05*n" 5 & p1=$!
film small 32x24 "rotate=0.1*n,hue=h=40,lutyuv=y=512+(val-512)/24:u=512+(val-512)/16:v=512+(val-512)/16" 5 & p2=$!
film film84 64x64 "rotate=0.05*n" 4 0 & both $p1 $p2 $!
a() { for n; do echo "$ASSETS/$n.bin"; done; }
python3 -I wrap.py profile5.hevc "$w/base.hevc" - $(a profile5-02 profile5 source_p5_to_p8_001_end_crc32)
python3 -I wrap.py fel.hevc "$w/base.hevc" "$w/small.hevc" $(a fel_orig poly_coef_int_logic fix_se_write eof_rpu)
python3 -I wrap.py "$w/84.hevc" "$w/film84.hevc" - $(a profile84)
tags="setparams=color_primaries=bt2020:color_trc=arib-std-b67:colorspace=bt2020nc:range=tv"
ffmpeg -v error -y -i "$w/84.hevc" -vf "$tags" -c:v libx265 -dolbyvision 1 -strict unofficial -x265-params \
  "bframes=2:b-adapt=0:vbv-maxrate=8000:vbv-bufsize=8000:info=0:log-level=none" -fflags +bitexact profile84.mkv & p1=$!
ffmpeg -v error -y -i "$w/84.hevc" -vf "$tags" -frames:v 2 -c:v libsvtav1 -preset 8 -dolbyvision 1 -strict unofficial -fflags +bitexact profile104.mp4 2> "$w/svt.log" & both $p1 $!
for f in profile5.hevc profile84.mkv profile104.mp4; do "$w/compose" $f - "$w/$f.rgb"; gzip -9nc "$w/$f.rgb" > "${f%.*}.rgb.gz"; done
"$w/compose" fel.hevc "$w/small.hevc" "$w/fel.rgb"; gzip -9nc "$w/fel.rgb" > fel.rgb.gz
# The first metadata of every asset but the one FFmpeg refuses, on a film of one grey picture each.
ffmpeg -v error -y -f lavfi -i "color=gray:s=64x64:r=24" -frames:v 64 -pix_fmt yuv420p10le -c:v libx265 -preset ultrafast \
  -x265-params "keyint=1:aud=1:log-level=none" "$w/grey.hevc"
mapfile -t assets < <(ls "$ASSETS"/*.bin | grep -v p8_001_end)
python3 -I wrap.py "$w/grey-rpu.hevc" "$w/grey.hevc" - "${assets[@]}"
python3 -I wrap.py --metadata rpu.bin "${assets[@]}"
"$w/fields" "$w/grey-rpu.hevc" 2> /dev/null | awk -v n="${#assets[@]}" '/^rpu/ && ++r > n { exit } { print }' > fields.txt
cp "$FATE/dovi-p5.mp4" "$FATE/dovi-p7.mp4" .
