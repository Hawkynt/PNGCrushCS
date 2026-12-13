/* Independent test harness for the MIT-licensed Andrew Baldwin liblj92 encoder.
 * The upstream implementation is fetched at a pinned revision by MLV conformance CI.
 * The harness itself is original, and is not linked into any shipped package.
 */
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include "lj92.h"

int main(int argc, char **argv) {
    enum { width = 32, height = 16, count = width * height };
    if (argc != 3) return 2;
    const int depth = atoi(argv[2]);
    if (depth != 10 && depth != 12 && depth != 14) return 2;
    const uint32_t mask = (UINT32_C(1) << depth) - 1;
    uint16_t samples[count];
    for (uint32_t i = 0; i < count; ++i) {
        const uint32_t mixed = i * UINT32_C(1103515245) + UINT32_C(12345);
        samples[i] = (uint16_t)(i % 7 == 0 ? 0 : i % 7 == 1 ? mask : (mixed >> 12) & mask);
    }
    uint8_t *encoded = NULL;
    int length = 0;
    /* MLV App reshapes the recorded raster without changing sample order. */
    const int status = lj92_encode(samples, width * 2, height / 2, depth, count, 0,
                                  NULL, 0, &encoded, &length);
    if (status != LJ92_ERROR_NONE || length <= 0 || !encoded) {
        fprintf(stderr, "lj92_encode: %d\n", status);
        free(encoded);
        return 1;
    }
    FILE *file = fopen(argv[1], "wb");
    if (!file) {
        free(encoded);
        return 1;
    }
    const size_t written = fwrite(encoded, 1, (size_t)length, file);
    const int closed = fclose(file);
    free(encoded);
    return written == (size_t)length && closed == 0 ? 0 : 1;
}
