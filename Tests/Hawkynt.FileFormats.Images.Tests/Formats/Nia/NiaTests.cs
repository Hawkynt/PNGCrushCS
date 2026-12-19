using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Nie;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Nia.Tests;

/// <summary>NIA animations, held to the Wuffs specification's example, Wuffs' test files and Deark.</summary>
/// <remarks>
/// Set <c>NIA_CORPUS</c> to a folder holding Wuffs' <c>test/data</c> files <c>animated-red-blue.nia</c>
/// and <c>animated-red-blue.00000{0..3}.nie</c>; put <c>deark</c> on PATH and the writer is checked by it.
/// </remarks>
[TestFixture]
public sealed class NiaTests {

  // doc/spec/nie-spec.md, "Example NIA File": the French then the Italian flag, 3x2 bn4, ten loops.
  private static readonly byte[] _CrudeFlags = Convert.FromHexString(
    "6EC3AF41FF626E340300000002000000" + "009A0E2A00000000" + "6EC3AF45FF626E340300000002000000" +
    "FF0000FFFFFFFFFF0000FFFFFF0000FFFFFFFFFF0000FFFF" + "00CE2B7E00000000" + "6EC3AF45FF626E340300000002000000" +
    "00FF00FFFFFFFFFF0000FFFF00FF00FFFFFFFFFF0000FFFF" + "0A00000000000080");

  // RGBA of the flags.
  private static readonly byte[] _French = Convert.FromHexString("0000FFFFFFFFFFFFFF0000FF0000FFFFFFFFFFFFFF0000FF");
  private static readonly byte[] _Italian = Convert.FromHexString("00FF00FFFFFFFFFFFF0000FF00FF00FFFFFFFFFFFF0000FF");

