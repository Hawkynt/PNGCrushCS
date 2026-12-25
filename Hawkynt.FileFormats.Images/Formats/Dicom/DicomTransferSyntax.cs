using System;

namespace FileFormat.Dicom;

/// <summary>The DICOM transfer syntaxes this library reads, and writes where noted (PS3.5 Annex A, PS3.6 Table A-1).</summary>
public enum DicomTransferSyntax {

  /// <summary>Explicit VR Little Endian, <c>1.2.840.10008.1.2.1</c>. Read and written; the writer's default.</summary>
  ExplicitVrLittleEndian = 0,

  /// <summary>Implicit VR Little Endian, <c>1.2.840.10008.1.2</c>: the DICOM default transfer syntax. Read and written.</summary>
  ImplicitVrLittleEndian,

  /// <summary>Explicit VR Big Endian, <c>1.2.840.10008.1.2.2</c> (retired, still met in old files). Read and written.</summary>
  ExplicitVrBigEndian,

  /// <summary>Deflated Explicit VR Little Endian, <c>1.2.840.10008.1.2.1.99</c>: the data set after the file meta group, raw-deflated. Read and written.</summary>
  DeflatedExplicitVrLittleEndian,

  /// <summary>Encapsulated Uncompressed Explicit VR Little Endian, <c>1.2.840.10008.1.2.1.98</c>: native frames, one per fragment. Read and written.</summary>
  EncapsulatedUncompressed,

  /// <summary>RLE Lossless, <c>1.2.840.10008.1.2.5</c> (PS3.5 Annex G). Read and written.</summary>
  RleLossless,

  /// <summary>JPEG Baseline (Process 1), <c>1.2.840.10008.1.2.4.50</c>: 8-bit DCT. Read only.</summary>
  JpegBaseline,

  /// <summary>JPEG Extended (Process 2 and 4), <c>1.2.840.10008.1.2.4.51</c>: 8- or 12-bit DCT. Read only.</summary>
  JpegExtended,

  /// <summary>JPEG Lossless, Non-Hierarchical (Process 14), <c>1.2.840.10008.1.2.4.57</c>: any predictor. Read only.</summary>
  JpegLossless,

  /// <summary>JPEG Lossless, Process 14, Selection Value 1, <c>1.2.840.10008.1.2.4.70</c>. Read and written.</summary>
  JpegLosslessSv1,

  /// <summary>JPEG-LS Lossless, <c>1.2.840.10008.1.2.4.80</c>. Read and written.</summary>
  JpegLsLossless,

  /// <summary>JPEG-LS Lossy (Near-Lossless), <c>1.2.840.10008.1.2.4.81</c>. Read only.</summary>
  JpegLsNearLossless,

  /// <summary>JPEG 2000 Image Compression (Lossless Only), <c>1.2.840.10008.1.2.4.90</c>. Read, and written for 8-bit unsigned pictures.</summary>
  Jpeg2000Lossless,

  /// <summary>JPEG 2000 Image Compression, <c>1.2.840.10008.1.2.4.91</c>. Read only.</summary>
  Jpeg2000,

  /// <summary>High-Throughput JPEG 2000 (Lossless Only), <c>1.2.840.10008.1.2.4.201</c>. Read, and written for 8-bit unsigned pictures.</summary>
  HtJpeg2000Lossless,

  /// <summary>High-Throughput JPEG 2000 with RPCL Options (Lossless Only), <c>1.2.840.10008.1.2.4.202</c>. Read only.</summary>
  HtJpeg2000LosslessRpcl,

  /// <summary>High-Throughput JPEG 2000, <c>1.2.840.10008.1.2.4.203</c>. Read only.</summary>
  HtJpeg2000,
}

/// <summary>UIDs and properties of <see cref="DicomTransferSyntax"/> values.</summary>
public static class DicomTransferSyntaxes {

