using System;

namespace FileFormat.Asf;

/// <summary>Stream Buffer Engine media identifiers and recording attribute semantics.</summary>
/// <remarks>Wire identifiers: FFmpeg asf_tags.c, LGPL-2.1-or-later. Protection attributes:
/// Microsoft, Detecting Content Protection in Recorded TV Files.</remarks>
internal static class DvrMsAttributes {

  internal static ReadOnlySpan<byte> AudioMedia =>
    [0x9D, 0x8C, 0x17, 0x31, 0xE1, 0x03, 0x28, 0x45, 0xB5, 0x82, 0x3D, 0xF9, 0xDB, 0x22, 0xF5, 0x03];

  internal static ReadOnlySpan<byte> ContentEncryption =>
    [0xFB, 0xB3, 0x11, 0x22, 0x23, 0xBD, 0xD2, 0x11, 0xB4, 0xB7, 0x00, 0xA0, 0xC9, 0x55, 0xFC, 0x6E];

  internal static ReadOnlySpan<byte> ExtendedContentEncryption =>
    [0x14, 0xE6, 0x8A, 0x29, 0x22, 0x26, 0x17, 0x4C, 0xB9, 0x35, 0xDA, 0xE0, 0x7E, 0xE9, 0x28, 0x9C];

  internal static bool IsRecordingAttribute(string name)
    => name.StartsWith("WM/Media", StringComparison.OrdinalIgnoreCase)
       || name.StartsWith("WM/WMRV", StringComparison.OrdinalIgnoreCase)
       || name.Equals("RecordingTime", StringComparison.OrdinalIgnoreCase)
       || name.Equals("WM/EncodingTime", StringComparison.OrdinalIgnoreCase);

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
