#!/bin/bash
# Writes expected.tsv and every-kind.rgb.gz (or, with folders or files as arguments, a table for those):
# what rasterview's copy of the CUPS stream code reads, and what its RasterDisplay.cxx shows.
#
# usage: capture_oracle.sh [--gs] [FILE...]    needs curl, gcc, g++ and xxd; --gs writes the gs-* files first, with Ghostscript
#
# Columns: file, page, colour space, bits, colour order, width, height, colours, bits of a pixel, bytes of a line,
# resolution across and down, FNV-1a 64 of the samples as a little-endian machine has them, and of the picture as
# RGB on a screen, or - where rasterview does not draw such a page.
set -e
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
source=https://raw.githubusercontent.com/michaelrsweet/rasterview/e0523e44308a36112abbd5fde7ef33c8bec2e731
for f in raster.h raster-private.h raster-stream.c raster-error.c RasterDisplay.cxx; do curl -sSfo "$work/$f" "$source/$f"; done
cat > "$work/main.inc" <<'C'
static unsigned long long fnv(const uchar *p, size_t n, unsigned long long h) { while (n--) { h ^= *p++; h *= 1099511628211ULL; } return h; }
#define FNV0 14695981039346656037ULL
int main(int argc, char **argv) {
  // one line for each page of argv[1]; the pictures go to argv[2]
  int fd = open(argv[1], O_RDONLY);
  cups_raster_t *r = cupsRasterOpen(fd, CUPS_RASTER_READ);
  if (!r) { printf("cannot open: %s\n", cupsRasterErrorString()); return 1; }
  FILE *rgb = argc > 2 ? fopen(argv[2], "wb") : 0;
  cups_page_header_t h; int page = 0;
  while (cupsRasterReadHeader(r, &h)) {
    unsigned lines = h.cupsHeight * (h.cupsColorOrder == CUPS_ORDER_PLANAR ? h.cupsNumColors : 1);
    std::vector<uchar> data((size_t)lines * h.cupsBytesPerLine + 64);
    for (unsigned y = 0; y < lines; ++y) {
      if (!cupsRasterReadPixels(r, &data[(size_t)y * h.cupsBytesPerLine], h.cupsBytesPerLine)) { printf("%d short\n", page); return 1; }
    }
    unsigned long long raw = fnv(data.data(), (size_t)lines * h.cupsBytesPerLine, FNV0);
    int bpp = h.cupsNumColors == 1 ? 1 : 3, ok = h.cupsColorOrder != CUPS_ORDER_PLANAR || h.cupsNumColors == 1;
    std::vector<uchar> px((size_t)h.cupsWidth * bpp + 16), col((size_t)h.cupsWidth * 40 + 64), all;
    uchar dev[15][3]; memset(dev, 255, sizeof dev);
    #define Z(i,a,b) dev[i][a] = dev[i][b] = 0
    switch (h.cupsColorSpace) {
      case CUPS_CSPACE_DEVICE3: case CUPS_CSPACE_DEVICE4: Z(0,1,2); Z(1,0,2); Z(2,0,1); break;
      case CUPS_CSPACE_DEVICE6: Z(0,1,2); Z(1,0,2); Z(2,0,1); dev[4][0]=127; Z(4,1,2); dev[5][1]=127; Z(5,0,2); break;
      default: break;
    }
    for (int py = h.cupsHeight; ok && py > 0; --py) {
      uchar *line = &data[(size_t)(h.cupsHeight - py) * h.cupsBytesPerLine];
      memset(px.data(), 255, px.size());
      switch (h.cupsColorSpace) {
        case CUPS_CSPACE_W: case CUPS_CSPACE_SW: convert_w(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_RGB: case CUPS_CSPACE_SRGB: case CUPS_CSPACE_ADOBERGB: convert_rgb(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_RGBA: convert_rgba(&h, py, line, col.data(), px.data()); break;
        case CUPS_CSPACE_RGBW: convert_rgbw(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_K: case CUPS_CSPACE_WHITE: case CUPS_CSPACE_GOLD: case CUPS_CSPACE_SILVER: convert_k(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_CMY: convert_cmy(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_YMC: convert_ymc(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_KCMYcm: if (h.cupsBitsPerColor == 1) { convert_kcmycm(&h, line, col.data(), px.data()); break; }
        case CUPS_CSPACE_KCMY: convert_kcmy(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_CMYK: convert_cmyk(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_YMCK: case CUPS_CSPACE_GMCK: case CUPS_CSPACE_GMCS: convert_ymck(&h, line, col.data(), px.data()); break;
        case CUPS_CSPACE_CIEXYZ: convert_xyz(&h, line, col.data(), px.data()); break;
        default:
          if (h.cupsColorSpace >= CUPS_CSPACE_DEVICE1) {
            if (h.cupsColorOrder != CUPS_ORDER_CHUNKED || h.cupsBitsPerColor < 8 || bpp == 1) { ok = 0; break; }
            convert_device(&h, line, col.data(), px.data(), dev);
          } else convert_lab(&h, line, col.data(), px.data());
      }
      for (unsigned x = 0; x < h.cupsWidth; ++x) for (int c = 0; c < 3; ++c) all.push_back(px[x * bpp + (bpp == 1 ? 0 : c)]);
    }
    if (!ok) all.clear();
    if (rgb && ok) fwrite(all.data(), 1, all.size(), rgb);
    printf("%d\t%u\t%u\t%u\t%u\t%u\t%u\t%u\t%u\t%u\t%u\t%016llx\t", page++, h.cupsColorSpace, h.cupsBitsPerColor, h.cupsColorOrder, h.cupsWidth, h.cupsHeight, h.cupsNumColors, h.cupsBitsPerPixel, h.cupsBytesPerLine, h.HWResolution[0], h.HWResolution[1], raw);
    if (ok) printf("%016llx\n", fnv(all.data(), all.size(), FNV0)); else printf("-\n");
  }
  if (cupsRasterErrorString() && *cupsRasterErrorString()) fprintf(stderr, "%s: %s", argv[1], cupsRasterErrorString());
  return 0;
}
C
{ cat <<'C'
#include "raster.h"
#include <math.h>
#include <fcntl.h>
#include <unistd.h>
#include <vector>
typedef unsigned char uchar;
static int endian_offset = 1;
C
grep '^#define D65_' "$work/RasterDisplay.cxx"
sed -e '1,/^\/\/ .convert_cmy()/d' -e '/^static ssize_t/,$d' "$work/RasterDisplay.cxx"
cat "$work/main.inc"; } > "$work/dump.cxx"
gcc -w -O1 -c "$work/raster-stream.c" -o "$work/s.o"; gcc -w -O1 -c "$work/raster-error.c" -o "$work/e.o"
g++ -w -O1 -o "$work/dump" "$work/dump.cxx" "$work/s.o" "$work/e.o"

if [ "$1" = --gs ]; then
  shift
  cat > "$work/page.ps" <<'P'
%!
0 0.2 0.9 setrgbcolor 0 0 9 5 rectfill
1 0 0 setrgbcolor 9 0 8 5 rectfill
0.25 0.75 0.4 setrgbcolor 3 3 7 5 rectfill
0.5 setgray 12 4 4 4 rectfill
0 setgray 1 7 14 1 rectfill
showpage
0.9 0.6 0.1 setrgbcolor 0 0 6 9 rectfill 0 0 1 setrgbcolor 6 3 5 4 rectfill showpage
P
  while read -r device space bits order name; do
    gs -q -dBATCH -dNOPAUSE -sDEVICE=$device -r72x36 -g17x9 -dcupsColorSpace=$space -dcupsBitsPerColor=$bits -dcupsColorOrder=$order \
      -sOutputFile="$here/$name" "$work/page.ps" > /dev/null 2>&1
  done <<'L'
cups 0 8 0 gs-w8.cups
cups 3 1 0 gs-k1.cups
cups 3 4 0 gs-k4.cups
cups 6 1 1 gs-cmyk1-banded.cups
cups 6 4 0 gs-cmyk4.cups
cups 6 16 2 gs-cmyk16-planar.cups
cups 8 8 1 gs-kcmy8-banded.cups
cups 7 2 2 gs-ymck2-planar.cups
cups 9 8 0 gs-kcmycm8.cups
cups 2 8 0 gs-rgba8.cups
cups 17 8 0 gs-rgbw8.cups
cups 19 16 0 gs-srgb16.cups
cups 16 8 0 gs-lab8.cups
cups 34 16 0 gs-icc3.cups
pwgraster 19 8 0 gs-srgb8.pwg
pwgraster 18 8 0 gs-sgray8.pwg
pwgraster 3 1 0 gs-black1.pwg
pwgraster 6 8 0 gs-cmyk8.pwg
pwgraster 20 16 0 gs-adobe16.pwg
L
fi

table() {
  for path in "$@"; do
    if [ "$(head -c 2 "$path" | xxd -p)" = 1f8b ]; then gzip -dc "$path" > "$work/in"; else cp "$path" "$work/in"; fi
    "$work/dump" "$work/in" "$work/rgb" 2> /dev/null | sed "s|^|$(basename "$path")\t|"
    [ "$(basename "$path")" != every-kind.cups ] || gzip -9nc "$work/rgb" > "$here/every-kind.rgb.gz"
  done
}
if [ $# -gt 0 ]; then table "$@"; else table "$here"/*.cups "$here"/*.pwg > "$here/expected.tsv"; fi
