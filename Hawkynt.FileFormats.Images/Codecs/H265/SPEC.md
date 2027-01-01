# H.265 / HEVC with several layers

Source: ITU-T H.265 (V10, 07/2024) | ISO/IEC 23008-2, Annexes F (common), G (MV-HEVC) and H (SHVC); clause numbers
below are its own. `H265StreamDecoder` takes the NAL units of whole access units and gives pictures in output order.
Without a choice of layers it reads the base layer alone, as the still-image formats need it.

```mermaid
flowchart LR
  nal[NAL units] --> vps[VPS extension, F.7.3.2.1: layers, what they predict from, output layer sets]
  vps --> choice[chosen output layer set] --> layer
  nal --> layer[each layer: slice header F.7.3.6, decoding as in clause 8]
  lower[picture of a lower layer, same access unit] --> derive[resampling H.8.1.4, colour mapping, motion] --> layer
  layer --> dpb[(references of that layer)] --> layer
  layer --> unit[access unit] --> out[output order of whole access units]
```

| Part | Covered |
| --- | --- |
| Scalable | every size ratio of H.8.1.4, offsets and phases of the reference region, 8 to 16 bits, other chroma formats, colour mapping tables |
| Multiview | any number of views, inter-view prediction of samples and motion, depth and alpha as layers of their own |
| Order | picture order counts that start anew (`poc_reset_idc`), layers starting at different pictures, layers with other picture rates |
| In MP4 and QuickTime | `hvcC` and `lhvC` in one sample entry |

| Decoder | Shows |
| --- | --- |
| `H265VideoDecoder` | the best layer of the first view; lower ones until the first picture of that layer arrives |
| `H265MultiViewDecoder` | every view at its best layer; left and right as the three dimensional reference displays message (G.14.2.3) names them |

Rules a reader of the clauses may miss:

* A picture of a lower layer with the same size, region and depths is used as it is. Otherwise it is resampled, even
  when only its depth differs; the chroma depth of monochrome pictures does not count.
* It is a long-term reference while the current picture is decoded and gets its own marking back afterwards.
* The bit of the screen content extension is reserved in the parameter sets of higher layers and is ignored there.
* A new picture is a short-term reference at first, also when its type says no picture of its sub-layer refers to it:
  higher sub-layers may.
* Units of layer 63 and of layers no active parameter set describes are ignored.

Refused by name: a base layer that is not part of the stream (`vps_base_layer_internal_flag` of 0), the tools of 3D-HEVC
(Annex I), separate colour planes. Not read: layers in a track of their own (`lhv1`) or in another transport stream PID.
There is no encoder for layers: licensing pools claim patents on it.
