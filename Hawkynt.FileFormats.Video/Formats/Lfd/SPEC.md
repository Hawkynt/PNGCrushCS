# Dark Forces LFD film resources

Issue #1311. LFD is a Landru resource archive, not a multiplex of finished
pictures and samples. The issue explicitly specifies read-only support.

## Binary layout

All numbers are little endian. Each resource header is 16 bytes: four-byte
type, eight-byte ASCII name (NUL padded), unsigned 32-bit payload length.
The first header has type RMAP; its payload is a sequence of resource headers
(no payloads). The corresponding complete resources follow in directory order
with the same headers and payload lengths, without alignment padding.

The reader validates the map size, matching headers, payload boundaries and
end of file. A film archive contains at least one FILM entry. Detection checks
RMAP and a plausible directory size and FILM entry within the available probe
prefix; opening performs the full check. Non-film LFDs are not video.
Every resource, including unknown types, is exposed in storage order as its
own named stream and one opaque payload packet. FILM represents scripted video,
ANIM/DELT/PLTT are dependent data assets, VOIC is audio, GMID is MIDI data.
FourCCs are preserved verbatim; LFD sprite ANIM must not select the unrelated
IFF ANIM decoder. Resource streams other than FILM carry no timestamps,
dimensions or keyframes. The directory provides direct access to an
individual resource.

A FILM stream is the video stream. Its first packet is the unchanged FILM
payload (key, timestamp 0); for a version-four script each further tick of the
declared duration follows as a two-byte packet holding the tick number
(timestamp = tick). The stream announces the 320x200 canvas, 8 bits per pixel,
the declared duration as frame count, and the whole archive as codec-private
data, because the script names its sprites and palettes by resource. The game
keeps the tick rate outside the archive (CUTSCENE.LST), so the stream announces
a fixed 10 ticks/s (`LfdContainer.DefaultTicksPerSecond`). Reading a sidecar
would need directory access the container does not do; a caller that has the
list reads the real rate with `LfdSceneList.FindRate`.

## FILM script

The six-byte FILM prefix contains a 16-bit version/magic (4), a 16-bit
duration in ticks and a 16-bit object count excluding END. An object starts
with a type and name (4 + 8 bytes), a 32-bit total length, then three
16-bit fields: object type, command count and command bytes. Each command
has a 16-bit total size (including its four-byte header), a 16-bit opcode and
zero or more 16-bit operands. TIME (3) and LAYER (6) carry a tick or a layer
respectively. Commands and operands, including unknown opcodes, are retained
in the opaque FILM payload. An explicit script parser exposes the duration,
objects, opcodes and raw signed 16-bit operands, with each command's raw TIME
context (reset per object). It validates the object and command lengths and
counts. A trailing END record, excluded from the object count, is retained
verbatim when present; its semantics are not executed. The parser does not
assume a tick-to-seconds conversion or reorder commands. Unknown opcodes are
preserved. Malformed bounds or a TIME/LAYER missing its operand are rejected.
Parsing and execution are distinct tasks.

## Sprite and palette resources

PLTT contains an inclusive first and last palette index followed by three
8-bit RGB components per entry. A palette range is applied independently
from any previously loaded colors; no implicit palette is invented. An optional
cycle table follows the RGB bytes: one count byte and four bytes per entry
(16-bit little-endian divisor, start and end indices). A zero count is
valid. Nonzero cycle tables are structurally checked and exposed, but applying
a cycling palette as a static palette is refused explicitly.
ANIM begins with a 16-bit count and a sequence of 32-bit lengths followed
by that many DELT bytes. Frame slices are exposed without copying.

A DELT begins with four signed 16-bit geometry words. The DF Specs and
XLEngine describe the last two words as size-minus-one, while The Force
Engine treats them as inclusive right/bottom coordinates. Retain all
four words verbatim. Two additional independent readers, Idmr.LfdReader
and MZZT DarkForces, agree with The Force Engine that the final words are
inclusive right/bottom coordinates; expose the derived dimensions while
retaining the raw words. Row segments use a 16-bit size/flags word, followed
by signed X and Y coordinates. A zero word terminates the image (the
remaining terminator bytes, if present, are zero). Bit 0 selects RLE and
bits 1–14 give the output count; the high bit is not used by either engine.
Raw rows contain exactly that many indices; RLE consists of a byte whose
upper seven bits give a nonzero run length and low bit selects repeated
one-byte value versus literal values. The published raw-row description
is ambiguous; both engines consume the indices directly. Emit sparse
row segments so unwritten pixels remain transparent and no allocation is
driven by the unverified geometry. Refuse truncated runs, zero-length
runs, or runs exceeding the declared row. A segment is decoded only when
requested; ANIM frames and PLTT are independent of FILM execution.

## Explicit visual rendering

The caller selects a FILM resource, supplies the initial 256-entry RGB
palette and chooses the output canvas (Dark Forces normally uses 320x200).
Render one indexed picture per raw tick, lazily; no playback rate is implied.
Resource lookup matches type and name case-insensitively and rejects missing
or ambiguous references. Position starts at zero, actors start hidden at
layer zero and frame zero. Apply commands at their TIME, in object/command
order. Draw higher layer numbers first, then lower ones, retaining object
order for equal layers. DELT row coordinates are absolute relative to the
actor position (not relative to the ambiguous geometry header); clip to
the canvas, and never write transparent holes. The background is palette
index zero. A PLTT command modifies only its specified palette range.
Each returned picture owns its pixel data and palette.

