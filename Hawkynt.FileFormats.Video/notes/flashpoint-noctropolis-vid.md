# Flashpoint Noctropolis VID

Rung 2: MultimediaWiki layout corroborated by the GPL-3.0-or-later ScummVM Access player; independently implemented without copying code. Constructed packet vectors exercise raw, delta, fill, partial, palette, audio and EOF chunks, plus malformed inputs. No captured oracle output or actual demo VID was tested; two demos are listed at https://www.scummvm.org/demos/. No throughput measurements. No mux (read-only scope). Constructed decoded-index and DAC palette vectors and viewer conversion tests are included, but not executed locally.

The Access VID wiki and FFmpeg Bethesda VID demuxer both document the same magic; FFmpeg also checks version 2. A producer-specific rejection test cannot be justified from these header bytes alone. No Bethesda source code was reused.
