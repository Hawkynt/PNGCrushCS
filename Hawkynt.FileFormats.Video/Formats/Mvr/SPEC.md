# MVR CCTV (read only)

Reference: [FFmpeg mvrdec.c](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/mvrdec.c), blob fe27f08f9bdd0f826c4e88f36a136f6893d932a8 (LGPL-2.1-or-later, Zhao Zhili, 2026); [original submission](https://mail-archive.com/ffmpeg-devel@ffmpeg.org/msg189636.html). No vendor specification was found. All integers below are unsigned little-endian.

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 | 4 |
| 4 | 4 | Width (1–8192) |
| 8 | 4 | Height (1–8192) |
| 0x28 | 8 | Creation time, Unix milliseconds |
| 0x30 | 4 | Duration, milliseconds |
| 0x34 | 4 | Reserved index table byte size |
| 0x38 | 4 | Index capacity (nonzero) |
| 0x3c | 4 | Number of used index entries |

The header occupies 512 bytes. The reserved index occupies exactly capacity × 8 bytes, with used entries at its beginning. Each entry is a 32-bit start timestamp in milliseconds followed by a 32-bit absolute chunk offset. The chunk ends at the next indexed offset or EOF. Its first 16 bytes are recorder-local framing with no documented interpretation; the remainder is an Annex B H.264 GOP (SPS/PPS/IDR and subsequent slices).

## Observable behaviour

- Given a structurally valid header, when probed, then MVR is recognised without relying on the extension.
- Given a reserved index with unused entries, when opened, then only used entries are read and all offsets are checked against the end of the reserved table and file length. Descending timestamps, overlapping/empty chunks and invalid offsets are refused; no index-sized allocation is made.
- Given a valid index, when walking chunks, then each GOP is returned as an opaque zero-copy window with its index PTS, no declared DTS and an index keyframe flag. When walking standard coded packets, the existing H.264 access-unit splitter is used so the viewer receives individual pictures; only the first access unit receives the GOP PTS. Later PTS/DTS, frame rate and frame count are not invented. The raw chunk API retains all bytes even if no valid access unit is found.
- Given a requested timestamp, when seeking, then begin at the last indexed GOP at or before it (or the first when earlier than all entries).
- Given a damaged payload but intact index, when walking packets, then resume at the next indexed GOP independently of the damaged bytes. A damaged index is refused; no unverified local marker is assumed. The reader does not certify the integrity of H.264 slices.
- Given the known video-only layout, report one H.264 stream and declared creation time/duration. Unrepresentable creation times are omitted.
- Given a request to write MVR, refuse: no documented recorder-compatible writer or local-header semantics, and issue #1471 explicitly calls for read-only support. Audio and other variants are not evidenced by the reference.

The linked camera-dvr sample directory has no top-level MVR file. Synthetic fixtures establish layout behaviour, not external interoperability. FFmpeg's public parser may derive additional timestamps and access-unit flags from the coded stream; exact ffprobe comparisons need a current FFmpeg and real recording.