The supported visual subset includes MOVE and SPEED (integer operands,
zero fractional operands), LAYER, FRAME (zero secondary
operand), ANIMATE (integer direction -1, 0, 1, zero secondary operand),
WINDOW (half-open canvas clipping), SWITCH, PALETTE (zero operand), TIME
and END; a VIEW block containing only TIME and END is accepted. At each
subsequent tick advance position and animation state before commands; frame
state wraps within the ANIM frame count as in The Force Engine. For Dark Forces use single-frame drawing for odd as well as even indices,
as in both XLEngine and The Force Engine; the general Landru document
instead describes an odd-frame overlay. This difference remains to be
checked against original game captures. Empty ANIM frames draw nothing. Refuse all other
opcodes/operand modes by number and object name, including transitions,
noninteger velocity, game custom objects, and sound commands. This is intentionally a
strict visual subset rather than a silent approximation of full playback.
Missing or ambiguous resources and invalid frame indices are errors.
A script with descending timestamps is invalid. The `LfdFilmDecoder` codec
decodes a FILM stream as an explicitly limited preview (320x200, initial
black RGB palette): the key packet starts the script against the archive in
the codec-private data, each tick packet yields the next picture. The
registry's DecodeFrames and the viewer reach it through the ordinary
stream/codec lookup, at the announced 10 ticks/s. A CUTSCENE.LST text sidecar
begins with CUT 1.0, CUTS count, then colon-delimited numeric scene
identifiers and seven fields: archive, FILM name, speed, next scene, skip
scene, music sequence, music volume. `LfdSceneList` matches archive and FILM
names to select the externally stated speed; ambiguous differing rates within
one list are rejected. Nothing searches the file system for the list. No GOB
archive unpacking or scene chaining is implied.

## Behaviour and limits

- Given a valid map with FILM and other resources, when opened, then every
  named resource is enumerated and its bytes can be retrieved without copying.
- Given a damaged map, mismatched header or truncated payload, when opened,
  then it fails with InvalidDataException; no allocation based on an unchecked
  payload length.
- Given an archive without FILM or a zeroed signature, when probed, then it
  is not identified as a film.
- Given an LFD stream, when decoding is requested, then it must not be sent
  to the IFF ANIM decoder. Full Landru execution, sprite rendering, palette
  transitions, audio mixing, CUST/iMuse and external CUTSCENE.LST/JEDISFX.LFD
  dependencies are not provided; FILM streams play at the fixed 10 ticks/s
  default. Playback and conversion
  remain incomplete. No writer is planned per the explicit issue scope.

## Companion and sound resources

Open an RMAP archive without FILM explicitly as a companion, never through
film probing. It uses the identical bounds checks and exposes all resources.
VOIC packets carry Creative Voice File payloads unchanged; GMID packets carry
MIDI-wrapper payloads unchanged. FILM sound object commands and CUST music
cues are available as ordered raw-tick events. The visual preview may omit
only documented sound commands and music cues, without claiming to play
or mix them; other custom commands are refused. No playback engine is
implied by these tags.

## Evidence

- [MultimediaWiki LFD](https://wiki.multimedia.cx/index.php/Star_Wars_Dark_Forces_LFD)
- [DF Specs FILM](https://darkforces.reviews/database/specs/film-lfd-resources-flm-files/)
- [DF Specs DELT](https://df-21.net/documentation/DFSPECS/s_delt.htm)
- [XLEngine film reference](https://github.com/Mindwerks/XLEngine/blob/20e105a95919d7eaaa1f57fb6b7c821b45acd9ab/movieplayback/LFD_Film.cpp)
  and [MIT license](https://github.com/Mindwerks/XLEngine/blob/master/LICENSE):
  upstream license differs from the issue's classification; its player is
  incomplete (sound disabled and animation exceptions). No code copied.
- [Idmr.LfdReader PLTT documentation](https://github.com/MikeG621/LfdReader/blob/master/Pltt.cs) (MPL-2.0-or-later): cycle table layout corroborated by The Force Engine; no code copied.
- [DF Specs sound resources](https://darkforces.reviews/database/specs/sound-files/)
- [MZZT DarkForces](https://github.com/The-MAZZTer/DarkForces) (MIT): LandruDelt and DfCutsceneList corroborate geometry and external speed; no code copied.
- [The Force Engine](https://github.com/TheForceEngine/TheForceEngine) is GPL;
  do not port its implementation.
- [Playable demo downloads](https://www.dosgamesarchive.com/download/star-wars-dark-forces/)
  are a candidate corpus, advertised as containing two cutscenes. The
  [split demo archives](https://darkforces.reviews/database/demo/) list
  dforces2.zip and dforces3.zip. Attempts to retrieve the opening scene ZIP
  from Internet Archive and the combined demo from DOS Games Archive failed;
  no extracted archive or DOSBox frame capture has been verified here. Synthetic tests
  establish layout handling only, not playback fidelity.
