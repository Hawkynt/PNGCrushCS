# Discworld II BMV container

Rung 1: FFmpeg's LGPL-2.1-or-later [demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/bmv.c), with attribution beside the managed adaptation. The packet-copy writer preserves counted audio and opaque video; synthetic packet tests are supplied. Real samples, old fixed audio and decoded pixels/PCM have not yet been measured. No oracle claim is made until the writer has been externally checked.
