# H.266 / VVC decoder

Source: ITU-T H.266 (V4, 01/2026) | ISO/IEC 23090-3; clause numbers below are its own. `H266Decoder` takes the NAL
units of whole access units and gives pictures in output order. `VvcVideoDecoder` of `Hawkynt.FileFormats.Video` puts
it behind the containers.

```mermaid
flowchart LR
  nal[NAL units] --> sets[parameter sets, picture and slice headers, 7.3]
  sets --> cabac[CABAC, 9.3] --> tree[coding tree, 7.3.11]
  tree --> pred[intra 8.4, inter 8.5, palette 8.4.5.3, block copy 8.6]
  dpb[(decoded pictures)] --> pred
  tree --> res[scaling and transforms, 8.7] --> rec[reconstruction, luma mapping 8.7.5]
  pred --> rec --> dbk[deblocking, 8.8.3] --> sao[SAO, 8.8.4] --> alf[ALF, CC-ALF, 8.8.5]
  alf --> dpb --> out[output order, C.5.2]
```

| Part | Covered |
| --- | --- |
| Samples | 8 to 16 bits; monochrome, 4:2:0, 4:2:2, 4:4:4 |
| Structure | quadtree with binary and ternary splits, separate chroma trees, tiles, raster and rectangular slices, subpictures, wavefronts, virtual boundaries |
| Intra | all angular modes with wide angles, reference lines, subpartitions, matrix modes, cross-component models, palette, block DPCM |
| Inter | merge, MMVD, SMVD, subblock merge, affine with 4 and 6 parameters, geometric partitions, combined inter and intra, BCW, BDOF, DMVR, PROF, weighted prediction, references of another size, wraparound |
| Residual | DCT-II, DST-VII, DCT-VIII up to 64, LFNST, subblock transforms, dependent quantisation, sign hiding, transform skip, joint chroma, adaptive colour transform, scaling lists, range extensions |
| Filters | luma mapping with chroma scaling, deblocking with long filters, SAO, ALF, CC-ALF, LADF |
| Sequence | IDR, CRA with leading pictures, gradual refresh, missing references filled with grey, end of sequence, fields as separate pictures |
| Layers | inter-layer prediction with scaling; operating point information |

Rules a reader of the clauses may miss:

* The half of a subblock transform without coefficients can be three quarters of the block. Its size is then no
  power of two, and its edges are deblocked over the whole length.
* Of several output layer sets the one with the most layers is decoded unless an operating point NAL unit names
  another. The film shows its highest output layer.
* `palette_escape_val_present_flag` counts as set when the palette is empty.
* `cu_chroma_qp_offset_flag` of a palette block is present only when the block has escape values.
* ALF treats the corners of slices as missing where only the diagonal neighbour belongs to another slice (8.8.5.5).
* The conformance window, not the scaling window, crops the picture.

Not done: film grain and other messages of SEI NAL units, which do not change the decoded samples. Pictures with
missing slices are refused, not concealed. There is no encoder: a licensing pool claims patents on it.

Damaged streams end in an `InvalidDataException`; the decoder goes on at the next picture that starts a sequence.
