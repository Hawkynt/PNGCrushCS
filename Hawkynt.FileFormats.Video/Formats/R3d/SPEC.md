# RED R3D container: supported RED1 layout (#1553)

## Contract

The reader exposes REDCODE as opaque video (REDV, not a generic JPEG 2000 decoder) and signed 32-bit big-endian PCM (REDA). No writer is registered: the issue explicitly requires read-only support because a conforming RED writer is not available. RED2 is recognized but refused by name; the public reference implements RED1 only. RDC is a clip directory, not an alternative binary header.

All offsets below are relative to the atom body (after an 8-byte header: unsigned big-endian total size and ASCII tag). Atom sizes include the header and must be at least eight and within the containing segment.

* RED1: at least 316 bytes; version at 0/1, clock at 4 (u32), file number at 8 (u32), width/height at 44/48 (u32), frame rate numerator/denominator at 54/56 (u16), audio channel count at 58 (u8), filename at 59 (257 bytes, NUL-terminated). Positive clock and dimensions required; unknown frame rate stays unknown.
* REDV: u32 timestamp at 0, u32 frame number at 4, u16 layout value at 10. Coded bytes begin at 12, or 28 when the layout value exceeds four. Keep prefix separately, including undocumented fields. Frame duration is clock times frame-rate denominator divided by numerator (integer truncation). Video frames are independent; PTS equals DTS.
* REDA: timestamp, sample rate, sample count at 0/4/8 (u32). PCM begins at 24. Audio duration is samples times clock divided by rate, rounded to nearest (ties up). Require declared channels and positive rate; refuse inconsistent rates.
* RDVO: sequence of big-endian u32 offsets to REDV atoms, terminated by zero if padded. REOB/REOF/REOS: 48-byte footer body with RDVO offset at 0. Validate index against the actual frame boundaries; if missing or inconsistent, recover by scanning. Expose zero-based frame access via the validated or rebuilt index. Unknown atoms are retained as named raw atom descriptors, not interpreted as streams.
* File-path opening discovers numbered sibling segments with the same clip stem, in numeric order, rejecting gaps and incompatible stream declarations. Timestamps are preserved as stored, not guessed or rebased. Bytes/span open one segment. RMD presence is exposed by path; proprietary metadata and timecode fields are not interpreted. RDC folders may be opened by selecting their R3D file; directory discovery itself is not a binary reader operation.

## Behaviour and tests

Given a RED1 header, when opening it, then geometry, exact clock/frame rate and declared audio channels are available. Given both REDV layouts and REDA, when walking packets, then exact coded bytes, timing and stream order are preserved. Given a valid index or a broken one, when accessing a frame by ordinal, then its actual packet is returned. Given malformed atom sizes or truncated packet prefixes, when reading, then refuse without allocation based on the declared size. Given numbered files, when opening a clip, then all contiguous parts are read in numeric order. Given RED2, then report that unsupported generation rather than interpreting it as RED1.

## Evidence and limits

Rung 1: FFmpeg libavformat/r3d.c, copyright 2008 Baptiste Coudurier, LGPL-2.1-or-later (compatible with LGPL-3.0-or-later), https://ffmpeg.org/doxygen/trunk/r3d_8c_source.html. Vendor clip structure: https://docs.red.com/955-0004/REDCINE-XProOperationGuide/Content/4_LoadOrganize/R3D_Structure.htm. Sample corpus: https://samples.ffmpeg.org/r3d/. Synthetic fixtures verify the documented subset, not camera interoperability. RED2, proprietary metadata/timecode interpretation, REDCODE decode (#1554), and viewer playback/save (#512) remain unverified or unsupported. In-memory segments are subject to .NET array size limits; registry byte-only opening cannot discover siblings or sidecars.
