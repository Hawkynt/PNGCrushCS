# Sony X-OCN and Sony RAW (MXF identification only)

Rung 1 for factual identification: MediaInfoLib's BSD-2-Clause-style MXF
coding and container labels and Dec18 Studios' MIT X-OCN essence key
recognition. No implementation code is copied. The vendor's sample links,
contradictory quality inference in a second metadata parser, and exact
identifier contract are recorded in [sony-raw.md](../Formats/Mxf/sony-raw.md).
Tests use a synthetic MXF with rewritten labels and a thousand single-byte
opaque payload mutations; they establish named refusal, not pixel decoding.
Real Sony sample clips and RAW Viewer exports were not available to the tests.
No encoder exists, no external oracle has read any writer output, and no
size/speed or pixel-fidelity measurements are claimed.
