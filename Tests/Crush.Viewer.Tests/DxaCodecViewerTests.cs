using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

/// <summary>Exercises the DXA codec through the registered native container and the Viewer.</summary>
[TestFixture]
public sealed class DxaCodecViewerTests {
  [Test]
  public void DxaPaletteAndDeltaPicturesCanBeSteppedSavedAndConverted() {
    var native = VideoFormatRegistry.WritableFormats.SingleOrDefault(f => f.PrimaryExtension == ".dxa");
    if (native is null)
      Assert.Inconclusive("The native DXA container writer is tracked in #1249.");

    using var scratch = new ScratchFolder("dxa-codec-viewer");
    const int width = 16, height = 16;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("DEXA"),
      Width = width, Height = height, BitsPerPixel = 8,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    var indices = new byte[width * height];
    new Random(1262).NextBytes(indices);
    for (var i = 0; i < 3; ++i) {
      if (i == 1)
        indices[0] ^= 1;
      var palette = Enumerable.Range(0, 768).Select(n => (byte)(n + (i == 2 ? 3 : 0))).ToArray();
      var picture = new RawImage {
        Width = width, Height = height, Format = PixelFormat.Indexed8,
        PixelData = indices, Palette = palette, PaletteCount = 256,
      };
      expected.Add(picture.ToRgb24());
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
    }
    Assert.That(packets[1].IsKeyFrame, Is.False);
    Assert.That(packets[2].Data.Span.EndsWith("NULL"u8), Is.True);

    var input = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.dxa"));
    File.WriteAllBytes(input.FullName, VideoFormatRegistry.Mux(native!.Format, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(input);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(expected.Count));
    for (var i = expected.Count - 1; i >= 0; --i)
      Assert.That(opened.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var saved = new FileInfo(Path.Combine(scratch.Directory.FullName, "saved.dxa"));
    var result = VideoService.Convert(input, native.Format, null, saved, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(saved).Select(f => f.Image.ToRgb24()).ToArray(), Is.EqualTo(expected));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    result = VideoService.Convert(input, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(avi).Select(f => f.Image.ToRgb24()).ToArray(), Is.EqualTo(expected));

    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "back.dxa"));
    result = VideoService.Convert(avi, native.Format, CodecTag.FromCharacters("DEXA"), back, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(back).Select(f => f.Image.ToRgb24()).ToArray(), Is.EqualTo(expected));
  }
}
