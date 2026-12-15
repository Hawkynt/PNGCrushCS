# Cydonia Paco container (#1230)

## Evidence and scope

[MultimediaWiki](https://wiki.multimedia.cx/index.php/Cydonia_Paco) and [reverse-engineering notes](https://codecs.multimedia.cx/2024/10/31/another-annoying-game-video-format/) describe the container. [NihAV game tool](https://nihav.org/game_tool.html) is GPL-3.0; use as an external oracle, not as implementation code. No compatible source was located. [Public sample corpus](https://sembiance.com/fileFormatSamples/video/cydoniaPaco/) is available but has not been measured here.

The packet-copy contract does not claim to encode Cydonia's compressed pictures or to reproduce game playback effects. It differs from the unrelated PACo format.

## Binary layout

All multi-byte integers are little-endian. Four bytes ASCII Paco are followed by type 1, a 32-bit payload length of 7, and three unsigned 16-bit integers (width, height, declared frame count), followed by an audio-present byte. Width and height must be positive. Remaining records consist of a byte type, unsigned 32-bit payload length and exactly that many payload bytes; there is no padding or index. End of file terminates the walk. A second initialization record is invalid. No frame rate is stated by the header.

Types 2 and 3 carry compressed video (codec ID cydonia); type 4 is palette data. Types 5 and 20 carry audio and silence respectively, with silence carrying a four-byte count. Type 21 and 30–35, 50, 60–61 are control records of incompletely understood semantics. Preserve every other type as opaque control data rather than silently discarding it. The published reverse-engineering notes infer 8-bit indexed video from a palette before the first frame; otherwise 16-bit video. The first audio block size can suggest 16-bit PCM geometry (22050 = 11025 Hz mono, 44100 = 22050 Hz mono, 88200 = 22050 Hz stereo); otherwise leave geometry unspecified. These are heuristics, not header fields.

## Packet model

Video is stream 0; audio, when declared, is stream 1. Control data (including palette updates) is the next stream if present. Packet data is the exact chunk payload, and ContainerPrivateData holds its one-byte chunk type. Frame packets have consecutive ordinal PTS/DTS (unknown time base), without asserting key-frame status. Audio and control timing is not stated and is left unknown; silence remains an opaque audio packet, not expanded into PCM. The audio-present flag and declared frame count are preserved in video stream metadata. No compression decoding is part of this container contract.

## Behaviour

- Given a valid initialization header, when probed, then only the full nine-byte identity matches.
- Given mixed records, when walked, then video, audio and control packets are emitted in storage order with payloads and types intact, including palette changes.
- Given a truncated record, when walked, then earlier complete packets are available and the incomplete record produces InvalidDataException; lengths never cause allocation.
- Given demuxed streams and packets, when packet-copy muxed, then the original initialization fields and record bytes are reproduced exactly. Refuse mismatched stream/type pairs, duplicate initialization, and missing chunk types.
- New picture encoding, interpretation of control commands, sample-accurate audio expansion, keyframe seeking, and viewer playback are not verified; no external oracle has read the writer's output.
