/* Drives TealPoint's own paintlib (from paintdev.zip, compiled beside this file) as a TealPaint oracle.
   palette | new <db> | add <db> <ppm> <depth> <name> | export <db> <index> <ppm> | count <db>
   Pictures go in and out as binary PPM (P6), so nothing but paintlib touches the database. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "rlecode.cpp"
#include "colorlib.cpp"
#include "paintlib.cpp"

static char *read_ppm(const char *path, short *w, short *h) {
  FILE *f = fopen(path, "rb"); int iw, ih, max; char *buf;
  if (!f || fscanf(f, "P6 %d %d %d", &iw, &ih, &max) != 3 || max != 255) return 0;
  fgetc(f); buf = (char *)malloc((long)iw * ih * 3);
  if (fread(buf, 3, (size_t)iw * ih, f) != (size_t)iw * ih) return 0;
  fclose(f); *w = (short)iw; *h = (short)ih;
  /* pnt_BmpRead hands pnt_ImageAdd blue, green, red, as a BMP stores them; paintlib's reader returns red first. */
  for (long i = 0; i < (long)iw * ih; i++) { char t = buf[i * 3]; buf[i * 3] = buf[i * 3 + 2]; buf[i * 3 + 2] = t; }
  return buf;
}

int main(int argc, char **argv) {
  if (argc == 2 && !strcmp(argv[1], "palette")) {
    static tRGBQuad palette[256]; int i;
    MakePalette256(palette, 255, 255, 255);
    for (i = 0; i < 256; i++) printf("%d %d %d\n", palette[i].red, palette[i].green, palette[i].blue);
    return 0;
  }
  if (argc == 3 && !strcmp(argv[1], "new")) return pnt_DatabaseNew(argv[2]) ? 1 : 0;
  if (argc == 3 && !strcmp(argv[1], "count")) {
    FILE *f = fopen(argv[2], "rb"); short images = 0;
    if (!f || pnt_ImageGetInfo(f, &images, -1, 0,0,0,0,0,0,0,0,0)) return 1;
    printf("%d\n", images); return 0;
  }
  if (argc == 6 && !strcmp(argv[1], "add")) {
    short w, h; char *buf = read_ppm(argv[3], &w, &h);
    if (!buf) return 2;
    return pnt_ImageAdd(argv[2], argv[5], buf, w, h, w, h, (short)atoi(argv[4]), 0, 0, 0) ? 1 : 0;
  }
  if (argc == 5 && !strcmp(argv[1], "export")) {
    FILE *f = fopen(argv[2], "rb"), *o; short w, h; char *buf;
    if (!f || pnt_ImageRead(f, (short)atoi(argv[3]), &buf, &w, &h)) return 1;
    if (!(o = fopen(argv[4], "wb"))) return 1;
    fprintf(o, "P6\n%d %d\n255\n", w, h); fwrite(buf, 3, (size_t)w * h, o); fclose(o); return 0;
  }
  fprintf(stderr, "usage: palette | new <db> | add <db> <ppm> <depth> <name> | export <db> <index> <ppm> | count <db>\n");
  return 2;
}
