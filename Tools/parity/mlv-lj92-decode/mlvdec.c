/* Decodes every LJ92 VIDF block of an MLV recording with Magic Lantern's liblj92 (MIT, lj92.c / lj92.h from
 * github.com/ilia3101/MLV-App src/mlv/liblj92) and writes <outdir>/frame-N.raw as little-endian uint16 in
 * raster order. Oracle for MlvRealSampleTests.CameraLj92FramesMatchLibLj92 (MLV_LJ92_DECODER).
 * Build beside lj92.c and lj92.h: cc -O2 -o mlv-lj92-decode mlvdec.c lj92.c
 * Run: mlv-lj92-decode <in.mlv> <outdir>
 */
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include "lj92.h"
int main(int argc, char** argv) {
  if (argc < 3) return 2;
  FILE* f = fopen(argv[1], "rb"); if (!f) return 1;
  fseek(f, 0, SEEK_END); long size = ftell(f); fseek(f, 0, SEEK_SET);
  uint8_t* d = malloc(size); if (fread(d, 1, size, f) != (size_t)size) return 1; fclose(f);
  long o = 0; int n = 0;
  while (o + 8 <= size) {
    uint32_t len; memcpy(&len, d + o + 4, 4);
    if (len < 8 || o + len > size) break;
    if (!memcmp(d + o, "VIDF", 4)) {
      uint32_t space; memcpy(&space, d + o + 28, 4);
      uint8_t* p = d + o + 32 + space; int plen = (int)(len - 32 - space);
      lj92 h; int w, hgt, bps, comp;
      if (lj92_open(&h, p, plen, &w, &hgt, &bps, &comp) != LJ92_ERROR_NONE) { fprintf(stderr, "open failed frame %d\n", n); return 1; }
      uint16_t* out = calloc((size_t)w * hgt * comp, 2);
      if (lj92_decode(h, out, w * comp, 0, NULL, 0) != LJ92_ERROR_NONE) { fprintf(stderr, "decode failed %d\n", n); return 1; }
      lj92_close(h);
      char name[4096]; snprintf(name, sizeof name, "%s/frame-%d.raw", argv[2], n);
      FILE* g = fopen(name, "wb"); fwrite(out, 2, (size_t)w * hgt * comp, g); fclose(g);
      printf("frame %d: lj92 %dx%d x%d bps %d\n", n, w, hgt, comp, bps);
      free(out); ++n;
    }
    o += len;
  }
  return 0;
}
