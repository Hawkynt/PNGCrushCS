using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Codecs.JpegXs;
using FileFormat.Core;

namespace FileFormat.Mxf;

/// <summary>
/// Writes an OP1a, frame-wrapped Material eXchange Format file (SMPTE ST 377-1, ST 378): one video
/// stream (MPEG-2, DV, VC-3/DNxHD, ProRes, uncompressed 4:2:2 or JPEG XS) and any number of PCM sound streams.
/// </summary>
/// <remarks>
/// The layout follows FFmpeg's LGPL-2.1-or-later <c>libavformat/mxfenc.c</c>: a closed, complete
/// header partition with the primer pack and the header metadata (preface, identification, content
/// storage, a material package and a file package with a timecode track and one track per stream,
/// the essence descriptors and the essence container data), one body partition holding the content
/// packages, and a footer partition holding a variable-edit-unit index table segment with temporal and
/// key-frame offsets for long-GOP MPEG-2, followed by the random index pack. Labels, keys and local tags
/// are FFmpeg's, those of JPEG XS from SMPTE ST 2124; the KLV alignment grid is one byte, so no fill is written.
/// <para/>
/// Each edit unit is one content package: the picture element and then each sound element, the sound
/// cut into the samples that fall within that video frame (1920 at 48 kHz and 25 fps; the 1602/1601
/// cadence at 30000/1001). Sound beyond the last picture goes into the last package, so nothing is
/// dropped. Each element after the picture starts an index slice of its own, which is how ST 377 lets
/// the sound of every edit unit be found without any element having a constant size.
/// <para/>
/// Refused by name: more or fewer than one video stream; AVC, JPEG 2000 (which <see cref="MxfTrackFile"/> writes for
/// IMF packages) and every other video codec this writer has no essence mapping for; big-endian, 8-bit or compressed sound; data and subtitle streams;
/// D-10 (SMPTE ST 386), which needs SDTI-CP system items and the 525/625 constraints this writer does
/// not produce; OP-Atom and clip wrapping, which this writer does not produce.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MxfWriter : IVideoContainerWriter<MxfWriter> {

  private enum Picture { Mpeg2, Dv, Vc3, ProRes, Uyvy, V210, DnxUncompressed, JpegXs }

  private const uint _BODY_SID = 1;
  private const uint _INDEX_SID = 2;
  private const uint _TIMECODE_TRACK_ID = 1;

  // Local tags this writer gives to the items that have no static one.
  internal const int SUB_DESCRIPTORS = 0xFFFF;
  internal const int J2K_RSIZ = 0xFFFE;
  internal const int J2K_XSIZ = 0xFFFD;
  internal const int J2K_YSIZ = 0xFFFC;
  internal const int J2K_XOSIZ = 0xFFFB;
  internal const int J2K_YOSIZ = 0xFFFA;
  internal const int J2K_XTSIZ = 0xFFF9;
  internal const int J2K_YTSIZ = 0xFFF8;
  internal const int J2K_XTOSIZ = 0xFFF7;
  internal const int J2K_YTOSIZ = 0xFFF6;
  internal const int J2K_CSIZ = 0xFFF5;
  internal const int J2K_COMPONENT_SIZING = 0xFFF4;
  internal const int J2K_CODING_STYLE = 0xFFF3;
  internal const int J2K_QUANTIZATION = 0xFFF2;
  internal const int J2K_LAYOUT = 0xFFF1;
  internal const int MCA_LABEL_DICTIONARY_ID = 0xFFF0;
  internal const int MCA_TAG_SYMBOL = 0xFFEF;
  internal const int MCA_TAG_NAME = 0xFFEE;
  internal const int MCA_LINK_ID = 0xFFED;
  internal const int MCA_SOUNDFIELD_GROUP_LINK_ID = 0xFFEC;
  internal const int MCA_CHANNEL_ID = 0xFFEB;
  internal const int MCA_SPOKEN_LANGUAGE = 0xFFEA;
  internal const int MCA_TITLE = 0xFFE9;
  internal const int MCA_TITLE_VERSION = 0xFFE8;
  internal const int MCA_CONTENT_KIND = 0xFFE7;
  internal const int MCA_ELEMENT_KIND = 0xFFE6;
  internal const int REFERENCE_IMAGE_EDIT_RATE = 0xFFE5;
  internal const int JXS_PROFILE = 0xFFE4;
  internal const int JXS_LEVEL = 0xFFE3;
  internal const int JXS_WIDTH = 0xFFE2;
  internal const int JXS_HEIGHT = 0xFFE1;
  internal const int JXS_COMPONENTS = 0xFFE0;
  internal const int JXS_COMPONENT_TABLE = 0xFFDF;
  internal const int JXS_PRECINCT_WIDTH = 0xFFDE;
  internal const int JXS_SLICE_HEIGHT = 0xFFDD;

  /// <summary>Local tag to its SMPTE RP 210 label, for the primer pack (FFmpeg <c>mxf_local_tag_batch</c>).</summary>
  private static readonly Dictionary<int, byte[]> _LocalTags = new() {
    [0x3C0A] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x15, 0x02, 0x00, 0x00, 0x00, 0x00], // Instance UID
    [0x3B02] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x01, 0x10, 0x02, 0x04, 0x00, 0x00], // Last Modified Date
    [0x3B05] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x03, 0x01, 0x02, 0x01, 0x05, 0x00, 0x00, 0x00], // Version
    [0x3B07] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x03, 0x01, 0x02, 0x01, 0x04, 0x00, 0x00, 0x00], // Object Model Version
    [0x3B06] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x06, 0x04, 0x00, 0x00], // Identifications reference
    [0x3B03] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x02, 0x01, 0x00, 0x00], // Content Storage reference
    [0x3B09] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x01, 0x02, 0x02, 0x03, 0x00, 0x00, 0x00, 0x00], // Operational Pattern UL
    [0x3B0A] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x01, 0x02, 0x02, 0x10, 0x02, 0x01, 0x00, 0x00], // Essence Containers UL batch
    [0x3B0B] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x01, 0x02, 0x02, 0x10, 0x02, 0x02, 0x00, 0x00], // DM Schemes UL batch
    [0x3C09] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x01, 0x00, 0x00, 0x00], // This Generation UID
    [0x3C01] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x02, 0x01, 0x00, 0x00], // Company Name
    [0x3C02] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x03, 0x01, 0x00, 0x00], // Product Name
    [0x3C03] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x04, 0x00, 0x00, 0x00], // Product Version
    [0x3C04] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x05, 0x01, 0x00, 0x00], // Version String
    [0x3C05] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x07, 0x00, 0x00, 0x00], // Product ID
    [0x3C06] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x01, 0x10, 0x02, 0x03, 0x00, 0x00], // Modification Date
    [0x3C07] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x0A, 0x00, 0x00, 0x00], // Toolkit Version
    [0x3C08] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x20, 0x07, 0x01, 0x06, 0x01, 0x00, 0x00], // Platform
    [0x1901] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x05, 0x01, 0x00, 0x00], // Package strong reference batch
    [0x1902] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x05, 0x02, 0x00, 0x00], // Package strong reference batch
    [0x2701] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x06, 0x01, 0x00, 0x00, 0x00], // Linked Package UID
    [0x3F07] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x01, 0x03, 0x04, 0x04, 0x00, 0x00, 0x00, 0x00], // BodySID
    [0x4401] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x01, 0x01, 0x15, 0x10, 0x00, 0x00, 0x00, 0x00], // Package UID
    [0x4405] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x01, 0x10, 0x01, 0x03, 0x00, 0x00], // Package Creation Date
    [0x4404] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x01, 0x10, 0x02, 0x05, 0x00, 0x00], // Package Modified Date
    [0x4402] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x01, 0x03, 0x03, 0x02, 0x01, 0x00, 0x00, 0x00], // Package Name
    [0x4403] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x06, 0x05, 0x00, 0x00], // Tracks Strong reference array
    [0x4701] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x02, 0x03, 0x00, 0x00], // Descriptor
    [0x4801] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x01, 0x07, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00], // Track ID
    [0x4804] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x01, 0x04, 0x01, 0x03, 0x00, 0x00, 0x00, 0x00], // Track Number
    [0x4B01] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x05, 0x30, 0x04, 0x05, 0x00, 0x00, 0x00, 0x00], // Edit Rate
    [0x4B02] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x01, 0x03, 0x01, 0x03, 0x00, 0x00], // Origin
    [0x4803] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x02, 0x04, 0x00, 0x00], // Sequence reference
    [0x0201] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x07, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00], // Data Definition UL
    [0x0202] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x02, 0x01, 0x01, 0x03, 0x00, 0x00], // Duration
    [0x1001] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x06, 0x09, 0x00, 0x00], // Structural Components reference array
    [0x1201] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x01, 0x03, 0x01, 0x04, 0x00, 0x00], // Start position
    [0x1101] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x03, 0x01, 0x00, 0x00, 0x00], // SourcePackageID
    [0x1102] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x03, 0x02, 0x00, 0x00, 0x00], // SourceTrackID
    [0x1501] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x07, 0x02, 0x01, 0x03, 0x01, 0x05, 0x00, 0x00], // Start Time Code
    [0x1502] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x04, 0x01, 0x01, 0x02, 0x06, 0x00, 0x00], // Rounded Time Code Base
    [0x1503] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x04, 0x01, 0x01, 0x05, 0x00, 0x00, 0x00], // Drop Frame
    [0x3F01] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x06, 0x01, 0x01, 0x04, 0x06, 0x0B, 0x00, 0x00], // Sub Descriptors reference array
    [0x3006] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x06, 0x01, 0x01, 0x03, 0x05, 0x00, 0x00, 0x00], // Linked Track ID
    [0x3001] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x06, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00], // SampleRate
    [0x3002] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x06, 0x01, 0x02, 0x00, 0x00, 0x00, 0x00], // ContainerDuration
    [0x3004] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x06, 0x01, 0x01, 0x04, 0x01, 0x02, 0x00, 0x00], // Essence Container
    [0x320C] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x03, 0x01, 0x04, 0x00, 0x00, 0x00], // Frame Layout
    [0x320D] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x03, 0x02, 0x05, 0x00, 0x00, 0x00], // Video Line Map
    [0x3203] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x02, 0x02, 0x00, 0x00, 0x00], // Stored Width
    [0x3202] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x02, 0x01, 0x00, 0x00, 0x00], // Stored Height
    [0x3216] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x01, 0x03, 0x02, 0x08, 0x00, 0x00, 0x00], // Stored F2 Offset
    [0x3205] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x08, 0x00, 0x00, 0x00], // Sampled Width
    [0x3204] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x07, 0x00, 0x00, 0x00], // Sampled Height
    [0x3206] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x09, 0x00, 0x00, 0x00], // Sampled X Offset
    [0x3207] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x0A, 0x00, 0x00, 0x00], // Sampled Y Offset
    [0x3209] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x0C, 0x00, 0x00, 0x00], // Display Width
    [0x3208] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x0B, 0x00, 0x00, 0x00], // Display Height
    [0x320A] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x0D, 0x00, 0x00, 0x00], // Display X offset
    [0x320B] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x0E, 0x00, 0x00, 0x00], // Presentation Y offset
    [0x3217] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x01, 0x03, 0x02, 0x07, 0x00, 0x00, 0x00], // Display F2 offset
    [0x320E] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x01, 0x01, 0x01, 0x00, 0x00, 0x00], // Aspect Ratio
    [0x3210] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x02, 0x01, 0x01, 0x01, 0x02, 0x00], // Transfer characteristic
    [0x321A] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x02, 0x01, 0x01, 0x03, 0x01, 0x00], // Coding Equations (color space)
    [0x3219] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x09, 0x04, 0x01, 0x02, 0x01, 0x01, 0x06, 0x01, 0x00], // Color Primaries
    [0x3213] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x18, 0x01, 0x02, 0x00, 0x00, 0x00, 0x00], // Image Start Offset
    [0x3214] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x18, 0x01, 0x03, 0x00, 0x00, 0x00, 0x00], // Image End Offset
    [0x3201] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x06, 0x01, 0x00, 0x00, 0x00, 0x00], // Picture Essence Coding
    [0x3212] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x03, 0x01, 0x06, 0x00, 0x00, 0x00], // Field Dominance (Opt)
    [0x3215] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x05, 0x01, 0x13, 0x00, 0x00, 0x00, 0x00], // Signal Standard
    [0x3301] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x05, 0x03, 0x0A, 0x00, 0x00, 0x00], // Component Depth
    [0x3302] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x05, 0x00, 0x00, 0x00], // Horizontal Subsampling
    [0x3308] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x05, 0x01, 0x10, 0x00, 0x00, 0x00], // Vertical Subsampling
    [0x3303] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x01, 0x06, 0x00, 0x00, 0x00], // Color Siting
    [0x3307] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x18, 0x01, 0x04, 0x00, 0x00, 0x00, 0x00], // Padding Bits
    [0x3304] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x03, 0x03, 0x00, 0x00, 0x00], // Black Ref level
    [0x3305] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x01, 0x05, 0x03, 0x04, 0x00, 0x00, 0x00], // White Ref level
    [0x3306] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x01, 0x05, 0x03, 0x05, 0x00, 0x00, 0x00], // Color Range
    [0x3401] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x01, 0x05, 0x03, 0x06, 0x00, 0x00, 0x00], // Pixel Layout
    [0x3406] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x01, 0x05, 0x03, 0x0B, 0x00, 0x00, 0x00], // Component Max Ref
    [0x3407] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x01, 0x05, 0x03, 0x0C, 0x00, 0x00, 0x00], // Component Min Ref
    [0x3D02] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x04, 0x02, 0x03, 0x01, 0x04, 0x00, 0x00, 0x00], // Locked/Unlocked
    [0x3D03] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x02, 0x03, 0x01, 0x01, 0x01, 0x00, 0x00], // Audio sampling rate
    [0x3D04] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x01, 0x04, 0x02, 0x01, 0x01, 0x03, 0x00, 0x00, 0x00], // Audio Ref Level
    [0x3D07] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x02, 0x01, 0x01, 0x04, 0x00, 0x00, 0x00], // ChannelCount
    [0x3D01] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x04, 0x02, 0x03, 0x03, 0x04, 0x00, 0x00, 0x00], // Quantization bits
    [0x3D06] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x04, 0x02, 0x04, 0x02, 0x00, 0x00, 0x00, 0x00], // Sound Essence Compression
    [0x3F0B] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x05, 0x30, 0x04, 0x06, 0x00, 0x00, 0x00, 0x00], // Index Edit Rate
    [0x3F0C] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x07, 0x02, 0x01, 0x03, 0x01, 0x0A, 0x00, 0x00], // Index Start Position
    [0x3F0D] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x07, 0x02, 0x02, 0x01, 0x01, 0x02, 0x00, 0x00], // Index Duration
    [0x3F05] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x04, 0x06, 0x02, 0x01, 0x00, 0x00, 0x00, 0x00], // Edit Unit Byte Count
    [0x3F06] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x01, 0x03, 0x04, 0x05, 0x00, 0x00, 0x00, 0x00], // IndexSID
    [0x3F08] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x04, 0x04, 0x04, 0x01, 0x01, 0x00, 0x00, 0x00], // Slice Count
    [0x3F09] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x04, 0x04, 0x01, 0x06, 0x00, 0x00, 0x00], // Delta Entry Array
    [0x3F0A] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x04, 0x04, 0x02, 0x05, 0x00, 0x00, 0x00], // Index Entry Array
    [0x3D09] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x02, 0x03, 0x03, 0x05, 0x00, 0x00, 0x00], // Average Bytes Per Second
    [0x3D0A] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x02, 0x03, 0x02, 0x01, 0x00, 0x00, 0x00], // Block Align
    [0x4406] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x03, 0x02, 0x01, 0x02, 0x0C, 0x00, 0x00, 0x00], // User Comments
    [0x5001] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x03, 0x02, 0x01, 0x02, 0x09, 0x01, 0x00, 0x00], // Name
    [0x5003] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x02, 0x03, 0x02, 0x01, 0x02, 0x0A, 0x01, 0x00, 0x00], // Value
    [0x3B08] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x04, 0x06, 0x01, 0x01, 0x04, 0x01, 0x08, 0x00, 0x00], // Primary Package
    [0x3405] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x04, 0x01, 0x04, 0x04, 0x01, 0x00, 0x00, 0x00], // Scanning Direction
    [0x3D32] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x07, 0x04, 0x02, 0x01, 0x01, 0x05, 0x00, 0x00, 0x00], // Channel Assignment
    // Items without a static tag; the primer pack is what gives a tag its meaning, and these count down from the top of the dynamic range.
    [SUB_DESCRIPTORS] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x09, 0x06, 0x01, 0x01, 0x04, 0x06, 0x10, 0x00, 0x00], // Sub Descriptors
    [J2K_RSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x01, 0x00, 0x00, 0x00], // JPEG 2000 Rsiz
    [J2K_XSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x02, 0x00, 0x00, 0x00], // JPEG 2000 Xsiz
    [J2K_YSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x03, 0x00, 0x00, 0x00], // JPEG 2000 Ysiz
    [J2K_XOSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x04, 0x00, 0x00, 0x00], // JPEG 2000 Xosiz
    [J2K_YOSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x05, 0x00, 0x00, 0x00], // JPEG 2000 Yosiz
    [J2K_XTSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x06, 0x00, 0x00, 0x00], // JPEG 2000 Xtsiz
    [J2K_YTSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x07, 0x00, 0x00, 0x00], // JPEG 2000 Ytsiz
    [J2K_XTOSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x08, 0x00, 0x00, 0x00], // JPEG 2000 Xtosiz
    [J2K_YTOSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x09, 0x00, 0x00, 0x00], // JPEG 2000 Ytosiz
    [J2K_CSIZ] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x0A, 0x00, 0x00, 0x00], // JPEG 2000 Csiz
    [J2K_COMPONENT_SIZING] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x0B, 0x00, 0x00, 0x00], // JPEG 2000 Picture Component Sizing
    [J2K_CODING_STYLE] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x0C, 0x00, 0x00, 0x00], // JPEG 2000 Coding Style Default
    [J2K_QUANTIZATION] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x06, 0x03, 0x0D, 0x00, 0x00, 0x00], // JPEG 2000 Quantization Default
    [J2K_LAYOUT] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x03, 0x0E, 0x00, 0x00, 0x00], // JPEG 2000 J2C Layout
    [MCA_LABEL_DICTIONARY_ID] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x07, 0x01, 0x01, 0x00, 0x00, 0x00], // MCA Label Dictionary ID
    [MCA_TAG_SYMBOL] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x07, 0x01, 0x02, 0x00, 0x00, 0x00], // MCA Tag Symbol
    [MCA_TAG_NAME] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x07, 0x01, 0x03, 0x00, 0x00, 0x00], // MCA Tag Name
    [MCA_LINK_ID] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x07, 0x01, 0x05, 0x00, 0x00, 0x00], // MCA Link ID
    [MCA_SOUNDFIELD_GROUP_LINK_ID] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x07, 0x01, 0x06, 0x00, 0x00, 0x00], // Soundfield Group Link ID
    [MCA_CHANNEL_ID] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x03, 0x04, 0x0A, 0x00, 0x00, 0x00, 0x00], // MCA Channel ID
    [MCA_SPOKEN_LANGUAGE] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0D, 0x03, 0x01, 0x01, 0x02, 0x03, 0x15, 0x00, 0x00], // RFC 5646 Spoken Language
    [MCA_TITLE] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x05, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00], // MCA Title
    [MCA_TITLE_VERSION] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x01, 0x05, 0x11, 0x00, 0x00, 0x00, 0x00, 0x00], // MCA Title Version
    [MCA_CONTENT_KIND] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x03, 0x02, 0x01, 0x02, 0x20, 0x00, 0x00, 0x00], // MCA Audio Content Kind
    [MCA_ELEMENT_KIND] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x03, 0x02, 0x01, 0x02, 0x21, 0x00, 0x00, 0x00], // MCA Audio Element Kind
    [REFERENCE_IMAGE_EDIT_RATE] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x02, 0x01, 0x01, 0x06, 0x00, 0x00, 0x00], // Reference Image Edit Rate
    [JXS_PROFILE] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x01, 0x00, 0x00, 0x00], // JPEG XS Ppih
    [JXS_LEVEL] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x02, 0x00, 0x00, 0x00], // JPEG XS Plev
    [JXS_WIDTH] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x03, 0x00, 0x00, 0x00], // JPEG XS Wf
    [JXS_HEIGHT] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x04, 0x00, 0x00, 0x00], // JPEG XS Hf
    [JXS_COMPONENTS] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x05, 0x00, 0x00, 0x00], // JPEG XS Nc
    [JXS_COMPONENT_TABLE] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x06, 0x00, 0x00, 0x00], // JPEG XS Component Table
    [JXS_PRECINCT_WIDTH] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x07, 0x00, 0x00, 0x00], // JPEG XS Cw
    [JXS_SLICE_HEIGHT] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0B, 0x08, 0x00, 0x00, 0x00], // JPEG XS Hsl
    [0xDFD9] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0C, 0x06, 0x00, 0x00, 0x00], // FFV1 Micro-version
    [0xDFDA] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0C, 0x05, 0x00, 0x00, 0x00], // FFV1 Version
    [0xDFDB] = [0x06, 0x0E, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x0E, 0x04, 0x01, 0x06, 0x0C, 0x01, 0x00, 0x00, 0x00], // FFV1 Initialization Metadata
  };

  /// <summary>The label of an item by the local tag it has here.</summary>
  internal static byte[] LabelOf(int tag) => _LocalTags[tag];

  private static readonly byte[] _GenericMultipleEssence = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x03, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x7F, 0x01, 0x00];
  private static readonly byte[] _WaveContainer = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x01, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x06, 0x01, 0x00];
  private static readonly byte[] _PcmCoding = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x01, 0x04, 0x02, 0x02, 0x01, 0x00, 0x00, 0x00, 0x00];
  private static readonly byte[] _UmidPrefix = [0x06, 0x0A, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x01, 0x01, 0x0D, 0x00, 0x13];

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly int _video;
  private readonly Picture _picture;
  private readonly Rational _editRate;
  private readonly List<byte[]> _frames = [];
  private readonly MemoryStream[] _sound;
  private bool _finished;

  private MxfWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    this._streams = [.. streams];
    this._metadata = metadata;
    this._video = -1;
    for (var i = 0; i < this._streams.Length; ++i) {
      var stream = this._streams[i];
      if (stream.Index != i)
        throw new NotSupportedException($"MXF stream {i} states index {stream.Index}; streams have to be numbered in order.");

      switch (stream.Kind) {
        case MediaStreamKind.Video:
          if (this._video >= 0)
            throw new NotSupportedException("MXF OP1a as written here carries exactly one video stream; a second one is refused rather than dropped.");
          this._video = i;
          this._picture = _PictureOf(stream);
          break;
        case MediaStreamKind.Audio:
          _CheckSound(stream);
          break;
        default:
          throw new NotSupportedException($"MXF stream {i} is {stream.Kind}; this writer has no essence mapping for data or subtitle streams.");
      }
    }

    if (this._video < 0)
      throw new NotSupportedException("MXF OP1a as written here needs one video stream, whose frame rate is the edit rate; sound alone is refused.");

    var video = this._streams[this._video];
    this._editRate = video.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 } rate
      ? rate
      : video.TimeBase is { IsKnown: true, Numerator: > 0, Denominator: > 0 } tb ? new(tb.Denominator, tb.Numerator) : Rational.Unknown;
    if (!this._editRate.IsKnown || this._editRate.Numerator > int.MaxValue || this._editRate.Denominator > int.MaxValue)
      throw new NotSupportedException("MXF needs the video stream's frame rate for its edit rate, and the stream states none.");

    this._sound = [.. this._streams.Select(static _ => new MemoryStream())];
  }

  public static string PrimaryExtension => ".mxf";
  public static string[] FileExtensions => [".mxf"];

  public static MxfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("MXF writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared MXF stream.");

    if (packet.StreamIndex == this._video) {
      if (!packet.Data.IsEmpty)
        this._frames.Add(packet.Data.ToArray());
    } else
      this._sound[packet.StreamIndex].Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("MXF writer has already been finished.");
    if (this._frames.Count == 0)
      throw new InvalidDataException("MXF needs at least one picture: the edit units are counted in pictures.");

    this._finished = true;
    return new Layout(this).Build();
  }

  private static Picture _PictureOf(MediaStreamInfo stream) {
    var tag = stream.Codec.ToString().TrimEnd();
    return tag switch {
      "MPG2" or "MPEG" or "mp2v" or "m2v1" or "hdv1" or "hdv2" => Picture.Mpeg2,
      "dvsd" or "dv25" or "dv50" or "dvsl" or "dvc " or "dvcp" or "dvpp" or "dv5n" or "dv5p" or "dvh1" or "dvh2" or "dvh3"
        or "dvh5" or "dvh6" or "dvhq" or "dvhp" or "AVdv" or "CDVC" or "cdvc" => Picture.Dv,
      "AVdn" or "AVdh" or "AVd1" => Picture.Vc3,
      "apco" or "apcs" or "apcn" or "apch" or "ap4h" or "ap4x" => Picture.ProRes,
      "UYVY" or "2vuy" => Picture.Uyvy,
      "v210" => Picture.V210,
      "jxsm" => Picture.JpegXs,
      _ when Codecs.DnxucVideoDecoder.IsDnxuc(stream) => Picture.DnxUncompressed,
      _ when string.Equals(stream.CodecId, "V_MPEG2", StringComparison.OrdinalIgnoreCase) => Picture.Mpeg2,
      _ => throw new NotSupportedException(
        $"MXF has no essence mapping here for '{stream.Codec}'{(stream.CodecId is { } id ? $" ({id})" : string.Empty)}: this writer "
        + "frame-wraps MPEG-2, DV, VC-3/DNxHD, ProRes, uncompressed UYVY/v210, DNxUncompressed and JPEG XS; AVC, JPEG 2000 and the rest are refused."),
    };
  }

  private static void _CheckSound(MediaStreamInfo stream) {
    var tag = stream.Codec;
    var isPcm = tag == CodecTag.FromCharacters("sowt") || tag.Value == 1
                || string.Equals(stream.CodecId, "A_PCM/INT/LIT", StringComparison.OrdinalIgnoreCase);
    if (!isPcm)
      throw new NotSupportedException(
        $"MXF sound stream {stream.Index} is '{tag}'{(stream.CodecId is { } id ? $" ({id})" : string.Empty)}; this writer wraps "
        + "little-endian PCM only (SMPTE ST 382 BWF), not big-endian or compressed sound.");
    if (stream.BitsPerSample is not (16 or 24))
      throw new NotSupportedException($"MXF sound stream {stream.Index} has {stream.BitsPerSample}-bit samples; BWF in MXF is written here at 16 or 24 bits.");
    if (stream.Channels is < 1 or > 16 || stream.SampleRate <= 0)
      throw new NotSupportedException($"MXF sound stream {stream.Index} states {stream.Channels} channels at {stream.SampleRate} Hz, which no sound descriptor can be written for.");
  }

  // ============================================================================================
  // The file
  // ============================================================================================

  internal sealed class Layout {

    private readonly MxfWriter _w;
    private readonly byte[] _base;
    private ushort _uidCounter;
    private readonly int _editUnits;

    public Layout(MxfWriter writer) {
      this._w = writer;
      this._editUnits = writer._frames.Count;

      // Instance UIDs and UMIDs are derived from the content, so the same input writes the same file
      // and different inputs write different identities.
      using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
      foreach (var frame in writer._frames)
        hash.AppendData(frame);
      foreach (var sound in writer._sound)
        hash.AppendData(sound.GetBuffer(), 0, (int)sound.Length);
      this._base = hash.GetHashAndReset();
    }

    private byte[] _Uid(ushort type) {
      var uid = new byte[16];
      this._base.AsSpan(0, 10).CopyTo(uid);
      // RFC 4122 variant bits keep it a well-formed UUID.
      uid[6] = (byte)((uid[6] & 0x0F) | 0x40);
      uid[8] = (byte)((uid[8] & 0x3F) | 0x80);
      BinaryPrimitives.WriteUInt16BigEndian(uid.AsSpan(10), type);
      BinaryPrimitives.WriteUInt32BigEndian(uid.AsSpan(12), ++this._uidCounter);
      return uid;
    }

    private byte[] _Umid(byte type) {
      var umid = new byte[32];
      _UmidPrefix.CopyTo(umid, 0);
      this._base.AsSpan(10, 15).CopyTo(umid.AsSpan(16));
      umid[31] = type;
      return umid;
    }

    public byte[] Build() {
      var w = this._w;
      var picture = w._streams[w._video];
      var frames = w._frames;
      var (containerLabel, codingLabel, itemType, elementType) = this._PictureLabels(picture, frames[0]);

      // Element order in a content package: the picture, then each sound stream in stream order.
      var order = new List<int> { w._video };
      order.AddRange(Enumerable.Range(0, w._streams.Length).Where(i => i != w._video));
      var soundCount = order.Count - 1;

      var trackNumbers = new uint[w._streams.Length];
      trackNumbers[w._video] = (uint)((itemType << 24) | (1 << 16) | (elementType << 8) | 1);
      var soundOrdinal = 0;
      foreach (var s in order.Skip(1))
        trackNumbers[s] = (uint)((0x16 << 24) | (soundCount << 16) | (0x01 << 8) | ++soundOrdinal);

      // Sound cut into edit units.
      var soundBytes = new byte[w._streams.Length][];
      var blockAlign = new int[w._streams.Length];
      foreach (var s in order.Skip(1)) {
        soundBytes[s] = w._sound[s].ToArray();
        blockAlign[s] = w._streams[s].Channels * (w._streams[s].BitsPerSample / 8);
      }

      var entries = this._IndexEntries(picture, frames);

      // Body: the content packages.
      using var body = new MemoryStream();
      var cpOffsets = new long[this._editUnits];
      var sliceOffsets = new uint[this._editUnits][];
      Span<byte> key = stackalloc byte[16];
      for (var i = 0; i < this._editUnits; ++i) {
        cpOffsets[i] = body.Position;
        sliceOffsets[i] = new uint[soundCount];
        WriteElement(body, MxfLabels.EssenceElementPrefix, trackNumbers[w._video], frames[i]);

        var k = 0;
        foreach (var s in order.Skip(1)) {
          sliceOffsets[i][k++] = checked((uint)(body.Position - cpOffsets[i]));
          var (from, to) = this._SoundRange(w._streams[s].SampleRate, i, soundBytes[s].Length / blockAlign[s]);
          WriteElement(body, MxfLabels.EssenceElementPrefix, trackNumbers[s], soundBytes[s].AsSpan(from * blockAlign[s], (to - from) * blockAlign[s]));
        }
      }

      var essenceContainers = new List<byte[]> { containerLabel };
      if (soundCount > 0)
        essenceContainers.Add(_WaveContainer);
      if (essenceContainers.Count > 1)
        essenceContainers.Insert(0, _GenericMultipleEssence);

      var opLabel = (byte[])MxfLabels.OperationalPattern1A.Clone();
      opLabel[14] = (byte)(order.Count > 1 ? 0x09 : 0x01);

      var headerMetadata = this._HeaderMetadata(order, trackNumbers, containerLabel, codingLabel, essenceContainers, opLabel, picture, frames[0]);
      var index = this._IndexSegments(entries, cpOffsets, sliceOffsets, picture);

      // Partition packs are fixed size once the essence container batch is known.
      var packSize = 16 + 4 + 88 + 8 + 16 * essenceContainers.Count;
      long headerOffset = 0;
      var bodyPartitionOffset = headerOffset + packSize + headerMetadata.Length;
      var footerOffset = bodyPartitionOffset + packSize + body.Length;

      using var file = new MemoryStream();
      WritePartition(file, MxfLabels.PartitionHeader, 0, 0, footerOffset, headerMetadata.Length, 0, 0, 0, 0, opLabel, essenceContainers);
      file.Write(headerMetadata);
      WritePartition(file, MxfLabels.PartitionBody, bodyPartitionOffset, 0, footerOffset, 0, 0, 0, 0, _BODY_SID, opLabel, essenceContainers);
      body.Position = 0;
      body.CopyTo(file);
      WritePartition(file, MxfLabels.PartitionFooter, footerOffset, bodyPartitionOffset, footerOffset, 0, index.Length, _INDEX_SID, 0, 0, opLabel, essenceContainers);
      file.Write(index);

      // Random index pack: every partition's body SID and offset, then the pack's own length.
      var ripLength = 16 + 4 + 3 * 12 + 4;
      file.Write(MxfLabels.RandomIndexPackKey);
      Span<byte> ber = stackalloc byte[4];
      MxfLabels.WriteBer4(ber, ripLength - 20);
      file.Write(ber);
      Span<byte> rip = stackalloc byte[12];
      foreach (var (sid, offset) in new[] { (0u, headerOffset), (_BODY_SID, bodyPartitionOffset), (0u, footerOffset) }) {
        BinaryPrimitives.WriteUInt32BigEndian(rip, sid);
        BinaryPrimitives.WriteInt64BigEndian(rip[4..], offset);
        file.Write(rip);
      }
      BinaryPrimitives.WriteUInt32BigEndian(rip, (uint)ripLength);
      file.Write(rip[..4]);

      return file.ToArray();
    }

    /// <summary>Samples [from, to) of sound edit unit <paramref name="i"/>: exact rational cadence, the rest into the last.</summary>
    private (int From, int To) _SoundRange(int sampleRate, int i, int totalSamples) {
      var rate = this._w._editRate;
      long Boundary(long unit) => unit * sampleRate * rate.Denominator / rate.Numerator;
      var from = (int)Math.Min(totalSamples, Boundary(i));
      var to = i == this._editUnits - 1 ? totalSamples : (int)Math.Min(totalSamples, Boundary(i + 1));
      return (from, Math.Max(from, to));
    }

    internal static void WriteElement(Stream output, ReadOnlySpan<byte> prefix, uint trackNumber, ReadOnlySpan<byte> value) {
      Span<byte> header = stackalloc byte[16 + 9];
      prefix.CopyTo(header);
      BinaryPrimitives.WriteUInt32BigEndian(header[12..], trackNumber);
      if (value.Length <= 0xFFFFFF) {
        MxfLabels.WriteBer4(header[16..], value.Length);
        output.Write(header[..20]);
      } else {
        MxfLabels.WriteBer9(header[16..], value.Length);
        output.Write(header);
      }

      output.Write(value);
    }

    internal static void WritePartition(
      Stream output, byte kind, long thisPartition, long previous, long footer, long headerBytes, long indexBytes,
      uint indexSid, long bodyOffset, uint bodySid, byte[] op, List<byte[]> containers) {
      var value = new byte[88 + 8 + 16 * containers.Count];
      var v = value.AsSpan();
      BinaryPrimitives.WriteUInt16BigEndian(v, 1);        // major version
      BinaryPrimitives.WriteUInt16BigEndian(v[2..], 3);   // minor version
      BinaryPrimitives.WriteUInt32BigEndian(v[4..], 1);   // KAG
      BinaryPrimitives.WriteInt64BigEndian(v[8..], thisPartition);
      BinaryPrimitives.WriteInt64BigEndian(v[16..], previous);
      BinaryPrimitives.WriteInt64BigEndian(v[24..], footer);
      BinaryPrimitives.WriteInt64BigEndian(v[32..], headerBytes);
      BinaryPrimitives.WriteInt64BigEndian(v[40..], indexBytes);
      BinaryPrimitives.WriteUInt32BigEndian(v[48..], indexSid);
      BinaryPrimitives.WriteInt64BigEndian(v[52..], bodyOffset);
      BinaryPrimitives.WriteUInt32BigEndian(v[60..], bodySid);
      op.CopyTo(v[64..]);
      BinaryPrimitives.WriteUInt32BigEndian(v[80..], (uint)containers.Count);
      BinaryPrimitives.WriteUInt32BigEndian(v[84..], 16);
      for (var i = 0; i < containers.Count; ++i)
        containers[i].CopyTo(v[(88 + 16 * i)..]);

      Span<byte> key = stackalloc byte[16];
      MxfLabels.PartitionPackPrefix.CopyTo(key);
      key[13] = kind;
      key[14] = MxfLabels.StatusClosedComplete;
      output.Write(key);
      Span<byte> ber = stackalloc byte[4];
      MxfLabels.WriteBer4(ber, value.Length);
      output.Write(ber);
      output.Write(value);
    }

    // ------------------------------------------------------------------------------------------
    // Essence labels
    // ------------------------------------------------------------------------------------------

    private static readonly (int Cid, byte Byte13)[] _Vc3Cids = [
      (1235, 0x01), (1237, 0x03), (1238, 0x04), (1241, 0x07), (1242, 0x08), (1243, 0x09), (1244, 0x0A),
      (1250, 0x10), (1251, 0x11), (1252, 0x12), (1253, 0x13), (1256, 0x16), (1258, 0x18), (1259, 0x19),
      (1260, 0x1A), (1270, 0x24), (1271, 0x25), (1272, 0x26), (1273, 0x27), (1274, 0x28),
    ];

    private static byte[] _Label(params byte[] tail) {
      var label = new byte[16];
      MxfLabels.KeyPrefix.CopyTo(label);
      tail.CopyTo(label, 4);
      return label;
    }

    /// <summary>Essence container label, picture coding label, item type and element type for the picture (FFmpeg's tables).</summary>
    private (byte[] Container, byte[] Coding, byte ItemType, byte ElementType) _PictureLabels(MediaStreamInfo stream, byte[] first) {
      switch (this._w._picture) {
        case Picture.Mpeg2: {
          var (profile, level, _, _) = _Mpeg2Sequence(first);
          // FFmpeg mxf_mpeg2_codec_uls, long-GOP flavours; an unlisted profile/level gets the generic MPEG-2 label.
          byte b13 = 0, b14 = 0;
          if (profile == 4 && level == 8) (b13, b14) = (0x01, 0x11);
          else if (profile == 4 && level == 4) (b13, b14) = (0x03, 0x03);
          else if (profile == 4 && level == 6) (b13, b14) = (0x05, 0x03);
          else if (profile == 0 && level == 5) (b13, b14) = (0x02, 0x03);
          else if (profile == 0 && level == 2) (b13, b14) = (0x04, 0x03);
          return (_Label(0x04, 0x01, 0x01, 0x02, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x04, 0x60, 0x01),
                  _Label(0x04, 0x01, 0x01, 0x03, 0x04, 0x01, 0x02, 0x02, 0x01, b13, b14, 0x00), 0x15, 0x05);
        }
        case Picture.Dv: {
          // FFmpeg mxf_parse_dv_frame: APT, the VS pack's STYPE and 50/60 bit pick the profile.
          if (first.Length < 120000)
            throw new NotSupportedException($"An MXF DV frame of {first.Length} bytes is shorter than the 120000 of the smallest DV frame.");
          var apt = first[4] & 0x07;
          var vs = 80 * 5 + 48;
          var stype = first[vs + 3] & 0x1F;
          var pal = (first[vs + 3] >> 5) & 0x01;
          var (container14, coding13, coding14) = stype switch {
            0x18 => ((byte)(0x62 + pal), (byte)0x02, (byte)(0x07 + pal)),
            0x14 => ((byte)(0x60 + pal), (byte)0x02, (byte)(0x05 + pal)),
            0x04 => ((byte)(0x50 + pal), (byte)0x02, (byte)(0x03 + pal)),
            _ when apt == 0 => ((byte)(0x01 + pal), (byte)0x01, (byte)(0x01 + pal)),
            _ => ((byte)(0x40 + pal), (byte)0x02, (byte)(0x01 + pal)),
          };
          return (_Label(0x04, 0x01, 0x01, 0x01, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x02, container14, 0x01),
                  _Label(0x04, 0x01, 0x01, 0x01, 0x04, 0x01, 0x02, 0x02, 0x02, coding13, coding14, 0x00), 0x18, 0x01);
        }
        case Picture.Vc3: {
          var cid = first.Length >= 0x2C ? (int)BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(0x28)) : 0;
          var b13 = _Vc3Cids.FirstOrDefault(c => c.Cid == cid).Byte13;
          return (_Label(0x04, 0x01, 0x01, 0x0A, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x11, 0x01, 0x00),
                  _Label(0x04, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x02, 0x02, 0x71, b13, 0x00, 0x00), 0x15, 0x0C);
        }
        case Picture.ProRes: {
          byte profile = stream.Codec.ToString() switch {
            "apco" => 0x01, "apcs" => 0x02, "apch" => 0x04, "ap4h" => 0x05, "ap4x" => 0x06, _ => 0x03,
          };
          return (_Label(0x04, 0x01, 0x01, 0x0D, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x1C, 0x01, 0x00),
                  _Label(0x04, 0x01, 0x01, 0x0D, 0x04, 0x01, 0x02, 0x02, 0x03, 0x06, profile, 0x00), 0x15, 0x17);
        }
        case Picture.DnxUncompressed:
          // RDD 50's own container and coding labels, as FFmpeg's demuxer tables state them; the
          // item/element pair is the one every other picture essence this writer frames carries.
          return (_Label(0x04, 0x01, 0x01, 0x0D, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x1E, 0x01, 0x00),
                  _Label(0x04, 0x01, 0x01, 0x0D, 0x04, 0x01, 0x02, 0x02, 0x03, 0x07, 0x01, 0x00), 0x15, 0x02);
        case Picture.JpegXs: {
          // SMPTE ST 2124 Tables 2 and 3.
          var info = this._JpegXs(first);
          byte profile = info.Profile switch {
            0x3540 => 0x02, 0x3A40 => 0x03, 0x3E40 => 0x04, 0x1500 => 0x05, 0x1A00 => 0x06, 0x2500 => 0x07, 0x4A40 => 0x08, 0x4E40 => 0x09, _ => 0x01,
          };
          return (_Label(0x04, 0x01, 0x01, 0x0D, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x21, (byte)(info.Fields == JpegXsFields.Progressive ? 0x01 : 0x02), 0x00),
                  _Label(0x04, 0x01, 0x01, 0x0D, 0x04, 0x01, 0x02, 0x02, 0x03, 0x08, profile, 0x00), 0x15, 0x1A);
        }
        case Picture.Uyvy:
          return (_Label(0x04, 0x01, 0x01, 0x01, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x05, 0x7F, 0x01),
                  _Label(0x04, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01), 0x15, 0x02);
        default:
          return (_Label(0x04, 0x01, 0x01, 0x01, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x05, 0x7F, 0x01),
                  _Label(0x04, 0x01, 0x01, 0x0A, 0x04, 0x01, 0x02, 0x01, 0x01, 0x02, 0x02, 0x01), 0x15, 0x02);
      }
    }

    private JpegXsVideoInfo? _jpegXs;

    /// <summary>What describes the JPEG XS pictures, once every one of them is known to go with it.</summary>
    private JpegXsVideoInfo _JpegXs(byte[] first) {
      if (this._jpegXs is { } known)
        return known;

      var info = JpegXsVideoInfo.Complete(this._w._streams[this._w._video], first);
      if (info.Sampling == null)
        throw new NotSupportedException("An MXF descriptor for JPEG XS states R, G, B or Y, Cb, Cr with or without alpha; grey pictures and sensor mosaics have none.");

      foreach (var frame in this._w._frames) {
        var codestreams = JpegXsPicture.Split(frame);
        if (codestreams[0].Info.IsTemporal)
          throw new NotSupportedException("SMPTE ST 2124 has no label for JPEG XS with temporal coding (TDC profiles).");
        if ((codestreams[0].Info.Width, codestreams[0].Info.Height, codestreams.Length == 1) != (info.Width, info.CodedHeight, info.Fields == JpegXsFields.Progressive))
          throw new NotSupportedException("An MXF descriptor holds for all JPEG XS pictures, and these differ in size or in having fields.");
      }

      return this._jpegXs = info;
    }

    /// <summary>The items of a picture descriptor that only JPEG XS needs, and the set that repeats its codestream header (ST 2124 section 9.2).</summary>
    private void _JpegXsDescriptor(SetWriter set, SetWriter codestream, byte[] first) {
      var info = this._JpegXs(first);
      var header = JpegXsPicture.Split(first)[0].Info;
      var isRgb = info.Sampling is JpegXsVideoInfo.Rgb or JpegXsVideoInfo.RgbAlpha;
      var isFullRange = info.Colours is { IsFullRange: true };
      var unit = 1u << info.Depth - 8;
      uint black = isFullRange ? 0 : 16 * unit, white = isFullRange ? (1u << info.Depth) - 1 : 235 * unit;
      if (info.Fields != JpegXsFields.Progressive)
        set.UInt8(0x3212, (byte)(info.Fields == JpegXsFields.BottomFirst ? 2 : 1));

      var labels = MxfLabels.ColourLabels(info.Colours?.Primaries ?? 2, info.Colours?.Transfer ?? 2, info.Colours?.Matrix ?? 2);
      if (labels.Primaries != null)
        set.Bytes(0x3219, labels.Primaries);
      if (labels.Transfer != null)
        set.Bytes(0x3210, labels.Transfer);
      if (isRgb) {
        set.UInt32(0x3406, white);
        set.UInt32(0x3407, black);
        set.UInt8(0x3405, 0); // left to right, top to bottom
        var layout = new byte[16];
        for (var c = 0; c < header.Components.Length; ++c)
          (layout[2 * c], layout[2 * c + 1]) = ((byte)"RGBA"[c], (byte)header.Components[c].BitDepth);
        set.Bytes(0x3401, layout);
      } else {
        if (labels.Equations != null)
          set.Bytes(0x321A, labels.Equations);
        set.UInt32(0x3304, black);
        set.UInt32(0x3305, white);
        set.UInt32(0x3306, isFullRange ? 1u << info.Depth : 224 * unit + 1);
      }

      var uid = this._Uid(MxfLabels.SetJpegXsSubDescriptor);
      set.Batch(SUB_DESCRIPTORS, [uid]);
      codestream.Bytes(0x3C0A, uid);
      codestream.UInt16(JXS_PROFILE, (ushort)header.Profile);
      codestream.UInt16(JXS_LEVEL, (ushort)header.Level);
      codestream.UInt16(JXS_WIDTH, (ushort)header.Width);
      codestream.UInt16(JXS_HEIGHT, (ushort)header.Height);
      codestream.UInt8(JXS_COMPONENTS, (byte)header.Components.Length);
      codestream.Bytes(JXS_COMPONENT_TABLE, header.ComponentTable);
      codestream.UInt16(JXS_PRECINCT_WIDTH, (ushort)header.PrecinctWidthUnits);
      codestream.UInt16(JXS_SLICE_HEIGHT, (ushort)header.SliceHeight);
    }

    /// <summary>Profile, level, chroma format and aspect ratio code from the first sequence header and extension.</summary>
    private static (int Profile, int Level, int Chroma, int Aspect) _Mpeg2Sequence(ReadOnlySpan<byte> data) {
      int profile = -1, level = -1, chroma = 1, aspect = 0;
      for (var i = 0; i + 6 < data.Length; ++i) {
        if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1)
          continue;

        if (data[i + 3] == 0xB3 && i + 7 < data.Length)
          aspect = data[i + 7] >> 4;
        else if (data[i + 3] == 0xB5 && (data[i + 4] & 0xF0) == 0x10) {
          profile = data[i + 4] & 0x07;
          level = data[i + 5] >> 4;
          chroma = (data[i + 5] >> 1) & 0x03;
          break;
        } else if (data[i + 3] == 0x00)
          break;
      }

      return (profile, level, chroma, aspect);
    }

    // ------------------------------------------------------------------------------------------
    // Index
    // ------------------------------------------------------------------------------------------

    private sealed record IndexEntries(sbyte[] TemporalOffsets, sbyte[] KeyFrameOffsets, byte[] Flags, bool Reordering);

    /// <summary>Flags, temporal and key-frame offsets per edit unit — FFmpeg's <c>mxf_parse_mpeg2_frame</c> and <c>mxf_write_index_table_segment</c>.</summary>
    private IndexEntries _IndexEntries(MediaStreamInfo stream, List<byte[]> frames) {
      var n = frames.Count;
      var flags = new byte[n];
      var temporalRefs = new int[n];
      var reordering = false;

      if (this._w._picture == Picture.Mpeg2) {
        var closedGop = false;
        for (var f = 0; f < n; ++f) {
          var data = frames[f];
          byte e = 0;
          for (var i = 0; i + 5 < data.Length; ++i) {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1)
              continue;

            var code = data[i + 3];
            if (code == 0xB3)
              e |= 0x40;
            else if (code == 0xB8) {
              closedGop = ((data[i + 7] >> 6) & 0x01) != 0;
              if (closedGop && (e & 0x40) != 0)
                e |= 0x80;
            } else if (code == 0x00) {
              var type = (data[i + 5] >> 3) & 0x07;
              temporalRefs[f] = (data[i + 4] << 2) | (data[i + 5] >> 6);
              if (type == 2) {
                e |= 0x22;
                closedGop = false;
              } else if (type == 3) {
                e |= closedGop ? (byte)0x13 : (byte)0x33;
                reordering = true;
              }

              break;
            }
          }

          flags[f] = e;
        }
      } else {
        Array.Fill(flags, (byte)0xC0);
      }

      var temporal = new sbyte[n];
      var keyOffsets = new sbyte[n];
      int keyIndex = 0, lastKeyIndex = 0;
      for (var i = 0; i < n; ++i) {
        var offset = 0;
        if ((flags[i] & 0x33) == 0) {
          lastKeyIndex = keyIndex;
          keyIndex = i;
        }

        if (reordering) {
          var inGop = i - keyIndex;
          if (inGop != temporalRefs[i]) {
            var j = keyIndex;
            while (j < n && temporalRefs[j] != inGop)
              ++j;
            if (j < n)
              offset = j - keyIndex - inGop;
          }
        }

        temporal[i] = _Offset(offset);
        if ((flags[i] & 0x30) == 0x30)
          keyOffsets[i] = _Offset(lastKeyIndex - i);
        else {
          keyOffsets[i] = _Offset(keyIndex - i);
          if ((flags[i] & 0x20) == 0x20)
            lastKeyIndex = keyIndex;
        }

        if ((flags[i] & 0x33) == 0 && (flags[i] & 0x40) != 0 && offset == 0)
          flags[i] |= 0x80;
      }

      return new(temporal, keyOffsets, flags, reordering);
    }

    private static sbyte _Offset(int value)
      => value is < -128 or > 127
        ? throw new NotSupportedException($"An MXF index entry offset of {value} edit units does not fit the signed byte ST 377 gives it; the GOP is too long.")
        : (sbyte)value;

    private byte[] _IndexSegments(IndexEntries entries, long[] cpOffsets, uint[][] slices, MediaStreamInfo picture) {
      var sliceCount = slices.Length == 0 ? 0 : slices[0].Length;
      var entrySize = 11 + 4 * sliceCount;
      var perSegment = (0xFFFF - 8) / entrySize;
      using var output = new MemoryStream();
      for (var start = 0; start < this._editUnits; start += perSegment) {
        var count = Math.Min(perSegment, this._editUnits - start);
        var set = new SetWriter(null);
        set.Bytes(0x3C0A, this._Uid(0x0110));
        set.Rational(0x3F0B, this._w._editRate);
        set.Int64(0x3F0C, start);
        set.Int64(0x3F0D, count);
        set.UInt32(0x3F05, 0);
        set.UInt32(0x3F06, _INDEX_SID);
        set.UInt32(0x3F07, _BODY_SID);
        set.UInt8(0x3F08, (byte)sliceCount);

        var delta = new byte[8 + 6 * (1 + sliceCount)];
        BinaryPrimitives.WriteUInt32BigEndian(delta, (uint)(1 + sliceCount));
        BinaryPrimitives.WriteUInt32BigEndian(delta.AsSpan(4), 6);
        delta[8] = entries.Reordering ? (byte)0xFF : (byte)0x00; // PosTableIndex: -1 = apply temporal reordering
        for (var s = 0; s < sliceCount; ++s)
          delta[8 + 6 * (s + 1) + 1] = (byte)(s + 1); // each sound element opens a slice of its own
        set.Bytes(0x3F09, delta);

        var array = new byte[8 + count * entrySize];
        BinaryPrimitives.WriteUInt32BigEndian(array, (uint)count);
        BinaryPrimitives.WriteUInt32BigEndian(array.AsSpan(4), (uint)entrySize);
        for (var i = 0; i < count; ++i) {
          var e = array.AsSpan(8 + i * entrySize, entrySize);
          var unit = start + i;
          e[0] = (byte)entries.TemporalOffsets[unit];
          e[1] = (byte)entries.KeyFrameOffsets[unit];
          e[2] = entries.Flags[unit];
          BinaryPrimitives.WriteInt64BigEndian(e[3..], cpOffsets[unit]);
          for (var s = 0; s < sliceCount; ++s)
            BinaryPrimitives.WriteUInt32BigEndian(e[(11 + 4 * s)..], slices[unit][s]);
        }

        set.Bytes(0x3F0A, array);
        set.WriteTo(output, MxfLabels.IndexTableSegmentKey);
      }

      return output.ToArray();
    }

    // ------------------------------------------------------------------------------------------
    // Header metadata
    // ------------------------------------------------------------------------------------------

    private byte[] _HeaderMetadata(
      List<int> order, uint[] trackNumbers, byte[] containerLabel, byte[] codingLabel, List<byte[]> essenceContainers,
      byte[] opLabel, MediaStreamInfo picture, byte[] first) {
      var w = this._w;
      var used = new SortedSet<int>();
      var sets = new List<(byte[] Key, SetWriter Set)>();
      SetWriter New(ushort type) {
        var key = new byte[16];
        MxfLabels.MetadataSetPrefix.CopyTo(key);
        key[13] = (byte)(type >> 8);
        key[14] = (byte)type;
        if (type == MxfLabels.SetJpegXsSubDescriptor)
          key[15] = 0x02;
        var set = new SetWriter(used);
        sets.Add((key, set));
        return set;
      }

      var duration = (long)this._editUnits;
      var timestamp = Timestamp(w._metadata.CreationTime);
      var materialUmid = this._Umid(0x00);
      var sourceUmid = this._Umid(0x10);

      var prefaceUid = this._Uid(MxfLabels.SetPreface);
      var identificationUid = this._Uid(MxfLabels.SetIdentification);
      var storageUid = this._Uid(MxfLabels.SetContentStorage);
      var materialUid = this._Uid(MxfLabels.SetMaterialPackage);
      var sourceUid = this._Uid(MxfLabels.SetSourcePackage);
      var ecdUid = this._Uid(MxfLabels.SetEssenceContainerData);

      var preface = New(MxfLabels.SetPreface);
      preface.Bytes(0x3C0A, prefaceUid);
      preface.Bytes(0x3B02, timestamp);
      preface.UInt16(0x3B05, 259);
      preface.UInt32(0x3B07, 1);
      preface.Batch(0x3B06, [identificationUid]);
      preface.Bytes(0x3B03, storageUid);
      preface.Bytes(0x3B09, opLabel);
      preface.Batch(0x3B0A, essenceContainers);
      preface.Batch(0x3B0B, []);

      var identification = New(MxfLabels.SetIdentification);
      identification.Bytes(0x3C0A, identificationUid);
      identification.Bytes(0x3C09, this._Uid(0x0000));
      identification.Text(0x3C01, "Hawkynt");
      identification.Text(0x3C02, "Hawkynt.FileFormats.Video");
      identification.Text(0x3C04, typeof(MxfWriter).Assembly.GetName().Version?.ToString() ?? "0");
      identification.Bytes(0x3C05, ProductUid);
      identification.Bytes(0x3C06, timestamp);

      var storage = New(MxfLabels.SetContentStorage);
      storage.Bytes(0x3C0A, storageUid);
      storage.Batch(0x1901, [materialUid, sourceUid]);
      storage.Batch(0x1902, [ecdUid]);

      // Both packages: a timecode track, then one track per stream in content-package order.
      var trackIds = new uint[w._streams.Length];
      for (var k = 0; k < order.Count; ++k)
        trackIds[order[k]] = (uint)(k + 2);

      foreach (var (isMaterial, packageUid, umid) in new[] { (true, materialUid, materialUmid), (false, sourceUid, sourceUmid) }) {
        var trackUids = new List<byte[]>();
        var package = New(isMaterial ? MxfLabels.SetMaterialPackage : MxfLabels.SetSourcePackage);
        package.Bytes(0x3C0A, packageUid);
        package.Bytes(0x4401, umid);
        package.Bytes(0x4405, timestamp);
        package.Bytes(0x4404, timestamp);
        if (isMaterial && !string.IsNullOrEmpty(w._metadata.Title))
          package.Text(0x4402, w._metadata.Title!);

        // Timecode track.
        {
          var trackUid = this._Uid(MxfLabels.SetTrack);
          var sequenceUid = this._Uid(MxfLabels.SetSequence);
          var componentUid = this._Uid(MxfLabels.SetTimecodeComponent);
          trackUids.Add(trackUid);
          this._Track(New(MxfLabels.SetTrack), trackUid, _TIMECODE_TRACK_ID, 0, sequenceUid);
          var sequence = New(MxfLabels.SetSequence);
          sequence.Bytes(0x3C0A, sequenceUid);
          sequence.Bytes(0x0201, MxfLabels.DataDefinitionTimecode);
          sequence.Int64(0x0202, duration);
          sequence.Batch(0x1001, [componentUid]);
          var component = New(MxfLabels.SetTimecodeComponent);
          component.Bytes(0x3C0A, componentUid);
          component.Bytes(0x0201, MxfLabels.DataDefinitionTimecode);
          component.Int64(0x0202, duration);
          component.Int64(0x1501, 0);
          component.UInt16(0x1502, (ushort)Math.Ceiling((double)w._editRate.Numerator / w._editRate.Denominator));
          component.UInt8(0x1503, 0);
        }

        foreach (var s in order) {
          var trackUid = this._Uid(MxfLabels.SetTrack);
          var sequenceUid = this._Uid(MxfLabels.SetSequence);
          var clipUid = this._Uid(MxfLabels.SetSourceClip);
          trackUids.Add(trackUid);
          this._Track(New(MxfLabels.SetTrack), trackUid, trackIds[s], isMaterial ? 0 : trackNumbers[s], sequenceUid);
          var dataDefinition = s == w._video ? MxfLabels.DataDefinitionPicture : MxfLabels.DataDefinitionSound;
          var sequence = New(MxfLabels.SetSequence);
          sequence.Bytes(0x3C0A, sequenceUid);
          sequence.Bytes(0x0201, dataDefinition);
          sequence.Int64(0x0202, duration);
          sequence.Batch(0x1001, [clipUid]);
          var clip = New(MxfLabels.SetSourceClip);
          clip.Bytes(0x3C0A, clipUid);
          clip.Bytes(0x0201, dataDefinition);
          clip.Int64(0x0202, duration);
          clip.Int64(0x1201, 0);
          clip.Bytes(0x1101, isMaterial ? sourceUmid : new byte[32]);
          clip.UInt32(0x1102, isMaterial ? trackIds[s] : 0);
        }

        package.Batch(0x4403, trackUids);
        if (!isMaterial) {
          var descriptorUid = this._Uid(order.Count > 1 ? MxfLabels.SetMultipleDescriptor : MxfLabels.SetCdciDescriptor);
          package.Bytes(0x4701, descriptorUid);
          var subUids = new List<byte[]>();
          SetWriter? multiple = null;
          if (order.Count > 1) {
            multiple = New(MxfLabels.SetMultipleDescriptor);
            multiple.Bytes(0x3C0A, descriptorUid);
            multiple.Rational(0x3001, w._editRate);
            multiple.Int64(0x3002, duration);
            multiple.Bytes(0x3004, _GenericMultipleEssence);
          }

          foreach (var s in order) {
            var uid = order.Count > 1 ? this._Uid(0x0128) : descriptorUid;
            subUids.Add(uid);
            if (s == w._video) {
              var isRgb = w._picture == Picture.JpegXs && this._JpegXs(first).Sampling is JpegXsVideoInfo.Rgb or JpegXsVideoInfo.RgbAlpha;
              var descriptor = New(w._picture == Picture.Mpeg2 ? MxfLabels.SetMpeg2VideoDescriptor : isRgb ? MxfLabels.SetRgbaDescriptor : MxfLabels.SetCdciDescriptor);
              this._PictureDescriptor(descriptor, uid, trackIds[s], containerLabel, codingLabel, picture, first, duration);
              if (w._picture == Picture.JpegXs)
                this._JpegXsDescriptor(descriptor, New(MxfLabels.SetJpegXsSubDescriptor), first);
            }
            else
              this._SoundDescriptor(New(MxfLabels.SetWaveDescriptor), uid, trackIds[s], w._streams[s], duration);
          }

          multiple?.Batch(0x3F01, subUids);
        }
      }

      var ecd = New(MxfLabels.SetEssenceContainerData);
      ecd.Bytes(0x3C0A, ecdUid);
      ecd.Bytes(0x2701, sourceUmid);
      ecd.UInt32(0x3F07, _BODY_SID);
      ecd.UInt32(0x3F06, _INDEX_SID);

      using var output = new MemoryStream();
      WritePrimer(output, used);
      foreach (var (key, set) in sets)
        set.WriteTo(output, key);

      return output.ToArray();
    }

    /// <summary>The primer pack: every local tag the sets use, with its label.</summary>
    internal static void WritePrimer(Stream output, SortedSet<int> used) {
      var primer = new byte[8 + 18 * used.Count];
      BinaryPrimitives.WriteUInt32BigEndian(primer, (uint)used.Count);
      BinaryPrimitives.WriteUInt32BigEndian(primer.AsSpan(4), 18);
      var p = 8;
      foreach (var tag in used) {
        BinaryPrimitives.WriteUInt16BigEndian(primer.AsSpan(p), (ushort)tag);
        _LocalTags[tag].CopyTo(primer, p + 2);
        p += 18;
      }

      output.Write(MxfLabels.PrimerPackKey);
      Span<byte> ber = stackalloc byte[4];
      MxfLabels.WriteBer4(ber, primer.Length);
      output.Write(ber);
      output.Write(primer);
    }

    internal static readonly byte[] ProductUid = [0x48, 0x61, 0x77, 0x6B, 0x79, 0x6E, 0x74, 0x4D, 0x58, 0x46, 0x57, 0x72, 0x69, 0x74, 0x65, 0x72];

    private void _Track(SetWriter track, byte[] uid, uint trackId, uint trackNumber, byte[] sequenceUid) {
      track.Bytes(0x3C0A, uid);
      track.UInt32(0x4801, trackId);
      track.UInt32(0x4804, trackNumber);
      track.Rational(0x4B01, this._w._editRate);
      track.Int64(0x4B02, 0);
      track.Bytes(0x4803, sequenceUid);
    }

    private void _PictureDescriptor(
      SetWriter set, byte[] uid, uint trackId, byte[] container, byte[] coding, MediaStreamInfo stream, byte[] first, long duration) {
      var width = stream.Width;
      var height = stream.Height;
      if (width <= 0 || height <= 0)
        throw new NotSupportedException($"MXF picture descriptor needs the video stream's size, and stream {stream.Index} states {width}x{height}.");

      var isRgb = false;
      var isFieldCoded = false;
      var (depth, horizontal, vertical) = (8, 2, 1);
      var aspect = new Rational(width, height);
      switch (this._w._picture) {
        case Picture.Mpeg2: {
          var (_, _, chroma, code) = _Mpeg2Sequence(first);
          (horizontal, vertical) = chroma switch { 2 => (2, 1), 3 => (1, 1), _ => (2, 2) };
          aspect = code switch { 2 => new(4, 3), 3 => new(16, 9), 4 => new(221, 100), _ => aspect };
          break;
        }
        case Picture.Dv: {
          var stype = first[80 * 5 + 48 + 3] & 0x1F;
          var pal = ((first[80 * 5 + 48 + 3] >> 5) & 0x01) != 0;
          (horizontal, vertical) = stype is 0x04 or 0x14 or 0x18 ? (2, 1) : pal ? (2, 2) : (4, 1);
          aspect = stype is 0x14 or 0x18 ? new(16, 9) : new(4, 3);
          break;
        }
        case Picture.ProRes:
          depth = 10;
          if (stream.Codec.ToString().StartsWith("ap4", StringComparison.Ordinal))
            horizontal = 1;
          break;
        case Picture.V210:
          depth = 10;
          break;
        case Picture.DnxUncompressed:
          _DnxucSampling(first, out depth, out horizontal, out vertical);
          break;
        case Picture.JpegXs: {
          var info = this._JpegXs(first);
          (width, height) = (info.Width, info.Height);
          aspect = new(width, height);
          depth = info.Depth;
          isRgb = info.Sampling is JpegXsVideoInfo.Rgb or JpegXsVideoInfo.RgbAlpha;
          isFieldCoded = info.Fields != JpegXsFields.Progressive;
          (horizontal, vertical) = info.Sampling switch {
            JpegXsVideoInfo.Yuv444 or JpegXsVideoInfo.YuvAlpha444 => (1, 1),
            JpegXsVideoInfo.Yuv420 => (2, 2),
            _ => (2, 1),
          };
          if (isFieldCoded)
            height = info.CodedHeight;
          break;
        }
      }

      var g = (long)System.Numerics.BigInteger.GreatestCommonDivisor(aspect.Numerator, aspect.Denominator);
      aspect = new(aspect.Numerator / g, aspect.Denominator / g);

      set.Bytes(0x3C0A, uid);
      set.UInt32(0x3006, trackId);
      set.Rational(0x3001, this._w._editRate);
      set.Int64(0x3002, duration);
      set.Bytes(0x3004, container);
      set.UInt32(0x3203, (uint)width);
      set.UInt32(0x3202, (uint)height);
      set.UInt32(0x3209, (uint)width);
      set.UInt32(0x3208, (uint)height);
      set.UInt8(0x320C, (byte)(isFieldCoded ? 1 : 0)); // separate fields or full frame
      var lineMap = new byte[16];
      BinaryPrimitives.WriteUInt32BigEndian(lineMap, 2);
      BinaryPrimitives.WriteUInt32BigEndian(lineMap.AsSpan(4), 4);
      set.Bytes(0x320D, lineMap);
      set.Rational(0x320E, aspect);
      set.Bytes(0x3201, coding);
      if (isRgb)
        return;
      set.UInt32(0x3301, (uint)depth);
      set.UInt32(0x3302, (uint)horizontal);
      set.UInt32(0x3308, (uint)vertical);
    }

    /// <summary>Depth and chroma sampling from the first frame's pack box, so the picture descriptor
    /// states what the essence actually carries: the RGB layouts sample one-to-one, the YUV 4:2:2
    /// layouts two-to-one horizontally. The variant is a property of the frame, not of the stream,
    /// but a stream that mixes them is described by its first frame — the thing the MPEG-2 and DV
    /// cases do with their first sequence header.</summary>
    private static void _DnxucSampling(byte[] first, out int depth, out int horizontal, out int vertical) {
      depth = 0;
      horizontal = 0;
      vertical = 0;

      if (first.Length < 28 || !first.AsSpan(4, 4).SequenceEqual("pack"u8) || !first.AsSpan(12, 4).SequenceEqual("sinf"u8))
        throw new NotSupportedException(
          "An MXF DNxUncompressed stream must open with a pack box whose sinf states the picture; the first frame "
          + "here is not one, so the descriptor cannot say what depth and sampling the essence carries.");

      var tag = first.AsSpan(24, 4);
      if (tag.SequenceEqual("rg08"u8))
        (depth, horizontal, vertical) = (8, 1, 1);
      else if (tag.SequenceEqual("rg10"u8))
        (depth, horizontal, vertical) = (10, 1, 1);
      else if (tag.SequenceEqual("rg12"u8))
        (depth, horizontal, vertical) = (12, 1, 1);
      else if (tag.SequenceEqual(" rgh"u8))
        (depth, horizontal, vertical) = (16, 1, 1);
      else if (tag.SequenceEqual(" rgf"u8))
        (depth, horizontal, vertical) = (32, 1, 1);
      else if (tag.SequenceEqual("y208"u8))
        (depth, horizontal, vertical) = (8, 2, 1);
      else if (tag.SequenceEqual("y210"u8))
        (depth, horizontal, vertical) = (10, 2, 1);
      else if (tag.SequenceEqual("y212"u8))
        (depth, horizontal, vertical) = (12, 2, 1);
      else
        throw new NotSupportedException(
          $"An MXF DNxUncompressed picture descriptor was asked about component "
          + $"'{Encoding.ASCII.GetString(tag)}', which this package does not write; the descriptor cannot "
          + "state a depth and sampling for it.");
    }

    private void _SoundDescriptor(SetWriter set, byte[] uid, uint trackId, MediaStreamInfo stream, long duration) {
      var blockAlign = stream.Channels * (stream.BitsPerSample / 8);
      set.Bytes(0x3C0A, uid);
      set.UInt32(0x3006, trackId);
      set.Rational(0x3001, this._w._editRate);
      set.Int64(0x3002, duration);
      set.Bytes(0x3004, _WaveContainer);
      set.Rational(0x3D03, new Rational(stream.SampleRate, 1));
      set.UInt8(0x3D02, 1);
      set.UInt32(0x3D07, (uint)stream.Channels);
      set.UInt32(0x3D01, (uint)stream.BitsPerSample);
      set.Bytes(0x3D06, _PcmCoding);
      set.UInt16(0x3D0A, (ushort)blockAlign);
      set.UInt32(0x3D09, (uint)(blockAlign * stream.SampleRate));
    }

    internal static byte[] Timestamp(DateTimeOffset? time) {
      var bytes = new byte[8];
      if (time is not { } t)
        return bytes;

      var utc = t.UtcDateTime;
      BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)utc.Year);
      bytes[2] = (byte)utc.Month;
      bytes[3] = (byte)utc.Day;
      bytes[4] = (byte)utc.Hour;
      bytes[5] = (byte)utc.Minute;
      bytes[6] = (byte)utc.Second;
      bytes[7] = (byte)(utc.Millisecond / 4);
      return bytes;
    }
  }

  /// <summary>Collects the items of one local set and writes it as a KLV with a four-byte BER length.</summary>
  internal sealed class SetWriter(SortedSet<int>? used) {

    private readonly List<(int Tag, byte[] Value)> _items = [];

    public void Bytes(int tag, byte[] value) {
      if (!_LocalTags.ContainsKey(tag))
        throw new InvalidOperationException($"Local tag 0x{tag:X4} has no label in the primer table.");
      used?.Add(tag);
      this._items.Add((tag, value));
    }

    public void UInt8(int tag, byte value) => this.Bytes(tag, [value]);

    public void UInt16(int tag, ushort value) {
      var bytes = new byte[2];
      BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
      this.Bytes(tag, bytes);
    }

    public void UInt32(int tag, uint value) {
      var bytes = new byte[4];
      BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
      this.Bytes(tag, bytes);
    }

    public void Int64(int tag, long value) {
      var bytes = new byte[8];
      BinaryPrimitives.WriteInt64BigEndian(bytes, value);
      this.Bytes(tag, bytes);
    }

    public void Rational(int tag, Rational value) {
      var bytes = new byte[8];
      BinaryPrimitives.WriteInt32BigEndian(bytes, checked((int)value.Numerator));
      BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), checked((int)value.Denominator));
      this.Bytes(tag, bytes);
    }

    public void Text(int tag, string value) => this.Bytes(tag, Encoding.BigEndianUnicode.GetBytes(value));

    public void Batch(int tag, IReadOnlyList<byte[]> items) {
      var bytes = new byte[8 + 16 * items.Count];
      BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)items.Count);
      BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 16);
      for (var i = 0; i < items.Count; ++i)
        items[i].AsSpan(0, 16).CopyTo(bytes.AsSpan(8 + 16 * i));
      this.Bytes(tag, bytes);
    }

    public void WriteTo(Stream output, ReadOnlySpan<byte> key) {
      var length = this._items.Sum(static i => 4 + i.Value.Length);
      output.Write(key);
      Span<byte> header = stackalloc byte[4];
      MxfLabels.WriteBer4(header, length);
      output.Write(header);
      foreach (var (tag, value) in this._items) {
        if (value.Length > 0xFFFF)
          throw new InvalidOperationException($"Local set item 0x{tag:X4} of {value.Length} bytes exceeds the 16-bit length ST 377 gives it.");
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)tag);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], (ushort)value.Length);
        output.Write(header);
        output.Write(value);
      }
    }
  }
}
