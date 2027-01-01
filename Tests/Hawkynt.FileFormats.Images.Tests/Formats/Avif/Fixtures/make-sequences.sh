#!/bin/bash
# Writes the sequences with alpha, the transformed still and, beside each, what another decoder made of
# it: avifdec (16 bits, rounded to 8) for the sequences, libheif's heif-dec for the still. RGBA, frame after frame.
# Needs ImageMagick, avifenc and avifdec 1.4.2, ffmpeg with libaom, heif-dec 1.23.7.
set -eu
cd "$(dirname "$0")"
w=$(mktemp -d "$HOME/tmp/avis.XXXXXX"); trap 'rm -r "$w"' EXIT
for i in 0 1 2; do
  magick -size 24x16 -seed $((i + 7)) plasma:red-blue \( -size 24x16 gradient:white-black -rotate $((i * 180)) \) \
    -alpha off -compose CopyOpacity -composite -depth 8 PNG32:"$w/$i.png"
done
# A TIFF stream with one entry, Software = "avf".
printf 'II*\0\10\0\0\0\1\0\61\1\2\0\4\0\0\0avf\0\0\0\0\0' > "$w/exif"
printf '<x:xmpmeta xmlns:x="adobe:ns:meta/"/>' > "$w/xmp"
p="$w/0.png $w/1.png $w/2.png"
avifenc -s 6 -j 1 --fps 10 -y 420 -q 80 --repetition-count 2 --exif "$w/exif" --xmp "$w/xmp" $p -o seq_alpha.avif > /dev/null &
avifenc -s 6 -j 1 --fps 10 -l --premultiply $p -o seq_premultiplied.avif > /dev/null &
avifenc -s 6 -j 1 -l --irot 3 --imir 1 --crop 4,2,16,10 "$w/0.png" -o still_transformed.avif > /dev/null &
# FFmpeg codes alpha in limited range.
ffmpeg -v error -y -framerate 10 -i "$w/%d.png" -filter_complex \
  "[0:v]format=rgba,split[a][b];[a]scale=out_color_matrix=bt601:out_range=tv,format=yuv420p,setparams=colorspace=smpte170m:range=tv[c];
   [b]alphaextract,scale=out_range=tv,format=gray,setparams=colorspace=smpte170m:range=tv[d]" \
  -map "[c]" -map "[d]" -c:v libaom-av1 -cpu-used 6 -crf 20 -f avif seq_limited_alpha.avif &
wait
for s in seq_alpha seq_premultiplied seq_limited_alpha; do
  avifdec --index all -d 16 --upsampling nearest $s.avif "$w/$s.png" > /dev/null
  for f in "$w/$s"-*.png; do magick "$f" -alpha on -depth 8 rgba:-; done > $s.rgba
done
heif-dec -q 100 still_transformed.avif "$w/t.png" > /dev/null
magick "$w/t.png" -depth 8 rgba:still_transformed.rgba
