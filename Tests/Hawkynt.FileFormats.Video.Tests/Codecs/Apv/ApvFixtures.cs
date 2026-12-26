using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.ApvVideo;
using FileFormat.Core;

namespace FileFormat.Codecs.Apv.Tests;

/// <summary>
/// The APV streams committed beside these tests, and FFmpeg's decode of each of them.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><description>
///     <c>profile_400-10</c> and <c>profile_422-10</c> — FFmpeg's FATE samples
///     (<c>fate-suite.ffmpeg.org/apv/</c>), 320x180, the only APV files FATE carries.
///   </description></item>
///   <item><description>
///     <c>qp_F</c> — stream 13 of OpenAPV's decoder conformance set (<c>test/bitstream</c>, BSD-3-Clause,
///     bitstream MD5 36eb37bc3c9ac0e7daf00d59b70214e2 as <c>test/README.md</c> lists it): 422-12,
///     320x240, QP 0 with a DC difference that needs more than sixteen bits. The other twelve
///     conformance streams are 4K and 8K and too large to carry; <c>ApvConformanceOracleTests</c>
///     compares them when they are present on the machine.
///   </description></item>
///   <item><description>
///     <c>openapv_*</c> — written by OpenAPV's <c>oapv_app_enc</c> 1.1.3 from FFmpeg <c>testsrc2</c>
///     frames with noise, two frames each at 136x72 (not a whole number of macroblocks) unless noted:
///     400-10 at QP 20; 422-12 at QP 30 with chroma QP offsets +3/-2, three custom quantisation
///     matrices and mastering-display, content-light-level and frame-hash metadata; 444-10 at QP 25;
///     444-12 at QP 35 with a BT.2020/PQ full-range colour description; 4444-10 and 4444-12 with a
///     gradient alpha; and 422-10 at 520x264 in 256x128 tiles — three by three, the right column and
///     the bottom row partial — once with the tile sizes in the frame header and once without.
///   </description></item>
/// </list>
/// Beside each is FFmpeg n9.1's decode of it,
/// <code>
/// ffmpeg -i &lt;file&gt;.apv -an -fps_mode passthrough -f framemd5 &lt;file&gt;.framemd5
/// </code>
/// one MD5 a frame over the planes FFmpeg's planar raw video lays end to end — gray10le, yuv422p10le,
/// yuv422p12le, yuv444p10le, yuv444p12le, yuva444p10le or yuva444p12le. OpenAPV's <c>oapv_app_dec</c>
/// decodes every one of these files to the same bytes.
/// </remarks>
internal static class ApvFixtures {

  internal static readonly string[] All = [
    "profile_400-10", "profile_422-10", "qp_F",
    "openapv_p400_10", "openapv_p422_12_qm_md", "openapv_p444_10", "openapv_p444_12",
    "openapv_p4444_10", "openapv_p4444_12", "openapv_p422_10_tiles", "openapv_p422_10_tiles_nofh",
  ];

  internal static string Path(string name) => System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Apv", name);

  internal static byte[] Bytes(string fixture) => File.ReadAllBytes(Path(fixture + ".apv"));

  /// <summary>The access units of a fixture, as the raw <c>.apv</c> reader hands them out.</summary>
  internal static List<byte[]> AccessUnits(string fixture) {
    var container = ApvVideoContainer.FromBytes(Bytes(fixture));
    return ApvVideoContainer.ReadPackets(container).Select(static p => p.Data.ToArray()).ToList();
  }

  /// <summary>The per-frame MD5s FFmpeg recorded for a fixture.</summary>
  internal static List<string> FrameMd5(string fixture)
    => File.ReadAllLines(Path(fixture + ".framemd5"))
      .Where(static line => line.Length != 0 && line[0] != '#')
      .Select(static line => line.Split(',')[^1].Trim())
      .ToList();

  internal static string Md5(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

  internal static MediaStreamInfo Stream(int width, int height, int index = 0) => new() {
    Index = index, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("apv1"),
    Width = width, Height = height, TimeBase = new(1, 25), FrameRate = new(25, 1),
  };

  /// <summary>
  /// A synthetic picture for the given layout: smooth gradients with a hard edge and some texture,
  /// so every coefficient class gets exercised.
  /// </summary>
  internal static ApvPicture Picture(int width, int height, int chromaFormatIdc, int bitDepth, int seed = 0) {
    var picture = ApvPicture.Allocate(width, height, chromaFormatIdc, bitDepth);
    var maximum = (1 << bitDepth) - 1;
    for (var c = 0; c < picture.ComponentCount; ++c) {
      var stride = picture.Stride(c);
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < picture.VisibleWidth(c); ++x) {
          var value = (x * 37 + y * 23 + c * 101 + seed * 13) % (maximum + 1);
          if ((x / 5 + y / 3) % 4 == 0)
            value = maximum - value / 3;
          picture.Planes[c][y * stride + x] = (ushort)value;
        }
    }

    return picture;
  }

  /// <summary>FFmpeg's raw-video pixel format name for an APV layout.</summary>
  internal static string FFmpegPixelFormat(int chromaFormatIdc, int bitDepth) => chromaFormatIdc switch {
    0 => $"gray{bitDepth}le",
    2 => $"yuv422p{bitDepth}le",
    3 => $"yuv444p{bitDepth}le",
    _ => $"yuva444p{bitDepth}le",
  };
}
