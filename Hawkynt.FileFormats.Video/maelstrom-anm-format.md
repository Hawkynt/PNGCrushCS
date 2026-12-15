# Maelstrom ANM: format specification and evidence

Scope: [#1316](https://github.com/Hawkynt/PNGCrushCS/issues/1316), the 1992 strategy game, not Deluxe Paint ANM or an Amiga IFF ANIM.

## Established layout

| Location | Field |
| --- | --- |
| File offset 0 | ASCII ANIM |
| File offset 8 | ASCII BPIC |
| Subsequent chunks | DFRM (inter-picture data) |
| BPIC payload offset 0 | Unknown byte |
| 1 | Picture coding: 0 raw, 1 RLE |
| 2 | Two-byte height |
| 4 | Two-byte width |
| 6 | Pixel depth (8) |
| 7 | Number of palette colours |
| 8 | Three bytes per palette entry, then picture data |

BPIC's raw picture contains one byte per pixel. Its RLE data consists of a command byte and either a literal block (command 0..127, length command + 1) or a repeated byte (command 128..255, length 257 - command). In particular 128 is a run of 129, not a PackBits no-op.

DFRM updates a previous indexed picture, column by column. Each column has a byte count of its commands. A command in 1..127 advances the row without changing it; one in 128..255 copies the next 256 - command index bytes down the column. Command 0 consumes a length byte and a repeated palette index. Unwritten pixels retain their prior indices. Zero-length runs are not established by the available description and are refused by this partial implementation.

## Observable behaviour of the payload primitives

The primitives take an already isolated picture-data span and caller-supplied pixel dimensions. They do not establish the on-disk framing or palette representation.

- Given both signature markers at the stated positions, when the signature is examined, then it matches; a missing or altered marker does not.
- Given a raw indexed picture and its exact output span, when decoded, then every index is copied unchanged.
- Given an RLE picture containing literal and repeat commands, when decoded, then the destination contains exactly those indices, including commands 127, 128 and 255.
- Given a previous picture in row-major memory and a delta consisting of skips, repeated values and literals, when applied, then only the specified pixels in each column change.
- Given a malformed/truncated command, a row overrun or an output-size mismatch, when processed, then the operation reports InvalidDataException; it never reads or writes outside the supplied spans. Output may have been partly updated on failure and must not be published as a frame.
- Given an unsupported BPIC mode, when decoded, then it is refused by name.

## Remaining container requirements (not implemented)

Before registering a reader or writer, establish byte order of the dimensions and chunk fields, exact chunk length accounting and any padding, palette count/colour representation, frame rate or lack thereof, and whether other chunk kinds exist. Determine which DFRM byte range contains the commands and whether any extra header or terminator is present. Never scan compressed payloads for apparent ASCII tags to infer packet boundaries.

Once confirmed, demux complete BPIC/DFRM chunks lazily, preserve packet bytes, use the textual codec identity maelstrom-anm, identify intra versus dependent frames, and report truncation without emitting partial packets. Implement a packet-copy writer with exactly the same framing; the issue identifies this as a playback format, so a separate new-picture encoder is not promised. Unknown chunks and unsupported streams must be refused explicitly rather than discarded. Do not invent audio, palette update chunks, a seek index or timing if the corpus does not support them.

## Sources and validation

- [MultimediaWiki: Maelstrom ANM](https://wiki.multimedia.cx/index.php/Maelstrom_ANM), revision 16059: payload grammar and chunk names.
- [Kostya's April 2025 notes](https://codecs.multimedia.cx/2025/04/): corroborates intra/inter RLE.
- [TrID definition](https://github.com/digipres/digipres.github.io/blob/a94ad492780f717ae2b3157b6e61f6ac5bd7b86f/_sources/registries/trid/triddefs_xml/defs/a/anm-mldemo.trid.xml): scan of nine files establishes both signature offsets and DFRM.
- [NihAV game tool](https://nihav.org/game_tool.html): GPL-3.0 according to #1316; oracle only, no source copied. The release page is accessible, but the archive could not be downloaded.
- [FFmpeg sample index](https://samples.ffmpeg.org/game-formats/anm-maeldemo/) and [dexvert mirror](https://sembiance.com/fileFormatSamples/video/maelstromANM/): nine listed samples; binary downloads were unavailable.

Tests for the isolated primitives use constructed command bytes and expected indices, not oracle-captured data. No claim of real-file conformance, palette expansion, audio support or mux compatibility is made. Keep the missing-formats entry and support table unchanged until the container actually works.

## Reproducing the corpus investigation

NihAV first added this format in [release 0.4.0](https://nihav.org/game_tool.html) (June 2025). The original sample directory's readme identifies the files as coming from the maeldemo directory on a demo CD-ROM. The mirror has matching listed sizes; verify the bytes before treating a mirror file as the same sample.

Expected MD5 fingerprints from the [original corpus manifest](https://samples.ffmpeg.org/game-formats/anm-maeldemo/md5sum), and byte lengths listed by the [mirror](https://sembiance.com/fileFormatSamples/video/maelstromANM/). MD5 is used here only for corpus identity, not security.

| Sample | Bytes | MD5 |
| --- | ---: | --- |
| mldemo1.anm | 142231 | 07517b577079ad7396a46dd3473ac1e1 |
| mldemo2.anm | 176044 | e8de5cfa9fb854f931b445b91725ccde |
| mldemo3.anm | 289152 | 9fe982bd45dcff5d316420ec869b21a8 |
| mldemo4.anm | 55195 | 9eaebb9bd77cd18a62886bf18be6d533 |
| mldemo5.anm | 110314 | a5add0d9c68118a193684755ff4c7789 |
| mldemo6.anm | 189766 | e134e6ad5a1a1f83f8393fb75e77240e |
| mldemo7.anm | 83494 | d0e1535ad09879cf31db458e899d9e22 |
| mldemo8.anm | 108689 | 087ccf79dc228ddcd530dfd11c2240f7 |
| mldemo9.anm | 51388 | 03cbc10a80190966f3afd9407ece24e0 |

Start with mldemo9.anm, the smallest sample. Record the first 32 bytes, the exact root length, the first BPIC end offset and the first DFRM header. Check each candidate length convention against the entire file and all nine files, not just the first apparent tag. Compare the resulting dimensions, palette and frame boundaries with the GPL oracle's observable output; retain the resulting factual layout and expected frame hashes, not its implementation code.

On a network-enabled development machine, download the corpus and verify the manifest:

```sh
base=https://samples.ffmpeg.org/game-formats/anm-maeldemo
mkdir -p maeldemo
cd maeldemo
curl --fail --location --remote-name "$base/md5sum"
curl --fail --location --remote-name "$base/readme.txt"
for n in 1 2 3 4 5 6 7 8 9; do
  curl --fail --location --remote-name "$base/mldemo$n.anm" || exit 1
done
md5sum -c md5sum
xxd -l 32 mldemo9.anm
```

Build the separately downloaded NihAV release using its documented Rust toolchain, then run `na_game_tool -f maelstrom-anm mldemo9.anm mldemo9.avi`. Confirm actual supported output and extract frame-level hashes with an independent AVI reader. Do not infer audio or timing metadata solely from AVI conversion defaults.

Binary retrieval was retried against the original sample server, mirror and older oracle release; the indexes and manifest are reachable but binary retrieval is still blocked. No corpus hash in this table was computed locally; the expected values are the publisher's manifest.
