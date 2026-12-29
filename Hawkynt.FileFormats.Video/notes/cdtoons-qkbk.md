# CDToons (`QkBk`)

Rung 1: adapted from Alyssa Milburn's FFmpeg LGPL-2.1-or-later decoder. The [packet specification](../Codecs/CDToons.md) records the definition and placement fields, PAL8 palette, row coding, expiry and Diff blocks. The writer emits independent literal sprites and alternating palette IDs. Synthetic tests cover rendering and round trips; the MOV FFmpeg oracle is scripted but not yet measured. No public Living Books sample corpus was located. Unknown metadata is ignored as in the reference; malformed packets are rejected, and cache/canvas limits are documented.
