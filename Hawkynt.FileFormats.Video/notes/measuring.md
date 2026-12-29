# What a codec has to clear to be counted

Nothing goes in the first table because it produces a plausible picture. Each one is compared with
ffmpeg's decode of the same bitstream, and the rules that comparison follows were all learned by
getting them wrong first:

- **Compare planes, not RGB**, for any subsampled codec. This library interpolates chroma when
  upsampling and ffmpeg replicates, so an RGB comparison of a 4:2:0 codec shows tens of thousands of
  differing samples at a maximum delta around 130 *even when the decode is exact*. That metric once
  condemned a correct H.263 decoder here, and the same measurement applied to an already-accepted
  MPEG-1 decoder produced 5,928 differing samples of 9,216 — which is how it was caught.
- **Sample every frame, not the endpoints**, and use a long group of pictures (`-g 1000`) so a single
  intra picture anchors the chain. A 25-frame test once read a maximum delta of 3 where the same
  decoder over 100 frames read 204.
- **Read the shape of the error, not only its size.** Flat error across a group of pictures is
  rounding. Error that grows and resets at each intra picture is motion compensation, dequantisation
  or reference handling — a real defect wearing a small number.
- **Know what the oracle actually does.** ffmpeg's default integer inverse transform is itself an
  approximation, so a codec measuring 3 against it measured 1 against `-idct faani`; ffmpeg's
  frame-threaded Theora decode is not deterministic on large frames; `ffprobe` without
  `-fflags +noparse` invents timestamps a container never carried.
- **Know what the tool did to the pictures before you compare them.** Every one of these has produced
  a false alarm here, and each looks exactly like a decoder defect:
  - `ffmpeg -i in out%04d.ppm` runs the image2 muxer at a constant frame rate and **duplicates
    frames** to fill it. It reported a 348-frame file as 824 and a 272-frame one as 3485. Pass
    `-fps_mode passthrough`, and check against `ffprobe -count_frames`.
  - Decoder options go **before** `-i`. `-idct faani` placed after is an output option and silently
    does nothing — with it misplaced a codec measured 6 where it actually measures 2.
  - **PPM carries no alpha.** Comparing an alpha-bearing format through it makes both sides
    composite and invents a large error; one codec read max delta 179 that way and 0 on its planes.
  - Frame files named with a fixed two-digit index sort lexicographically as 10, 100, 11 once a
    stream passes a hundred frames. That put frame 100 against frame 12 and looked precisely like a
    decoder diverging mid-stream.
  - Decode with `-threads 1`: ffmpeg's frame-threaded decode is not deterministic for every codec.

- **Refuse by name.** No `catch` may hand back a blank frame or repeat the last one. That silent
  zero-fill is the worst defect shape in this repository — a wrong picture nothing announces — and
  several instances have been removed from it.
