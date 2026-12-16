using System;
using FileFormat.Core;

namespace FileFormat.Asf;

/// <summary>Stream Buffer Engine media identifiers and recording attribute semantics.</summary>
/// <remarks>Wire identifiers: FFmpeg asf_tags.c, LGPL-2.1-or-later. Protection attributes:
/// Microsoft, Detecting Content Protection in Recorded TV Files.</remarks>
internal static class DvrMsAttributes {

  internal static ReadOnlySpan<byte> AudioMedia =>
    [0x9D, 0x8C, 0x17, 0x31, 0xE1, 0x03, 0x28, 0x45, 0xB5, 0x82, 0x3D, 0xF9, 0xDB, 0x22, 0xF5, 0x03];

  // Factual media type identifiers from CCExtractor asf_constants.h.
  internal static ReadOnlySpan<byte> NtscCaption =>
    [0x80, 0xEA, 0x0A, 0x67, 0x82, 0x3A, 0xD0, 0x11, 0xB7, 0x9B, 0x00, 0xAA, 0x00, 0x37, 0x67, 0xA7];

  internal static ReadOnlySpan<byte> AtscCaption =>
    [0x89, 0x8A, 0x8B, 0xB8, 0x49, 0xB0, 0x80, 0x4C, 0xAD, 0xCF, 0x58, 0x98, 0x98, 0x5E, 0x22, 0xC1];

  internal const string ExtendedDescriptor = "ASF/ExtendedContentDescription";
  internal const string MetadataRecord = "ASF/MetadataLibrary";

  internal static string? CaptionId(ReadOnlySpan<byte> data)
    => AsfGuid.Equals(data, NtscCaption) ? "DVR-MS/NTSC-CC"
      : AsfGuid.Equals(data, AtscCaption) ? "DVR-MS/ATSC-CC" : null;

  internal static bool IsEmbeddedCaption(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Subtitle && CaptionId(stream.CodecPrivateData.Span) is { } id && id == stream.CodecId;

  internal static ReadOnlySpan<byte> ContentEncryption =>
    [0xFB, 0xB3, 0x11, 0x22, 0x23, 0xBD, 0xD2, 0x11, 0xB4, 0xB7, 0x00, 0xA0, 0xC9, 0x55, 0xFC, 0x6E];

  internal static ReadOnlySpan<byte> ExtendedContentEncryption =>
    [0x14, 0xE6, 0x8A, 0x29, 0x22, 0x26, 0x17, 0x4C, 0xB9, 0x35, 0xDA, 0xE0, 0x7E, 0xE9, 0x28, 0x9C];

  internal static ReadOnlySpan<byte> Metadata =>
    [0xEA, 0xCB, 0xF8, 0xC5, 0xAF, 0x5B, 0x77, 0x48, 0x84, 0x67, 0xAA, 0x8C, 0x44, 0xFA, 0x4C, 0xCA];

  internal static ReadOnlySpan<byte> MetadataLibrary =>
    [0x94, 0x1C, 0x23, 0x44, 0x98, 0x94, 0xD1, 0x49, 0xA1, 0x41, 0x1D, 0x13, 0x4E, 0x45, 0x70, 0x54];

  internal static bool IsEmbeddedAudio(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Audio && AsfGuid.Equals(stream.ContainerPrivateData.Span, AudioMedia);

  internal static bool IsNativeVideo(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec == CodecTag.FromCharacters("DVR ");

  internal static bool IsNative(MediaStreamInfo stream) => IsEmbeddedAudio(stream) || IsNativeVideo(stream) || IsEmbeddedCaption(stream);

  internal static bool IsRecordingAttribute(string name)
    => name.StartsWith("WM/Media", StringComparison.OrdinalIgnoreCase)
       || name.StartsWith("WM/WMRV", StringComparison.OrdinalIgnoreCase)
       || name.Equals("RecordingTime", StringComparison.OrdinalIgnoreCase)
       || name.Equals("WM/EncodingTime", StringComparison.OrdinalIgnoreCase)
       || name.Equals("WM/VideoClosedCaptioning", StringComparison.OrdinalIgnoreCase)
       || name.StartsWith("WM/SubTitle", StringComparison.OrdinalIgnoreCase);

  internal static void RefuseProtected(string name, string value) {
    if (name.Equals("WM/WMRVContentProtected", StringComparison.OrdinalIgnoreCase)
        || name.Equals("WM/WMRVContentProtectedPercent", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Is_Protected", StringComparison.OrdinalIgnoreCase)) {
      if ((bool.TryParse(value, out var flag) && flag)
          || (ulong.TryParse(value, out var number) && number != 0))
        throw new NotSupportedException($"DVR-MS DRM-protected content ({name}) is not supported.");
    }
  }
}