  private static readonly (DicomTransferSyntax Syntax, string Uid)[] _Uids = [
    (DicomTransferSyntax.ImplicitVrLittleEndian, "1.2.840.10008.1.2"),
    (DicomTransferSyntax.ExplicitVrLittleEndian, "1.2.840.10008.1.2.1"),
    (DicomTransferSyntax.ExplicitVrBigEndian, "1.2.840.10008.1.2.2"),
    (DicomTransferSyntax.DeflatedExplicitVrLittleEndian, "1.2.840.10008.1.2.1.99"),
    (DicomTransferSyntax.EncapsulatedUncompressed, "1.2.840.10008.1.2.1.98"),
    (DicomTransferSyntax.RleLossless, "1.2.840.10008.1.2.5"),
    (DicomTransferSyntax.JpegBaseline, "1.2.840.10008.1.2.4.50"),
    (DicomTransferSyntax.JpegExtended, "1.2.840.10008.1.2.4.51"),
    (DicomTransferSyntax.JpegLossless, "1.2.840.10008.1.2.4.57"),
    (DicomTransferSyntax.JpegLosslessSv1, "1.2.840.10008.1.2.4.70"),
    (DicomTransferSyntax.JpegLsLossless, "1.2.840.10008.1.2.4.80"),
    (DicomTransferSyntax.JpegLsNearLossless, "1.2.840.10008.1.2.4.81"),
    (DicomTransferSyntax.Jpeg2000Lossless, "1.2.840.10008.1.2.4.90"),
    (DicomTransferSyntax.Jpeg2000, "1.2.840.10008.1.2.4.91"),
    (DicomTransferSyntax.HtJpeg2000Lossless, "1.2.840.10008.1.2.4.201"),
    (DicomTransferSyntax.HtJpeg2000LosslessRpcl, "1.2.840.10008.1.2.4.202"),
    (DicomTransferSyntax.HtJpeg2000, "1.2.840.10008.1.2.4.203"),
  ];

  /// <summary>Transfer syntaxes that are recognised and refused by name, with the reason.</summary>
  private static readonly (string Prefix, string Reason)[] _Refused = [
    ("1.2.840.10008.1.2.4.92", "JPEG 2000 Part 2 multi-component (lossless only)"),
    ("1.2.840.10008.1.2.4.93", "JPEG 2000 Part 2 multi-component"),
    ("1.2.840.10008.1.2.4.94", "JPIP referenced"),
    ("1.2.840.10008.1.2.4.95", "JPIP referenced deflate"),
    ("1.2.840.10008.1.2.4.10", "MPEG-2 / MPEG-4 / HEVC video"),
    ("1.2.840.10008.1.2.4.11", "JPEG XL"),
    ("1.2.840.10008.1.2.4.20", "JPIP HTJ2K referenced"),
    ("1.2.840.10008.1.2.6.", "RFC 2557 MIME encapsulation"),
    ("1.2.840.10008.1.2.7.", "SMPTE ST 2110 video"),
    ("1.2.840.10008.1.2.8.1", "Deflated Image Frame Compression"),
    ("1.2.840.10008.1.2.4.5", "retired JPEG process (hierarchical or arithmetic)"),
    ("1.2.840.10008.1.2.4.6", "retired JPEG process (hierarchical or arithmetic)"),
  ];

  /// <summary>The UID of a transfer syntax.</summary>
  public static string Uid(DicomTransferSyntax syntax) {
    foreach (var (s, uid) in _Uids)
      if (s == syntax)
        return uid;

    throw new ArgumentOutOfRangeException(nameof(syntax), syntax, "Unknown DICOM transfer syntax.");
  }

  /// <summary>The transfer syntax a UID names, or <c>null</c> when it is not one this library reads.</summary>
  public static DicomTransferSyntax? FromUid(string? uid) {
    if (uid == null)
      return null;

    uid = uid.Trim('\0', ' ');
    foreach (var (s, u) in _Uids)
      if (u == uid)
        return s;

    return null;
  }

  /// <summary>Why a recognised but unsupported transfer syntax is refused, or <c>null</c> when it is not one of those.</summary>
  internal static string? RefusalReason(string uid) {
    foreach (var (prefix, reason) in _Refused)
      if (uid.StartsWith(prefix, StringComparison.Ordinal))
        return reason;

    return null;
  }

  /// <summary>Whether the pixel data of this syntax is encapsulated in fragments (PS3.5 A.4).</summary>
  public static bool IsEncapsulated(DicomTransferSyntax syntax) => syntax is not (
    DicomTransferSyntax.ImplicitVrLittleEndian or DicomTransferSyntax.ExplicitVrLittleEndian
    or DicomTransferSyntax.ExplicitVrBigEndian or DicomTransferSyntax.DeflatedExplicitVrLittleEndian);

  /// <summary>Whether the data set of this syntax is encoded with implicit VRs.</summary>
  public static bool IsImplicitVr(DicomTransferSyntax syntax) => syntax == DicomTransferSyntax.ImplicitVrLittleEndian;

  /// <summary>Whether the data set of this syntax is big-endian.</summary>
  public static bool IsBigEndian(DicomTransferSyntax syntax) => syntax == DicomTransferSyntax.ExplicitVrBigEndian;

  /// <summary>Whether the compression of this syntax can lose information.</summary>
  public static bool IsLossy(DicomTransferSyntax syntax) => syntax is DicomTransferSyntax.JpegBaseline
    or DicomTransferSyntax.JpegExtended or DicomTransferSyntax.JpegLsNearLossless
    or DicomTransferSyntax.Jpeg2000 or DicomTransferSyntax.HtJpeg2000;
}
