# Bethesda Softworks VID (#1200)

The native packet-copy path follows FFmpeg's LGPL demuxer (rung 1; notice beside the implementation). The constructed fixture exercises palette, intra and row-offset delta blocks, initial and subsequent PCM, delays and EOF. FFmpeg RGB comparison is supplied as an external-tool test; no measured result or real-file coverage is claimed yet. Managed pixel decoding and encoding are tracked by #1201; viewer integration is unverified.
