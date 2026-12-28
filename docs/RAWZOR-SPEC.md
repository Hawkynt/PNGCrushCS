# Rawzor RWZ specification

Issue [#615](https://github.com/Hawkynt/PNGCrushCS/issues/615) tracks the reader
and writer. A complete RWZ decode restores the original camera RAW file byte
for byte, including its original file structure, sensor storage and metadata.
That file can then enter the existing camera-RAW reader. The RWZ writer takes
an original RAW file as its input to the reversible archive operation.
[Rawzor product information](https://rawzor.com/rawzor/).

## Reference implementation

The [public SDK archive](https://www.squeezechart.com/sdk.7z), linked from the
[XnView discussion](https://newsgroup.xnview.com/viewtopic.php?t=36150), contains
vendor libraries for Linux, Windows and macOS and C headers for the five
public entry points. The archive is dated 2010-02-20 internally and has SHA-256
`a9e186d51ff60d34b7ebaa687d966a5161880c4c9467c263cb35d8d1769a9d52`.
`linux_x64/rwz_sdk.so` has SHA-256
`ecb5fa294b9d258ba9148d471f91294ebb899d4c2971d112da29930abba71b66`.
It runs on modern Linux and reports maximum required version 47. The API reads
the header, reconstructs the metadata, reconstructs metadata and thumbnail, or
decompresses the entire RAW. The archive has no public compression entry point.
No runnable original compressor or original compressed sample was found. The
Canon EOS D30 vector below was authored independently and restored by the SDK.
Use the SDK as an external oracle and [ExifTool's metadata reader](https://github.com/exiftool/exiftool/blob/master/lib/Image/ExifTool/Rawzor.pm)
to cross-check header parsing. REA and headless Ghidra established the three
section offsets in the original SDK's file-open and decode methods.

## Header

Integers are little-endian. The readable version is governed by the required
version field. The creator version records which tool produced the file.

| Offset | Bytes | Field |
| ---: | ---: | --- |
| 0 | 6 | ASCII `rawzor` |
| 6 | 2 | Required reader version in hundredths, e.g. 47 for 0.47 |
| 8 | 2 | Creator version in hundredths |
| 10 | 8 | Complete compressed file size |
| 18 | 8 | Size of the restored camera RAW file |
| 26 | 12 | Three unresolved 32-bit words. Synthetic metadata vectors use zero. |
| 38 | 8 | Absolute metadata section offset |
| 46 | 8 | Absolute thumbnail section offset |
| 54 | 8 | Absolute sensor section offset |

The SDK `m_rwz_check` returned 0 and the declared original size from a 46-byte
prefix with required version 47, even when the creator was 48. Required
version 48 returned 2, and a different signature returned 1. Header recognition
is independent of successful decoding and does not verify the declared file
extent. A complete reader must validate sections against the actual input.
The 0.47 SDK also restored the D30 reference when its required-version field
alone was set to 40, 45 or 46. These probes retain the 0.47 writer and payload.
The layout emitted by older releases remains unverified.

The SDK's archive-writing routine at ELF `0x3a710` places the sensor section
immediately after the 62-byte header, followed by the thumbnail and then the
metadata. The public SDK omits the Canon sensor-writing body. Its full decoder
restores the D30 reference in that section order and in the reference vector's
metadata-first order. New archives use the SDK's section order and readers
follow the stored offsets.

## Metadata section

The metadata section begins with a 44-byte header followed immediately by a
bzip2 stream. The stream expands to the concatenation of three disjoint ranges
from the original file, followed by any auxiliary bytes. End offsets are
exclusive.

| Section offset | Bytes | Field |
| ---: | ---: | --- |
| 0 | 8 | End of first range, whose start is zero |
| 8 | 8 | Start of second range |
| 16 | 8 | End of second range |
| 24 | 8 | Start of third range, whose end is the original file size |
| 32 | 4 | Auxiliary byte count at the end of the expanded metadata |
| 36 | 4 | Expanded byte count |
| 40 | 4 | Size of the following bzip2 stream |

Require monotone offsets within the original size. The sum of the three range
lengths and the auxiliary byte count must equal the expanded byte count. For
metadata-only extraction, the two intervening ranges are zero-filled. Full
decompression restores the thumbnail and sensor data to their original offsets.

SDK function `0x39b90` reads the auxiliary suffix into a separate buffer after
the three ranges. Function `0x394f0` writes the corresponding byte count and
appends that buffer before bzip2 compression. The SDK restored the complete D30
capture with either a one-byte or a 17-byte auxiliary suffix. Given a Canon
Huffman archive with an auxiliary suffix, reconstruction consumes exactly its
declared decompressed length and returns the original CRW. An unchanged archive
retains the suffix bytes when saved. New archives from CIFF use an empty suffix.

## Native metadata vectors

Use the [Canon EOS D30 CRW from RAW-Samples](https://www.rawsamples.ch/index.php/en/canon),
`RAW_CANON_D30_SRGB.CRW`, 3,120,810 bytes with SHA-256
`6a58e2cda297b370ac2a83945cf1adee14737f854e9b68970b7965fa4fd85667`.
Construct a version-47 envelope with metadata at offset 62 and both remaining
section offsets at the end of the file. Compress the concatenated ranges using
bzip2 level 9 and set the unused words to zero. The isolated native SDK's
`m_rwz_get_meta_only` returned 0 for each test.

| First end, second start, second end, third start | Expected native output |
| --- | --- |
| All four equal the source length | Exact original CRW bytes |
| 512, 544, 576, 608 | Exact original bytes except zero-filled ranges `[512,544)` and `[576,608)`. SHA-256 `e38a1c4fb869efa2f7bec1671c186d850445ee1a21cb2ad6c42fabd0c6101ce8`. |

Given an original-compressor RWZ, full decompression must reproduce its RAW
counterpart byte for byte. Given a newly encoded RWZ, the vendor SDK must
reproduce the exact input RAW bytes. The metadata vectors establish neither
sensor nor thumbnail encoding. Complete compatibility depends on defining
those streams for each supported camera representation and version dialect.

## Thumbnail and sensor dispatch

The version 0.47 Linux x64 SDK reads all three offsets in the shared
setup at ELF address `0x3a010`. Metadata-plus-thumbnail reconstruction
then uses the second offset, through `0x391e0`. The full decoder first
seeks to the third offset for sensor reconstruction, then uses the second
offset for the thumbnail, through `0x3a350`. The decoder identifies the
camera file from the reconstructed metadata and selects camera-specific
callbacks. Thumbnail handling depends on the detected image and on the
metadata surrounding the thumbnail.

The public D30 CRW contains a 133,194-byte JPEG at offset 2,983,166.
Build a version-47 envelope with a bzip2 stream covering the first 26 bytes
of the RAW plus its suffix from offset 3,116,360. Place the original JPEG
immediately after the metadata section and 133,194 bytes of `0xa5` after
the JPEG. With the second offset pointing to the JPEG and the third to
the sentinel, the SDK metadata-plus-thumbnail call returns 0. The output
range `[2983168,3116360)` matches the start of the supplied JPEG,
through 133,192 bytes. Swapping the two offsets puts the same count of
sentinel bytes in that range. The two bytes preceding the reconstructed
range are zero in both tests. These vectors distinguish the two offsets.
The Canon CIFF layout below defines the JPEG boundary and sensor entropy stream
used for full reconstruction.

The Canon CIFF compressed callback (ELF `0x1fd00`) and the unpacked
16-bit callback (`0x22c70`) initialize five independent residual models
through the same routine (`0x142b0`). In the unpacked path, four models
serve the camera's color-filter positions and the fifth serves samples in
the top and left margins. At each output row all five models advance their
row state. The callback restores samples in the camera file's original
packing and byte order. The Canon path re-emits Canon's block coding,
including the low-bit plane when signaled. Matching either path requires
the residual decoder as well as the original-camera repacker.

## Shared sensor model

At each column, let A be the sample to the left in the current model row, and B, C
and D be the samples above, above left and above right in the previous model row.
The initial row buffers and guard samples are zero. Form the linear estimate `A + B - C`.
Select the nearest of A, B and C to that estimate. Resolve ties in that order.
The gradient vector is `(D - B, B - C, C - A, selected - linear)`.

For the validated sample ranges of 256, 4096, 16384 and 65536 values, let
`q = floor((range + 127) / 256)`. The upper bounds of the first three nonzero
magnitude buckets are `q + 2`, `4q + 3` and `17q + 4`. Magnitudes above the last
bound use the fourth bucket. Represent zero as digit 0, a negative bucket `n` as
`2n - 1` and a positive bucket as `2n`. The four digits form a base-nine index,
with the first gradient in the highest place.

Negating all gradients shares the same model context with the opposite sign.
To reproduce the native context numbers, enumerate the 6,561 digit tuples in
ascending base-nine order. Give each previously unassigned tuple and its
sign-reversed counterpart the next context number, starting at zero. The first
nonzero gradient sets the sign. This yields 3,281 contexts. Within each context,
columns also select independent state in groups of 512 model samples.

Each context starts with a count of one, an absolute-error sum of
`max(2, floor((range + 32) / 64))`, and zero signed-error sum and correction.
Initialize the Rice parameter `k` to the smallest value with `2^k` at least
the absolute-error sum. Before each symbol, decrease `k` by one if the
absolute-error sum is less than `count × 2^(k - 1)` and `k > 0`. Then increase
it by one if the sum exceeds `count × 2^k` at the resulting `k`. Multiply the
context correction by the context sign, add it to the selected predictor, and
clamp the result to the sample range.

Read bits most significant first. Count zero bits up to the terminating one.
Below the escape cutoff, append the next `k` bits to obtain
`(zero count << k) | low bits`. At or above the cutoff read a fixed-width value
and add one. For the validated ranges the fixed width is `log2(range)` and the
cutoff is three times that width minus one. Map even unsigned values to
nonnegative residuals by halving and odd values to `-(value + 1) / 2`.
When `k = 0` and twice the signed-error sum is at most minus the count, transform
the residual to `-residual - 1`. Multiply the residual by the context sign,
add it to the clamped predictor, and wrap the sample within the stated range.

Add the signed residual before the context sign to the signed-error sum and its
magnitude to the absolute-error sum. If the pre-increment count is 64, halve the
count and both sums using arithmetic shifts. Increment the count. If the signed
sum is at most minus the count, decrement the correction down to −1024 and add
the count to the signed sum, with a lower limit of one minus the count. If the
sum is positive, increment the correction up to 1023 and subtract the count
from the sum, with an upper limit of zero. Save the resulting context state and
the reconstructed sample. At the start of each file row, a model that consumed
samples swaps its row buffers and resets its column cursor. The recycled row
buffer and context state retain their contents.

### Controlled SDK verification

Headless Ghidra established the predictor, parameter selection and bit-consumption
rules in ELF functions `0x140c0`, `0x14500`, `0x14720`, `0x3cc40` and
`0x3dff0`. Calls into the unmodified Linux SDK matched all 6,561 native context
entries and 1,500 predictor/context cases across four sample ranges and five
columns. The native sensor model also matched 16,384 samples from independently
encoded flat, smooth, low-noise and random multirow sequences. These checks cover
the shared model and its row state. The file wrapper can select other
camera-specific paths and bit-reader options.

For a zero-initialized 256-value model with eight active columns, the bitstream
`92 5c 49 7f 49 54 bd 96 10 90` reconstructs these three rows:

```text
0 0 0 1 3 254 254 255
0 0 1 1 3 253 250 255
0 0 1 1 3 249 253 255
```

## Canon CIFF sensor layout

The Canon callback `0x1fd00` reads one bit before the sensor samples. Set it to one
for the 12-bit low-plane layout. The following parameters were observed in the SDK
while it restored original camera images.

| Camera | Stored columns | Stored rows | Top margin | Left margin | Huffman pair in reference |
| --- | ---: | ---: | ---: | ---: | ---: |
| EOS D30 | 2224 | 1456 | 6 | 48 | 1 |
| EOS D60 | 3152 | 2068 | 12 | 64 | 0 |
| EOS 10D, EOS 300D DIGITAL, EOS DIGITAL REBEL | 3152 | 2068 | 12 | 64 | 0 |
| PowerShot G1, PowerShot S30 | 2144 | 1560 | 8 | 4 | 1, 0 |
| PowerShot G2, PowerShot S40, PowerShot S45 | 2376 | 1728 | 6 | 12 | 0 |
| PowerShot G3 | 2376 | 1728 | 6 | 12 | 1 |
| PowerShot G5, PowerShot S50, PowerShot S60 | 2672 | 1968 | 6 | 12 | 1, 0, 1 |
| PowerShot G6, PowerShot S70 | 3160 | 2344 | 12 | 44 | 0 |
| PowerShot Pro1 | 3344 | 2484 | 6 | 4 | 1 |

A sample in
either margin uses model 4. In all other positions let `x` and `y` count from
those margins and select two bits from `0xb4b4b4b4` at bit index
`4 × (y mod 8) + 2 × (x mod 2)`. Emit samples in file raster order into one
shared bitstream, using the selected model's next column. Advance all five
models at each file row boundary. The original SDK reconstructs the low two
bits at file offset 26 and re-encodes the ten high bits with the Canon Huffman
table pair stated in CIFF record `0x1835`, beginning at
`540 + sensor sample count / 4`.

Model the stored Canon sample values. On 2672-column 12-bit sensors, raster
development adds two to values below 512. The archive leaves those stored values
intact, so the original low-bit plane and Huffman stream can be reconstructed.
Given a CIFF with that sensor width, a full archive round trip must preserve
the original bytes even where the developed sensor values differ.

After the final residual, align to a byte and store the original CIFF padding
literally. With a low-bit plane, this is the 514 bytes between that plane and
the Canon Huffman stream. With the leading flag clear, the sensor has ten bits
and no low plane. Its literal tail contains bytes `[0,540)` of the CRW. The
native SDK restores those bytes after re-encoding the Huffman stream.

The middle metadata range starts at the end of the reconstructed Canon Huffman
stream. It includes any trailing bytes of CIFF sensor record `0x2005`, then the
JPEG marker header of record `0x2007` through its Start of Scan segment. The SDK
can also restore archives whose metadata starts slightly earlier in the sensor
record, provided those stored bytes agree with the reconstructed sensor bytes.

## Native whole-file vectors

The original JPEG begins at offset 2,983,166 and has 133,194 bytes. The SDK's
literal thumbnail callback parses the JPEG marker header from the metadata and
copies the thumbnail payload beginning after the Start of Scan segment. This
file's header is 589 bytes, so keep `[2983166,2983755)` in the metadata and put
`[2983755,3116360)` in the thumbnail section. The metadata also includes
`[0,26)` and `[3116360,3120810)`. Keep the final EOI marker in the literal
thumbnail section.

Fill the header with required and creator version 47, set the three unresolved
words to zero, and place the metadata, thumbnail and sensor sections in that
order immediately after the 62-byte header. With bzip2 level 9 and the model
above, the residual stream before the literal padding is 2,625,521 bytes with SHA-256
`6e1899b01511e99f5438024a77d701710c460165b30988dfa509efb0c73023b3`.
The complete 2,761,701-byte RWZ has SHA-256
`7376df9ec8e8ec65ed198fced38b192e1766a9b74cab50a9b28e55bb5826d866`.
The public SDK returned 0 and restored all 3,120,810 original CRW bytes,
including the complete sensor payload, thumbnail and metadata.

Reorder the same sections to sensor, thumbnail and metadata and update the
three offsets to obtain the 2,761,701-byte native-order vector with SHA-256
`b7361b9ae1a9950d609bfa271f307a995f3a0adfd7891e020c57f2b8ffea107f`.
Appending the 17 ASCII bytes `auxiliary payload` inside the expanded metadata
and updating both metadata lengths produces a 2,761,689-byte vector at bzip2
level 9 with SHA-256
`12101e2add92112339a82f7e30e200ac436ae702774574efa62185d6370b0e5e`.
The SDK restored the complete D30 CRW from both files. Use the second archive
as `RAWZOR_D30_AUX_ARCHIVE`.

Given an archive for the independent [raw.pixls.us D30 capture](https://raw.pixls.us/getfile.php/1307/nice/Canon%20-%20EOS%20D30%20-%20RAW%20%283%3A2%29.CRW),
the SDK must reproduce all 2,993,260 original bytes, including the first
byte of the literal padding. This case exposed the byte-aligned tail after
the adaptive code.

| Original camera sample | Original CRW bytes | SHA-256 of reference RWZ |
| --- | ---: | --- |
| [EOS D60](https://raw.pixls.us/getfile.php/2010/nice/Canon%20-%20EOS%20D60%20-%20RAW%20%283%3A2%29.CRW) | 8,591,234 | `5a601ef7a7f79bdf83f09359814b6024a6ec2cd6af4fb69edb9325040dc16dfb` |
| [EOS 10D](https://raw.pixls.us/getfile.php/2027/nice/Canon%20-%20EOS%2010D%20-%20RAW%20%283%3A2%29.CRW) | 7,787,330 | `8f4f97dc0bb763ae4bc7273ac1c7bb73d2018300e47119acd383307b7b7450d8` |
| [EOS 300D DIGITAL](https://raw.pixls.us/getfile.php/1983/nice/Canon%20-%20EOS%20300D%20-%20RAW%20%283%3A2%29.crw) | 9,056,348 | `a64592d7b35d57bca542e86db66a6f801d2fbe72be5a8978649e986b83a3de71` |
| [EOS DIGITAL REBEL](https://raw.pixls.us/getfile.php/1308/nice/Canon%20-%20EOS%20Digital%20Rebel%20-%20RAW%20%283:2%29.CRW) | 10,153,786 | `b3c1a58d9e53dda446ee1d9003c55542f2884ca02dbc22191e3db3723d6e91fb` |
| [PowerShot G1](https://raw.pixls.us/getfile.php/2073/nice/Canon%20-%20PowerShot%20G1%20-%20RAW%20%284%3A3%29.crw) | 2,300,702 | `717222dc7d2425b2fd7cef968949e19d02a028cac237ec9340e763047a9ac17e` |
| [PowerShot G2](https://raw.pixls.us/getfile.php/695/nice/Canon%20-%20PowerShot%20G2.CRW) | 3,350,332 | `52e125d22400549c92c0ad4c131549073227a788e00549f896bcffa158c132d1` |
| [PowerShot G3](https://raw.pixls.us/getfile.php/684/nice/Canon%20-%20PowerShot%20G3.CRW) | 4,008,482 | `ef0bb3f31b2d7983b9daa9fa44e5e5896dd461c5b8829c4f187129c3e2bdfa40` |
| [PowerShot G5](https://raw.pixls.us/getfile.php/1746/nice/Canon%20-%20PowerShot%20G5%20-%20RAW%20%284%3A3%29.CRW) | 4,894,440 | `c0b8b43c8a776a7f606b84c9d542d00f6742e58241fe8649d12e07b96f1ecd39` |
| [PowerShot G6](https://raw.pixls.us/getfile.php/4226/nice/Canon%20-%20PowerShot%20G6%20-%20RAW%20%284%3A3%29.CRW) | 8,052,032 | `0a19c748d92f4029a24562e7cd4e310e15625108ba204afebc40dc683fe5c6f2` |
| [PowerShot Pro1](https://raw.pixls.us/getfile.php/555/nice/Canon%20-%20PowerShot%20Pro1.CRW) | 8,163,966 | `27f967b2336d64f0067863179ba77c3e07d210405a7828288ed31bf447bd81de` |
| [PowerShot S30](https://raw.pixls.us/getfile.php/611/nice/Canon%20-%20PowerShot%20S30.CRW) | 2,795,766 | `ff11f953e0cd846fce3211cf40355924bbf3439b2e0ead4181ef5aa7fc238e7d` |
| [PowerShot S40](https://raw.pixls.us/getfile.php/670/nice/Canon%20-%20PowerShot%20S40.CRW) | 3,461,768 | `77a3944f74a6b4e82716a127e1aa734d9f1d3d0510ee04991250ba9f57269689` |
| [PowerShot S45](https://raw.pixls.us/getfile.php/710/nice/Canon%20-%20PowerShot%20S45.CRW) | 4,518,302 | `be362aeaac42d21b3cc56910d12bcd7fa3598e3a860fc7ec48559d1d72853ed5` |
| [PowerShot S50](https://raw.pixls.us/getfile.php/604/nice/Canon%20-%20PowerShot%20S50.CRW) | 5,615,228 | `252c23d078c52c2663082db4a5926eaae1870fe54018211b2eb28c7ee53dab37` |
| [PowerShot S60](https://raw.pixls.us/getfile.php/559/nice/Canon%20-%20PowerShot%20S60.CRW) | 4,857,494 | `6e2d4b97fc52fe6c93294fd3dd2d2d5223fb59e2eae7360bb5749d7c9dc0b6c2` |
| [PowerShot S70](https://raw.pixls.us/getfile.php/630/nice/Canon%20-%20PowerShot%20S70.CRW) | 9,136,404 | `8c73c646aff5d461a1936865943c00a176f4c7943f4bbaf79cf3f30537a4a7c4` |

The table's archives preserve the last four bytes of the sensor record in the
middle metadata range. The SDK recovered each original file byte for byte.
The G1, G2, S30 and S40 originals have 10-bit sensors. The other captures in
the table have 12-bit sensors. Conformance tests also exercise the other depth
using a synthetic sensor in each camera file's original CIFF layout.

`RawzorFile.FromRawBytes` wraps the original CIFF bytes. `FromSpan` restores
an archive, and `RawBytes` exposes the camera file without demosaicing.
The image registry loads the supported Canon archives for display. Tests accept
the CRW and independently authored RWZ in `RAWZOR_D30_SAMPLE` and
`RAWZOR_D30_ARCHIVE`. Use the same variable pattern for `D60`, `10D`, `300D`,
`REBEL`, `G1`, `G2`, `G3`, `G5`, `G6`, `PRO1`, `S30`, `S40`, `S45`,
`S50`, `S60` and `S70`. Set `RAWZOR_SDK` to compare freshly written
archives with the vendor library.

The full-file checks compare the stored samples through byte-exact CRW
reconstruction. The managed CRW display path treats PowerShot G1, Pro90 IS
and Pro70 as four-channel mosaics. It uses their D65 white-balance
multipliers and 3 × 4 linear sRGB transforms from LibRaw 0.22.3, the
original CFA phase at the crop origin, bilinear interpolation and the sRGB
transfer curve. This is a D65 preview of the decoded sensor. Camera-specific
as-shot white balance and rendering settings are preserved in the archive. [LibRaw Canon camera profiles](https://raw.githubusercontent.com/LibRaw/LibRaw/master/src/metadata/identify.cpp).

## Canon PowerShot Pro90 IS Huffman sensor

The SDK uses the Canon Huffman callback for the Pro90 IS with stored geometry
1944 × 1416, zero top and left margins and filter word `0xb4b4b4b4`. Three
independent 10-bit captures restored exactly with Huffman table indices 0 and 2.
The `P90HMU.CRW` capture with table pair 2 produced a 2,259,776-byte archive with SHA-256
`d1be765bd21fbd2bbeae58cf8f908e740e09c6f3689d601cbf509fd414862843`.
The Canon crop and JPEG scan boundaries use the same CIFF records as the other
Huffman cameras. The SDK also restored synthetic Pro90 CIFF fixtures with all
six combinations of the three table pairs and both sensor depths. The tests
use `RAWZOR_P90_MUSEUM_SAMPLE`, `RAWZOR_P90_POSTER_SAMPLE` and
`RAWZOR_P90_DPREVIEW_SAMPLE` for the three original captures, with corresponding
`_ARCHIVE` variables for the independently authored files. [Imaging Resource original captures](https://old.imaging-resource.com/PRODS/P90/P90PICS.HTM). [DPReview original capture](https://www.dpreview.com/reviews/5199576829/canonpro90/).

## Canon PowerShot Pro70 packed sensor

The Pro70 uses a separate packed-sensor layout. Its CIFF sensor record begins
at offset 26, contains 1,986,560 bytes and has no embedded JPEG thumbnail. The
stored 1552 × 1024 sensor has ten bits per sample. Within each row concatenate
the samples most significant bit first, then store each consecutive 16-bit word
little-endian. There are no margins. Use the same color-model index formula as
the Canon Huffman layout with the filter word `0x1e4b4e1b`. The residual model
uses 4,096 levels even though the source samples fit in ten bits. There is no
leading low-plane flag or trailing literal CIFF padding in the sensor section.
Put the thumbnail offset at the end of the archive and keep the original
bytes before and after the sensor in the bzip2 metadata. The last three range
words are each `1986586`. The end offset denotes an empty thumbnail section.
The camera has no `0x1031` crop record or `0x1835` Huffman table record. Its
`0x1810` image record declares a display size of 1536 × 1024. The display
uses this size, starting from the top left of the 1552 × 1024 stored raster.

Headless Ghidra identified the SDK's word packing in ELF function `0x210f0`.
The 953,243-byte reference RWZ has SHA-256
`53d216ca2711bfb2cc6f0fb54d25dbfefd012ebc2083b8c11756f8c5614ec0f2`.
The SDK restored all 1,987,400 bytes from the original capture, including
when decoding an archive produced by the managed writer. Set
`RAWZOR_PRO70_SAMPLE` and `RAWZOR_PRO70_ARCHIVE` for the conformance test.
Other camera-specific streams, older version dialects and a native encoder
comparison remain open.
[Pro70 capture](https://raw.pixls.us/getfile.php/572/nice/Canon%20-%20PowerShot%20Pro70.CRW).

LibRaw 0.22.3 independently unpacked the following three original captures.
Each fingerprint covers the complete stored raster as row-major little-endian
unsigned 16-bit samples before black subtraction or color conversion. All
three cameras use the four filter channels G, M, C and Y in that channel order.

| Capture | Filter word | Black level | SHA-256 of stored samples |
| --- | --- | ---: | --- |
| G1 | `0xb4b4b4b4` | 31 | `2316b72fd8d84cff2abbac1e56d9a6ea76997ee9a4182a040d9e261735393ba2` |
| Pro90 IS `P90HMU.CRW` | `0xb4b4b4b4` | 31 | `aba21dd7382d0fe740895e3870503dabf803732bb5c1c3a5aef8994002c90da2` |
| Pro70 | `0x1e4b4e1b` | 34 | `a9f3705510744ae73db28b5db1a821b1218df6ebc5ecc970de86bf7687bcc2c6` |

## Nikon D700 uncompressed TIFF sensor

The 12- and 14-bit uncompressed Nikon D700 files share big-endian TIFF
metadata, a stored raster of 4288 × 2844 samples and a 4284 × 2844
active image beginning at column 2. Sensor strips are adjacent in storage
order. The 12-bit file packs adjacent pairs into three bytes, most significant
sample and bit first. The 14-bit file stores each sample in a big-endian
16-bit word. Both modes preserve all columns, including the masked margins.

The 12-bit callback is at SDK ELF `0x1d830` with packing flags `0x80`.
It uses a 4096-level residual range and a model width of 4286. The
14-bit callback at `0x22c70` uses 16384 levels and a model width of 4288.
Both use the four-phase model with filter `0xb4b4b4b4`, left margin 2 and
top margin 0. There is no depth flag or literal sensor padding.

The JPEG preview precedes the sensor in both original files. Its sub-IFD
states the offset and length without TIFF width and height tags. The first
metadata range ends at the JPEG scan. The middle range holds the bytes
between the JPEG and sensor, and the final range starts after the last
sensor strip. Copy the JPEG scan bytes verbatim through the end of the
original preview record. The RWZ archive keeps its sensor, thumbnail,
metadata section order.

The SDK returned success and reproduced every original byte for both
independently authored archives. Given either production NEF, when an archive
is written, then this reader and the native SDK restore the complete original.
Given either reference archive, when the registry opens it, then the active
4284 × 2844 picture is available. The preview uses the Nikon D700 D65
multipliers and XYZ-to-camera transform from LibRaw 0.22.3. Set
`RAWZOR_NIKON_D700_12_SAMPLE` and `RAWZOR_NIKON_D700_12_ARCHIVE` for the
12-bit test and use the corresponding `14` variables for the 14-bit test.

| Original capture | Original bytes | Authored archive bytes | Archive SHA-256 |
| --- | ---: | ---: | --- |
| [D700 12-bit NEF](https://raw.pixls.us/getfile.php/2256/nice/Nikon%20-%20D700%20-%2012bit%2012bit%20uncompressed%20%283%3A2%29.NEF) | 20,199,520 | 12,031,257 | `591f6105add0c0830e3b484aad750d97339949352393580e1f8ce3df51c33f26` |
| [D700 14-bit NEF](https://raw.pixls.us/getfile.php/2251/nice/Nikon%20-%20D700%20-%2014bit%2014bit%20uncompressed%20%283%3A2%29.NEF) | 26,328,000 | 15,273,056 | `f4918ce7567ccfaca0d11252d59086a2a3da18a9a68d41fa836dddc2626caef4` |

## Nikon D700 Huffman-compressed TIFF sensor

The four original D700 samples have TIFF Compression 34713, one
4288 × 2844 CFA strip, and the same active image, filter word, margins
and JPEG placement as the uncompressed profile. All four use SDK
ELF callback `0x17280`. The Nikon type 3 MakerNote contains a TIFF
header at byte 10 relative to its `Nikon\0` signature. Its first IFD
contains the sensor coding record in tag `0x0096` of type UNDEFINED.
MakerNote offsets are relative to that inner TIFF header. Read the
record's first two bytes as independent version bytes. In the D700
samples the entire record is big-endian.

| Record offset | Size | Meaning |
| ---: | ---: | --- |
| 0 | 2 | `46 30` for the observed lossless streams, `44 20` for the observed lossy streams |
| 2 | 8 | Four unsigned 16-bit differential predictor seeds in row-parity, then column-parity order |
| 10 | 2 | Count field; for `44 20` this is the number of curve knots |
| 12 | 2 × count | Curve knots for `44 20`, used for display development |
| 562 | 2 | Row at which to switch the lossy Huffman table for `44 20`; zero keeps a single table |

Use the first two bytes and TIFF BitsPerSample to select the initial
table. If the second table is selected, switch before reading or
writing the first sample of the specified row. The switch leaves both
differential predictors and all five Rawzor models in their existing
states. Given `44 20` with 257 knots, place knots at indices spaced by
`(1 << BitsPerSample) / 256` and interpolate intermediate values with
integer division. Preserve the entire record in the reconstructed NEF.
Use **unmapped** sample indices for the archive, including in the lossy
mode. Applying the display curve before archive encoding discards
information needed to reconstruct the NEF.

### Nikon strip coding

Use canonical MSB-first Huffman codes. Each count sequence below starts
at length one. Missing counts at longer lengths are zero. Symbols are
hexadecimal bytes in canonical code order. These tables are stored at
SDK ELF address `0x40140` and agree with the Nikon tables in
[LibRaw's NEF decoder](https://github.com/LibRaw/LibRaw/blob/0.22.0/src/decoders/decoders_dcraw.cpp).

| Mode | Code counts by length | Symbols |
| --- | --- | --- |
| 12-bit lossy, initial | 0 1 5 1 1 1 1 1 1 2 | `05 04 03 06 02 07 01 00 08 09 0b 0a 0c 0d` |
| 12-bit lossy, after switch | 0 1 5 1 1 1 1 1 1 2 | `39 5a 38 27 16 05 04 03 02 01 00 0b 0c 0c` |
| 12-bit lossless | 0 1 4 2 3 1 2 | `05 04 06 03 07 02 08 01 09 00 0a 0b 0c` |
| 14-bit lossy, initial | 0 1 4 3 1 1 1 1 1 2 | `05 06 04 07 08 03 09 02 01 00 0a 0b 0c 0d 0e` |
| 14-bit lossy, after switch | 0 1 5 1 1 1 1 1 1 1 2 | `08 5c 4b 3a 29 07 06 05 04 03 02 01 00 0d 0e` |
| 14-bit lossless | 0 1 4 2 2 3 1 2 | `07 06 08 05 09 04 0a 03 0b 0c 02 00 01 0d 0e` |

For each Nikon symbol, let `n = symbol & 15` and `s = symbol >> 4`.
Read `n - s` additional bits as the unsigned integer `v` and compute
`d = (((2*v + 1) << s) >> 1)`. If `n > 0` and bit `n - 1` of
`d` is clear, subtract `(1 << n) - (s == 0 ? 1 : 0)` from `d`.
Add the signed result to the corresponding prediction. For columns
zero and one, the prediction is the current seed for the row and
column parity. Replace that seed with the reconstructed sample. At
all other columns the prediction is the sample two columns to the
left. This differential coding continues across the table switch.

To re-emit the Nikon strip, take `d` as the difference between the
Rawzor sample and the corresponding Nikon predictor. Use the symbol
whose low nibble is the bit length of `abs(d)`. For the repeated
`0x0c` symbol in the 12-bit switched table, the SDK chooses the
later canonical code. Append the low `n - s` bits of `d >> s`
using an arithmetic shift. For negative `d` with `s = 0`, use
`d - 1` instead. A writer can decode and re-emit the final Nikon
stream before archiving to check that the original bytes are
representable by this procedure.

### Rawzor section coding

Encode the Nikon indices in stored raster order using the five shared
residual models described above. Model width is 4288 and the range is
`(1 << BitsPerSample) + 1` for both lossy and lossless files. The
escape width for this model is `ceil(log2(range))`, giving 13 or 15
bits and a unary escape cutoff of 38 or 44 respectively. Wrap samples
modulo the full odd range. To encode, reduce the signed difference
between sample and corrected predictor to the interval
`[-floor(range/2), floor(range/2)]` before folding. All other
context rules are the same as for the uncompressed profiles.

After the final residual, append exactly the original Nikon strip's
unused final-byte bits in file bit order. Their count is the number
of bits required to align the re-emitted **Nikon** stream to a byte.
The first of those bits immediately follows the final Rawzor residual.
After copying them, zero-pad the Rawzor section to its own byte
boundary. Pack the archive metadata and JPEG scan exactly as in the
uncompressed Nikon profile. The four reference strips end after
their final aligned byte. Additional strip trailing bytes have not
been observed for this profile.

### Byte-exact verification

In all four original captures, the Nikon coding record starts at file
offset 7940. Each lossy record has 257 curve knots and a split value
of zero. An independent encoder read and re-emitted each Nikon strip
byte for byte, then archived the same indices with the Rawzor residual
model. The unmodified Linux SDK returned zero and restored the full
original NEF for every archive. The archive byte counts and hashes
below refer to that independent encoder with bzip2 level 9 and zero
in the three unresolved envelope words.

| Sample | Original length | Sensor offset | Archive length | Archive SHA-256 |
| --- | ---: | ---: | ---: | --- |
| [12-bit lossless](https://raw.pixls.us/getfile.php/2254/nice/Nikon%20-%20D700%20-%2012bit%2012bit%20compressed%20%28Lossless%29%20%283%3A2%29.NEF) | 13,797,971 | 1,932,640 | 12,196,485 | `07174f047bbe8cc70760728736b76fa80e10c1f0bb24d925bf2c59233007c92e` |
| [12-bit lossy](https://raw.pixls.us/getfile.php/2255/nice/Nikon%20-%20D700%20-%2012bit%2012bit%20compressed%20%28Lossy%20%28type%202%29%29%20%283%3A2%29.NEF) | 11,434,022 | 1,923,008 | 9,726,127 | `688e8fbcda46efcb197d413b986b8ee2147e588cd23af42debf69ccce88679fb` |
| [14-bit lossless](https://raw.pixls.us/getfile.php/2249/nice/Nikon%20-%20D700%20-%2014bit%2014bit%20compressed%20%28Lossless%29%20%283%3A2%29.NEF) | 16,790,787 | 1,915,808 | 15,192,627 | `3f09d252b427aab845e6eea761ba6c9b7885fd7dc39fef90385ab1ad2d376719` |
| [14-bit lossy](https://raw.pixls.us/getfile.php/2250/nice/Nikon%20-%20D700%20-%2014bit%2014bit%20compressed%20%28Lossy%20%28type%202%29%29%20%283%3A2%29.NEF) | 14,125,114 | 1,930,272 | 12,792,283 | `9c75d46f0142bfaa0ef028796d4201b3ae4804ab2267f39380a7c1fd2f2896cd` |

The SDK also restored six synthetic NEFs. For each bit depth, tests
switched to the second table at rows 1 and 1422 with every shifted
symbol width in that table. Two variants forced final pad bits to
one. Their sensor regions were rebuilt from generated differential
samples, with the original lossy capture's prefix and JPEG preview.
The fixture updates the split row in the MakerNote and the count in
TIFF StripByteCounts.

| Bit depth | Split row | Extra Nikon bits | Original NEF SHA-256 | Archive SHA-256 |
| ---: | ---: | --- | --- | --- |
| 12 | 1 | `1111` | `4af92c3c048c1ee33461322ce3560fa8c5d759ee698b2eac4bc67c20f5254ecf` | `6f757f33ec1ba3a3bb1edde9694d27aa32658b03eb9ca890c48749c5f21524e4` |
| 14 | 1422 | `11` | `a9db6a30f36c96ef529a66ff9b21221820c833a0e8b82542833983812ba443e1` | `d87b106430ed3e7d486952245cdf43f2c6af7a99f3d55c30926ab9af31ecb855` |

Given any of the four compressed captures, when archived and restored,
then every original NEF byte must match, including its sensor strip
and its JPEG preview. Given a valid nonzero lossy split row, when
reconstructing the strip, then the first shifted symbol starts on
that row with the original predictors and bit alignment. Given a
noncanonical Nikon stream that the SDK would re-emit differently,
reject it for reversible writing until that sequence can be retained
in a verified archive profile.

The native callback also checks `0x49` or second byte `0x58` to skip
2,110 bytes before reading the predictor seeds. No original D700
capture with those version bytes was tested. The `44 40` variants
recognized by current Nikon readers and other Nikon camera identities
need separate evidence before extending this profile.

## Adobe DNG dispatch

The public Linux SDK dispatches uncompressed and lossless-JPEG DNG to
ELF `0x16cb0` and `0x16d80`. Both callbacks report an unsupported format.
On the original uncompressed [Pentax K10D](https://raw.pixls.us/getfile.php/2768/nice/Pentax%20-%20K10D%20-%2012bit%2012bit%20uncompressed%20%283%3A2%29.DNG) and [Leica M8](https://raw.pixls.us/getfile.php/2988/nice/Leica%20-%20M8%20-%208bit%208bit%20uncompressed%20%283%3A2%29.DNG) captures, native metadata extraction succeeds and native full reconstruction returns status 3.

The public Windows `windows_x86`, `windows_x86_Z` and `windows_x64`
builds give the same result under Wine. In each build, run the supplied
`rwz_sdk_example.exe m INPUT OUTPUT` to extract metadata and
`rwz_sdk_example.exe d INPUT OUTPUT` to reconstruct the RAW. Metadata
extraction succeeds for both camera captures and for both envelopes of a
synthetic 64 × 64 uncompressed DNG. The synthetic envelopes place the sensor
strip either in the sensor section as literal bytes or inside the bzip2
metadata. Full reconstruction fails for all four envelopes. The Linux SDK
also returns status 3 when the metadata-only envelope has already filled
every output byte, so matching file bytes alone cannot establish DNG support.
The synthetic literal envelope is 8,497 bytes with SHA-256
`f7432117138a7dc9ce0cca53881d2ff34d3402831d4d5fe5c2848c5603c7aa67`.
The metadata-only envelope is 2,885 bytes with SHA-256
`650d1e3190d8dd531eb0be4e270ba7b97378fd7ae2aee22858851f171972796c`.
The same three executables restore the uncompressed 12-bit D700 reference
above to SHA-256
`0831d8103a2f2275e479095a75a1217b49e1d415ced439f43c331eb3927f2675`.
The [historical compression measurements](https://www.squeezechart.com/bitmap.html)
also report unavailable Rawzor 0.47 encoding for their DNG samples. These
versions provide no verified writable DNG profile.
