using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Zstd;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Ktx.Tests;

/// <summary>The managed Zstandard codec KTX2's scheme 2 rests on, against itself and against the zstd CLI.</summary>
[TestFixture]
public sealed class ZstdCodecTests {

  private static byte[] _Data(int length, int seed) {
    var random = new Random(seed);
    var data = new byte[length];
    for (var i = 0; i < length; ++i)
      data[i] = i % 97 < 40 ? (byte)(i / 13) : (byte)random.Next(256);
    return data;
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(1000)]
  [TestCase(300_000)]
  [Category("Unit")]
  public void RoundTrip(int length) {
    var data = _Data(length, length);
    Assert.That(ZstdCodec.Decompress(ZstdCodec.Compress(data), data.Length), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void WrongExpectedLength_IsRefused() {
    var packed = ZstdCodec.Compress(_Data(5000, 1));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => ZstdCodec.Decompress(packed, 4999));
      Assert.Throws<InvalidDataException>(() => ZstdCodec.Decompress(packed, 5001));
    });
  }

  [Test]
  [Category("Unit")]
  public void Garbage_IsRefused() {
    var packed = ZstdCodec.Compress(_Data(5000, 2));
    packed[0] ^= 0xFF;
    Assert.Throws<InvalidDataException>(() => ZstdCodec.Decompress(packed, 5000));
    Assert.Throws<InvalidDataException>(() => ZstdCodec.Decompress(packed.AsSpan(0, 3), 5000));
  }

  private static byte[] _Zstd(string arguments, byte[] input) {
    var directory = Path.Combine(Path.GetTempPath(), "zstd-oracle-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var inPath = Path.Combine(directory, "in");
      var outPath = Path.Combine(directory, "out");
      File.WriteAllBytes(inPath, input);
      using var process = ExternalTool.StartOrIgnore("zstd", $"{arguments} -q -f \"{inPath}\" -o \"{outPath}\"");
      var log = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, log);
      return File.ReadAllBytes(outPath);
    } finally {
      Directory.Delete(directory, recursive: true);
    }
  }

  [TestCase(1)]
  [TestCase(19)]
  [Category("Integration")]
  public void DecodesWhatTheZstdCliWrote(int level) {
    var data = _Data(200_000, level);
    Assert.That(ZstdCodec.Decompress(_Zstd($"-{level}", data), data.Length), Is.EqualTo(data));
  }

  [Test]
  [Category("Integration")]
  public void TheZstdCliDecodesWhatThisWrote() {
    var data = _Data(200_000, 7);
    Assert.That(_Zstd("-d", ZstdCodec.Compress(data)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void CompressionActuallyCompresses() {
    var data = Enumerable.Repeat((byte)42, 100_000).ToArray();
    Assert.That(ZstdCodec.Compress(data).Length, Is.LessThan(1000));
  }
}
