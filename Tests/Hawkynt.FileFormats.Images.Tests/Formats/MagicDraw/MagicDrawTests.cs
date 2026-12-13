using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.MagicDraw.Tests;

[TestFixture]
public sealed class MagicDrawTests {
  [Test]
  [Category("Unit")]
  public void LiteralAndRepeatPacketsAndDisplayGeometry() {
    using var stream = new MemoryStream();
    stream.Write(new byte[] { 2, 0x80, 0x01, 131, 0xFF });
    for (var remaining = 19200 - 5; remaining > 0;) {
      var count = Math.Min(127, remaining);
      stream.WriteByte((byte)(128 | count));
      stream.WriteByte(0);
      remaining -= count;
    }
    var data = stream.ToArray();
    var file = MagicDrawFile.FromSpan(data);
    Assert.That(file.RawData[..5], Is.EqualTo(new byte[] { 0x80, 1, 255, 255, 255 }));
    var raw = MagicDrawFile.ToRawImage(file);
    Assert.That((raw.Width, raw.Height), Is.EqualTo((640, 480)));
    Assert.That(raw.PixelData[0], Is.EqualTo(1));
    Assert.That(raw.PixelData[1], Is.Zero);
    Assert.That(raw.PixelData[640], Is.EqualTo(1));
    Assert.That(MagicDrawFile.ReadImageInfo(data)!.Value.BitsPerPixel, Is.EqualTo(1));
    // No signature: content detection must not claim it.
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.MagicDraw));
    Assert.Throws<InvalidDataException>(() => MagicDrawFile.FromSpan(data[..^1]));
    Assert.Throws<InvalidDataException>(() => MagicDrawFile.FromSpan([255, 0]));
    Assert.Throws<InvalidDataException>(() => MagicDrawFile.FromSpan([3, 1, 2]));
    // Real files carry bytes after the last packet; RECOIL ignores them and so must we.
    Assert.That(MagicDrawFile.FromSpan([..data, 129, 0, 7]).RawData, Is.EqualTo(file.RawData));
  }

  [Test]
  [Category("Unit")]
  public void PacketPastTheEndOfTheScreenIsCutShort() {
    using var stream = new MemoryStream();
    for (var remaining = 19200 - 10; remaining > 0;) {
      var count = Math.Min(127, remaining);
      stream.WriteByte((byte)(128 | count));
      stream.WriteByte(0);
      remaining -= count;
    }
    stream.Write(new byte[] { 128 | 100, 0xAA });
    var file = MagicDrawFile.FromSpan(stream.ToArray());
    Assert.That(file.RawData[^10..], Is.All.EqualTo(0xAA));
    Assert.That(file.RawData[^11], Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void WriterRoundTripsMixedRunsAndLiterals() {
    var raw = new byte[19200];
    for (var i = 0; i < raw.Length; ++i)
      raw[i] = i % 512 < 256 ? (byte)42 : (byte)i;
    var file = new MagicDrawFile { RawData = raw };
    Assert.That(MagicDrawFile.FromSpan(MagicDrawFile.ToBytes(file)).RawData, Is.EqualTo(raw));
    var raster = MagicDrawFile.ToRawImage(file);
    Assert.That(MagicDrawFile.FromRawImage(raster).RawData, Is.EqualTo(raw));
  }

  [Test]
  [Category("Unit")]
  public void RefusesRenamedForeignImages() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".shr");
      try {
        Assert.That(FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, format, new FileInfo(path)), Is.True);
        Assert.Throws<InvalidDataException>(() => MagicDrawFile.FromSpan(File.ReadAllBytes(path)));
      } finally { File.Delete(path); }
    }
  }
}
