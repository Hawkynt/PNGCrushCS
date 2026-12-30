# SDR2 surveillance recording (`Sdr2`, `.sdr2`) container

Rung 1 conversion of FFmpeg's `libavformat/sdr2.c` (Paul B Mahol, LGPL-2.1-or-later), see
`Formats/Sdr2/SPEC.md` and `Formats/Sdr2/THIRD-PARTY-NOTICE.Sdr2.txt`. The reader hands out the
records as FFmpeg's demuxer does before its H.264 parser runs: stream index, payload, the record's
bit-12 keyframe flag, the 24-byte parameter-set prefix on the first record whatever its stream, and no
timestamps. Against `ffprobe -fflags +noparse+nofillin` (FFmpeg n9.1) on `ak000073.sdr2` from FFmpeg
trac ticket 3099, all 2,132 records (442 audio, 1,690 video) agree in order, stream, size, keyframe
flag and MD5. With the parser enabled FFmpeg marks every PCM packet and the H.264 access units it
finds as keys, which is its own inference and not stored in the file. The 1,690 pictures this package
decodes from the recording equal FFmpeg's. The recording ends in a 506-byte block whose record size
reads 48; FFmpeg's demuxer stops there, and so does this one. The writer fills only the fields the
reader interprets and zeroes the other 40 of the 52 record-header bytes, since nothing states what
the recorder keeps there. FFmpeg decodes what it writes: remuxing `ak000073.sdr2` through this reader
and writer gives a file whose FFmpeg `framemd5` (all 442 sound and 1,690 picture frames) equals the
original's, and which differs from it only in those zeroed header bytes and the missing closing block.
