# AV2 decoder

Source: AV2 Bitstream & Decoding Process Specification, version 1.0.0 (Alliance for Open Media, May 2026); clause
numbers in the code are its own. `Av2Decoder` takes temporal units and gives pictures in output order.
`Av2VideoDecoder` of `Hawkynt.FileFormats.Video` puts it behind the containers.

```mermaid
flowchart LR
  units[length and unit header, 5.2] --> head[sequence, layer, frame headers, 5.4 to 5.18]
  head --> sym[symbol decoder, 8.2] --> tree[partition trees, blocks, 5.20]
  refs[(reference pictures)] --> mvp[motion field, vector stacks, 7.9 to 7.12]
  tree --> pred[intra, inter, palette, block copy, 7.13] --> rec[reconstruction, 7.14, 7.15]
  mvp --> pred
  refs --> pred
  rec --> dbk[deblocking, 7.17] --> cdef[CDEF, 7.18] --> ccso[CCSO, 7.19] --> lr[restoration and GDF, 7.20]
  lr --> refs
  lr --> grain[film grain, 7.21.7] --> out[output order]
```

## Units

| Part | Layout |
| --- | --- |
| length | leb128, bytes of the unit without the length itself |
| header | 1 bit: a second byte follows; 5 bits type; 2 bits temporal layer |
| second byte | 3 bits embedded layer, 5 bits extended layer (31 = for all of them); absent means layer 0 |
| temporal unit | begins with a temporal delimiter: `01 08` |
| `av2C` | four bytes, the first `0x81`, then units with their lengths |

A bare stream, a sample of IVF (`AV02`), of Matroska (`V_AV2`) and of MP4 (`av02`) all hold units in this form. A
container may leave the delimiter out.

## Covered

| Part | |
| --- | --- |
| Samples | 8 and 10 bits; monochrome, 4:2:0, 4:2:2, 4:4:4 |
| Structure | superblocks of 64 to 256, separate luma and chroma trees, extended and uneven partitions, tiles and tile groups |
| Intra | directional modes with several reference lines, DIP, IBP, chroma from luma, MHCCP, palette, block copy, morphing |
| Inter | compounds with weights, wedges and masks, warps of up to six parameters, global motion, TIP, optical flow and vector refinement, BAWP, references of another size |
| Residual | transforms up to 64, secondary transforms, trellis coded quantisation, parity hiding, forward skip coding, CCTX, matrices of the standard and of the stream, lossless |
| Filters | deblocking, CDEF, CCSO, Wiener filters per unit and per frame, GDF, film grain |
| Sequence | key frames, open key frames with leading pictures, switch and RAS frames, bridge frames, frames shown again, partial updates (BRU), multi-frame headers, implicit output |
| Layers | temporal and embedded layers |

## Rules a reader of the clauses may miss

* The class table of the frame-level Wiener filter has 256 entries, although at most 16 filters follow.
* A tile group has to carry a frame header exactly when it is the first of its frame.
* Which layers to show is left to the application (7.21). Within a temporal unit the highest embedded layer is
  shown. Of several extended layers the first one in the stream is decoded.
* An embedded layer without colour information takes that of the next lower layer that has it.
* The cropping window, not the size of the frame, gives the size of the picture.

## Not done

Atlases, which arrange several extended layers in one picture, and metadata units, which do not change the samples.
There is no encoder: licensing pools form around patents on AV2.

Damaged streams end in an `InvalidDataException`; decoding goes on at the next key frame.
