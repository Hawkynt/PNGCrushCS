# AJPG camera Motion JPEG (#1423)

## Sources and scope

Jack Dunford's [FFmpeg decoder proposal, 24 April 2026](https://www.mail-archive.com/ffmpeg-devel@ffmpeg.org/msg188776.html) is LGPL-2.1-or-later (sourcing rung 1). It supersedes the description-only [MultimediaWiki page](https://wiki.multimedia.cx/index.php/AJPG) as implementation evidence. The [public corpus](https://samples.ffmpeg.org/V-codecs/AJPG/) lists 640ajpg.avi and jackoff1.avi. Neither vendor decoder nor proposed FFmpeg decoder has been executed for this work.

## Packet contract

- Video FourCC AJPG, case-insensitive; preserve container timing and opaque AVI/MOV sample-description data. No separate codec-private tables are documented.
- A packet contains a JPEG starting at SOI (a leading prefix may be skipped). Ordinary JPEG with DHT and no Bayer signature is decoded normally.
- The Bayer variant stores four independent eight-bit DCT planes. A legacy SOF0 declares the final even width and height and four components sampled 2x2; normalize dimensions to half and all sampling factors to 1x1 before decoding. Already normalized four-component frames use 1x1 sampling and half dimensions. Each decoded plane is one parity position in a 2x2 mosaic, in raster order.
- APP1 payload starts with EPJPGBYR; byte 9 selects RGGB (0), GBRG (1), BGGR (2), GRBG (3). Missing signature defaults to RGGB for the four-plane legacy format; unknown explicit patterns are refused.
- Missing DHT is reconstructed using JPEG T.81 Annex K DC/AC tables 0 and 1. Quantization tables remain in the packet. Decode raw components, not CMYK-converted RGB. Weave then bilinearly demosaic using the shared image library; the output is RGB24. Vendor BGR24 equivalence is not established.
- Empty packets produce no picture, independent nonempty packets can be decoded after a seek; no delta syntax is evidenced. Reject malformed headers, unsupported precision/sampling and excessive dimensions (64 Mi pixels). Require EOI; truncated packets are refused rather than guessed.
- Experimental writer: generate independent RGGB Bayer frames from RGB input by sampling the corresponding channel at each pixel. Split the four parity planes, encode with shared baseline grayscale DCT at quality 85, use Annex K tables, omit DHT, and write legacy SOF0 and APP1 marker. Only positive even dimensions are supported; odd dimensions cannot be expressed as four equal parity planes in this layout. Lossy JPEG and Bayer subsampling are inherent; no arbitrary-image per-pixel error bound is claimed. A uniform neutral image should round-trip within 3 levels per channel. Unknown APP1 fields are zero in generated packets; vendor acceptance is unverified.

## Observable behavior

Given AJPG video (not audio or an unrelated tag), the codec accepts it. Given an ordinary JPEG packet, it returns the same image as Motion JPEG. Given a constructed four-plane zero-coefficient legacy packet, it reconstructs a neutral 128 image at the declared full dimensions. Given a truncated header or unsupported pattern, it refuses it. Given an empty packet, no frame is emitted. Given a uniform neutral even-sized image, encoding emits a key packet with AJPG identity and the above bounded round-trip. Given odd geometry, encoding refuses it by name.

## Remaining conformance

Compare both public files against vendor BGR24 output, verify APP1 fields and encoder output with an independent reader, establish actual delta/repeat behavior if present, check real AVI/MOV extradata and viewer integration. The proposal's Bayer output and the vendor's color reconstruction are not necessarily identical.
