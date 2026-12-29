# Hudson HVQM container (#1280)

Independent managed parser; wire-format facts from Hudson's HVQM2 documentation, the LGPL HVQM2 FFmpeg fork, MultimediaWiki, GPL librempeg and vgmstream. See [hvqm-container-spec.md](../hvqm-container-spec.md) for offsets, packet timing and provenance. Constructed tests cover both H4M versions, reordered video, audio sample timing, HVQM2 hold records, truncation and HVQM3 refusal. No real-file/oracle execution or decoded picture/audio comparison was performed. No writer is provided under the read-only policy.

Stereo IMA track routing: h4m-rs 0.4.0 (LGPL-2.0-or-later) documents the shared count, equal track segments and initialization/continuation lengths; vgmstream corroborates contiguous track segments and distinguishes Nintendo AFC/AFC 4X profiles. Added constructed isolation, timing, malformed-partition and AFC tests. No external decoder was executed.
