using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Snow.Tests;

/// <summary>
/// The Snow clips committed beside these tests, and FFmpeg's own decode of them.
/// </summary>
/// <remarks>
/// Every clip was written by FFmpeg's Snow encoder (n9.1) from its synthetic <c>testsrc</c> and
/// <c>testsrc2</c> sources, so nothing in them is anybody's footage; the commands are in
/// <c>Hawkynt.FileFormats.Video/Codecs/Snow/SPEC.md</c>. Between them they hold each of the four
/// sample layouts, lossless 5/3 and quantised 9/7 coefficients, 8x8 blocks, quarter-pixel vectors,
/// up to eight reference pictures and a picture size that is no multiple of anything. Beside each is
/// <code>
/// ffmpeg -i &lt;clip&gt;.avi -an -fps_mode passthrough -pix_fmt &lt;native&gt; -f framemd5 -fflags +bitexact &lt;clip&gt;.framemd5
/// </code>
/// one MD5 a frame over the planes laid end to end, which is exactly this package's planar layout.
/// </remarks>
internal static class SnowFixtures {

  internal static readonly string[] All = [
    "snow-410-lossless-mv4",
    "snow-410-mv4",
    "snow-420-gop3-refs3",
    "snow-420-lossless-mv4",
    "snow-420-lossy-qpel",
    "snow-420-odd-lossless",
    "snow-444-refs2-mv4",
    "snow-gray-refs8",
  ];

  /// <summary>The fixture's video stream and its packets, read through the registry's own AVI reader.</summary>
  internal static (MediaStreamInfo Stream, List<CodedPacket> Packets) Read(string fixture) {
    var data = File.ReadAllBytes(Path(fixture + ".avi"));
    var stream = VideoFormatRegistry.ReadStreams(data).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(SnowVideoDecoder.Accepts(stream), Is.True, $"'{fixture}.avi' is not described as Snow.");
    var packets = VideoFormatRegistry.ReadPackets(data).Where(p => p.StreamIndex == stream.Index).ToList();
    return (stream, packets);
  }

  /// <summary>FFmpeg's own per-frame checksums, in frame order.</summary>
  internal static List<string> ExpectedFrameDigests(string fixture) => File.ReadAllLines(Path(fixture + ".framemd5"))
    .Where(static line => !line.StartsWith('#') && line.Trim().Length > 0)
    .Select(static line => line.Split(',').Last().Trim())
    .ToList();

  internal static string Digest(RawImage picture) => Convert.ToHexString(MD5.HashData(picture.PixelData)).ToLowerInvariant();

  internal static string Path(string fileName) {
    var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "Snow", fileName);
    Assert.That(File.Exists(path), Is.True, $"The Snow fixture '{fileName}' was not copied beside the test assembly.");
    return path;
  }
}