  [Test]
  [Category("Conformance")]
  public void SpecificationExample_Decodes() {
    var file = NiaReader.FromSpan(_CrudeFlags);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.PixelConfig, file.LoopCount), Is.EqualTo((3, 2, NiePixelConfig.Bgra8, 10u)));
      Assert.That(file.Frames.Select(f => f.CumulativeDisplayDuration), Is.EqualTo(new[] { NiaFile.FlicksPerSecond, 3 * NiaFile.FlicksPerSecond }));
      Assert.That(NiaFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(NiaFile.ToRawImage(file, 0).ToRgba32(), Is.EqualTo(_French));
      Assert.That(NiaFile.ToRawImage(file, 1).ToRgba32(), Is.EqualTo(_Italian));
      Assert.That(NiaReader.ReadImageInfo(_CrudeFlags)!.Value.FrameCount, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void SpecificationExample_RewritesByteForByte()
    => Assert.That(NiaWriter.ToBytes(NiaReader.FromSpan(_CrudeFlags)), Is.EqualTo(_CrudeFlags));

  [Test]
  [Category("Unit")]
  public void OddSizesAtFourBytes_ArePadded() {
    var file = new NiaFile {
      Width = 3, Height = 1, PixelConfig = NiePixelConfig.BgraPremul8, LoopCount = 0,
      Frames = [new(5, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), new(9, [9, 9, 9, 9, 8, 8, 8, 8, 7, 7, 7, 7])],
    };
    var data = NiaWriter.ToBytes(file);
    Assert.That(data.Length, Is.EqualTo(16 + 2 * (8 + 16 + 12 + 4) + 8));
    var back = NiaReader.FromSpan(data);
    Assert.That(back.Frames.Select(f => f.PixelData), Is.EqualTo(file.Frames.Select(f => f.PixelData)));

    var dirty = data.ToArray();
    dirty[16 + 8 + 16 + 12] = 1;
    Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(dirty));
  }

  [Test]
  [Category("Unit")]
  public void SixteenBit_RoundTrips() {
    var pixels = Enumerable.Range(0, 2 * 2 * 8).Select(i => (byte)(i * 11)).ToArray();
    var file = new NiaFile { Width = 2, Height = 2, PixelConfig = NiePixelConfig.Bgra16, LoopCount = 3, Frames = [new(0, pixels)] };
    var back = NiaReader.FromSpan(NiaWriter.ToBytes(file));
    Assert.That((back.PixelConfig, back.LoopCount, back.Frames[0].PixelData), Is.EqualTo((NiePixelConfig.Bgra16, 3u, pixels)));
    Assert.That(NiaFile.ToRawImage(back).Format, Is.EqualTo(PixelFormat.Rgba64));
  }

  [Test]
  [Category("Unit")]
  public void ZeroFrames_IsValid() {
    var data = NiaWriter.ToBytes(new NiaFile { Width = 4, Height = 4, Frames = [] });
    var back = NiaReader.FromSpan(data);
    Assert.That(NiaFile.ImageCount(back), Is.Zero);
    Assert.Throws<InvalidOperationException>(() => NiaFile.ToRawImage(back));
  }

  [Test]
  [Category("Unit")]
  public void DraftRgbaOrder_IsReadAsBgra() {
    var draft = _CrudeFlags.ToArray();
    foreach (var at in new[] { 5, 24 + 5, 24 + 40 + 8 + 5 })
      draft[at] = (byte)'r';
    // Swap blue and red in the stored pixels so the picture is the same.
    foreach (var start in new[] { 24 + 16, 24 + 40 + 8 + 16 })
      for (var i = start; i < start + 24; i += 4)
        (draft[i], draft[i + 2]) = (draft[i + 2], draft[i]);

    var file = NiaReader.FromSpan(draft);
    Assert.That(NiaFile.ToRawImage(file, 0).ToRgba32(), Is.EqualTo(_French));
    Assert.That(NiaWriter.ToBytes(file), Is.EqualTo(_CrudeFlags));
  }

  [Test]
  [Category("Unit")]
  public void RawImage_BecomesOneFrame() {
    var image = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = _French };
    var back = NiaReader.FromSpan(NiaWriter.ToBytes(NiaFile.FromRawImage(image)));
    Assert.That((NiaFile.ImageCount(back), back.Frames[0].CumulativeDisplayDuration, back.LoopCount), Is.EqualTo((1, 0L, 0u)));
    Assert.That(NiaFile.ToRawImage(back).ToRgba32(), Is.EqualTo(_French));
  }

  [Test]
  [Category("Unit")]
  public void Malformed_IsRefused() {
    var decreasing = _CrudeFlags.ToArray();
    decreasing[64 + 3] = 0x00; // second duration 0x002BCE00 < first
    var mismatch = _CrudeFlags.ToArray();
    mismatch[24 + 8] = 4; // inner width 4
    var noFooter = _CrudeFlags[..^8];
    var badFooter = _CrudeFlags.ToArray();
    badFooter[^2] = 1;
    var version = _CrudeFlags.ToArray();
    version[4] = 0xFE;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(decreasing));
      Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(mismatch));
      Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(noFooter));
      Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(badFooter));
      Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(version));
    });
    for (var length = 0; length < _CrudeFlags.Length; ++length)
      Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(_CrudeFlags.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _CrudeFlags.ToArray();
    data[8] = data[9] = data[10] = 0xFF;
    data[11] = 0x7F;
    data[12] = data[13] = data[14] = 0xFF;
    data[15] = 0x7F;
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsAndWrites() {
    Assert.That(FormatRegistry.DetectFromBytes(_CrudeFlags), Is.EqualTo(ImageFormat.Nia));
    Assert.That(FormatRegistry.DetectFromExtension(".nia"), Is.EqualTo(ImageFormat.Nia));
    Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Nia));
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.Nie)]
  [Category("Unit")]
  public void ForeignPicture_IsRefused(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var data = FormatRegistry.Write(picture, format)!;
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.Nia));
    Assert.Throws<InvalidDataException>(() => NiaReader.FromSpan(data));
  }

  [Test]
  [Category("Conformance")]
  public void WuffsAnimation_MatchesItsPerFrameNieFiles() {
    var folder = Environment.GetEnvironmentVariable("NIA_CORPUS");
    if (string.IsNullOrWhiteSpace(folder) || !File.Exists(Path.Combine(folder, "animated-red-blue.nia")))
      Assert.Inconclusive("Set NIA_CORPUS to a folder with Wuffs' animated-red-blue.nia and its per-frame .nie files.");

    var file = NiaReader.FromSpan(File.ReadAllBytes(Path.Combine(folder, "animated-red-blue.nia")));
    Assert.That(NiaFile.ImageCount(file), Is.EqualTo(4));
    for (var i = 0; i < 4; ++i) {
      var nie = NieReader.FromBytes(File.ReadAllBytes(Path.Combine(folder, $"animated-red-blue.00000{i}.nie")));
      Assert.That(file.Frames[i].PixelData, Is.EqualTo(nie.PixelData), $"frame {i}");
    }
  }

  [Test]
  [Category("Conformance")]
  public void Deark_ExtractsTheFramesThisWriterWrote() {
    var frames = new[] { _French, _Italian, _French.Reverse().ToArray() };
    var file = new NiaFile {
      Width = 3, Height = 2, PixelConfig = NiePixelConfig.Bgra8, LoopCount = 0,
      Frames = frames.Select((rgba, i) => new NiaFrame(i * 1000L, NieFile.FromRawImage(new() { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = rgba }).PixelData)).ToArray(),
    };
    var directory = Directory.CreateTempSubdirectory("niaoracle");
    try {
      var input = Path.Combine(directory.FullName, "in.nia");
      File.WriteAllBytes(input, NiaWriter.ToBytes(file));
      using (var process = ExternalTool.StartOrIgnore("deark", $"-m nie -od \"{directory.FullName}\" \"{input}\"")) {
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
      }

      var extracted = Directory.GetFiles(directory.FullName, "*.nie").OrderBy(p => p, StringComparer.Ordinal).ToArray();
      Assert.That(extracted, Has.Length.EqualTo(frames.Length), "Deark found another number of frames");
      for (var i = 0; i < frames.Length; ++i) {
        var png = Path.Combine(directory.FullName, $"frame{i}");
        Directory.CreateDirectory(png);
        using (var process = ExternalTool.StartOrIgnore("deark", $"-m nie -od \"{png}\" \"{extracted[i]}\"")) {
          process.StandardOutput.ReadToEnd();
          process.WaitForExit();
        }

        var decoded = FormatRegistry.Read(new FileInfo(Directory.GetFiles(png, "*.png").Single()))!;
        Assert.That(decoded.ToRgba32(), Is.EqualTo(frames[i]), $"frame {i}");
      }
    } finally {
      directory.Delete(true);
    }
  }
}
