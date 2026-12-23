using System;
using Hawkynt.FileFormats.Images.Tests;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace FileFormat.Codecs.Lzma.Tests;

[TestFixture]
public sealed class XzCodecTests {

  private static byte[] _Sample(int length, int seed) {
    // Text-like data with repeats near and far, and a stretch of noise.
    var random = new Random(seed);
    var words = Enumerable.Range(0, 40).Select(_ => new string(Enumerable.Range(0, random.Next(2, 9)).Select(_ => (char)random.Next('a', 'z' + 1)).ToArray())).ToArray();
    var data = new byte[length];
    var at = 0;
    while (at < length) {
      if (random.Next(20) == 0) {
        var noise = Math.Min(random.Next(1, 300), length - at);
        random.NextBytes(data.AsSpan(at, noise));
        at += noise;
        continue;
      }

      foreach (var c in words[random.Next(words.Length)] + " ") {
        if (at >= length)
          break;
        data[at++] = (byte)c;
      }
    }

    return data;
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(100)]
  [TestCase(32768)]
  [TestCase(32769)]
  [TestCase(200_000)]
  [Category("Unit")]
  public void RoundTrips(int length) {
    var data = _Sample(length, length);
    Assert.That(XzCodec.Decompress(XzCodec.Compress(data), data.Length), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void IncompressibleDataIsStored() {
    var data = new byte[70_000];
    new Random(5).NextBytes(data);
    var packed = XzCodec.Compress(data);

    Assert.That(packed.Length, Is.LessThan(data.Length + 200));
    Assert.That(XzCodec.Decompress(packed, data.Length), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void CompressesRepetitiveData() {
    var data = new byte[100_000];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i % 7 * 31);
    Assert.That(XzCodec.Compress(data).Length, Is.LessThan(2_000));
  }

  [Test]
  [Category("Unit")]
  public void ADamagedStreamIsRefused() {
    var data = _Sample(5000, 3);
    var packed = XzCodec.Compress(data);
    for (var i = 12; i < packed.Length; i += 7) {
      var copy = (byte[])packed.Clone();
      copy[i] ^= 0x41;
      try {
        XzCodec.Decompress(copy, data.Length);
      } catch (InvalidDataException) {
      }
    }

    Assert.That(() => XzCodec.Decompress(packed.AsSpan(0, packed.Length / 2), data.Length), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => XzCodec.Decompress(data.AsSpan(0, 64), data.Length), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AStatedLengthBeyondTheDataIsRefused() {
    var data = _Sample(1000, 4);
    Assert.That(() => XzCodec.Decompress(XzCodec.Compress(data), 2000), Throws.InstanceOf<InvalidDataException>());
  }

  [TestCase("--format=xz --check=none -0")]
  [TestCase("--format=xz --check=crc32 -6")]
  [TestCase("--format=xz --check=crc64 -9e")]
  [TestCase("--format=xz --check=sha256 --lzma2=preset=6,lc=0,lp=2,pb=0")]
  [TestCase("--format=xz --check=none --filters=delta:dist=3--lzma2")]
  [TestCase("--format=xz --block-size=40000")]
  [Category("Integration")]
  public void ReadsWhatXzWrites(string arguments) {
    var data = _Sample(150_000, 7);
    var packed = _XzWithInput(data, arguments);
    Assert.That(XzCodec.Decompress(packed, data.Length), Is.EqualTo(data));
  }

  [Test]
  [Category("Integration")]
  public void XzReadsWhatThisWrites() {
    var data = _Sample(150_000, 8);
    Assert.That(_XzWithInput(XzCodec.Compress(data), "--decompress"), Is.EqualTo(data));
  }

  [Test]
  [Category("Integration")]
  public void ABcjFilterIsRefusedByName() {
    var packed = _XzWithInput(_Sample(1000, 9), "--format=xz --filters=x86--lzma2");
    Assert.That(() => XzCodec.Decompress(packed, 1000), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("filter"));
  }

  private static byte[] _XzWithInput(byte[] data, string arguments) {
    var start = new ProcessStartInfo("xz", arguments + " -c") {
      RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    Process? process;
    try {
      process = Process.Start(start);
    } catch (System.ComponentModel.Win32Exception) {
      process = null;
    }

    if (process == null) {
      Assert.Ignore("no xz on this machine to ask");
      return [];
    }

    using (process) {
      using var output = new MemoryStream();
      var reader = process.StandardOutput.BaseStream.CopyToAsync(output);
      process.StandardInput.BaseStream.Write(data);
      process.StandardInput.Close();
      reader.Wait();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.EqualTo(0), process.StandardError.ReadToEnd());
      return output.ToArray();
    }
  }
}
