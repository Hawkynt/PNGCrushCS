# Cinepak for Sega — format boundary (#1215)

## Identity and evidence

The early Sega CD `sega` / `SEGA` video FourCC is not established to be a
standard Cinepak (`cvid`) alias. The [codec description](https://wiki.multimedia.cx/index.php/Cinepak_For_Sega)
does not document its packet grammar. The [FILM description](https://wiki.multimedia.cx/index.php/Sega_FILM)
identifies early `sega` in Dracula Unleashed, Jurassic Park and Tomcat Alley,
including abbreviated headers and differing audio/sample table conventions.
`Seg4` is a related but separately identified, also undocumented variant.

FFmpeg's LGPL-2.1-or-later [FILM demuxer](https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/segafilm.c)
recognises `cvid` (and raw video), not these early tags. Its
[Cinepak decoder](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/cinepak.c)
handles modified CVID framing, not a proven early Sega CD palette/tile syntax.
[OxideAV](https://docs.rs/oxideav-cinepak/latest/oxideav_cinepak/film/enum.CinepakVariant.html)
also distinguishes the two. No external implementation code is copied.

## Supported contract

- Given a FILM header identifying `sega` or `SEGA`, when opened, then refuse
  by name before treating its audio or sample table as the ordinary FILM variant.
  Do not silently drop the video stream or claim standard Cinepak decoding.
- Given a FILM CVID packet with the documented six-byte extension
  `FE 00 00 06 00 00` after the ten-byte frame header and a length mismatch,
  when demuxed, then remove those six bytes and restate the normal 24-bit
  frame length. Ordinary two-byte extension handling remains unchanged.
  This is the documented Lemmings 3DO variant, not early Sega CD codec support.
- Given an ordinary CVID frame whose declared length matches the packet,
  when demuxed, then leave its bytes unchanged.
- Given an early Sega CD codec request, no encoder is advertised. The issue
  explicitly specifies read-only writing scope.

## Outstanding evidence

The early Sega CD packet/strip grammar, palette updates, tile/vector layout,
inter-frame state and known-answer RGB frames remain to be recovered. The
public [FILM sample archive](https://samples.ffmpeg.org/game-formats/film-cpk/)
is not proof of early Sega CD decoding. Obtain early game samples and a
reference playback capture, identify the bitstream and derive independently
checkable vectors before registering a decoder. Keep #1215 open.

Constructed framing and refusal tests establish only the above contract;
they do not establish early codec interoperability, mutation robustness,
viewer playback or encoding.
