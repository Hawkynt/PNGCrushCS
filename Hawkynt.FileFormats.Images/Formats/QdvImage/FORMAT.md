# QDV (Giffer)

The existing reader required a full 256-entry RGB palette. Deark's QDV reader calculates the palette length from byte four plus one instead. Support both layouts, distinguished by exact file size. The existing generic writer keeps its full-palette output; the compact writer is opt-in. Compact palette references are validated. Dimensions are bounded to 64 million pixels. No magic exists, so structural detection is low priority and inherently ambiguous.

Reference: [Deark QDV module](https://github.com/jsummers/deark/blob/master/modules/misc2.c), MIT; see accompanying notice. Existing full-palette tests are retained. External compact-palette verification remains pending.
