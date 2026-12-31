using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileFormat.Avif.Codec;

namespace FileFormat.Avif.Tests;

/// <summary>AV1 streams with inter prediction, decoded sample for sample.</summary>
/// <remarks>
/// <c>Fixtures/av1/make.sh</c> encodes the streams with libaom and SVT-AV1 and lists the MD5 of their
/// samples only where aomdec and dav1d agree. Set <c>AV1_VECTORS</c> to a directory of <c>.ivf</c> files,
/// each beside a <c>.md5</c> of the same name, to compare the AV1 test vectors as well.
/// </remarks>
[TestFixture]
public sealed class Av1StreamTests {

  private static string _Folder => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Avif", "av1");

  private static byte[] _Stream(string name) => File.ReadAllBytes(Path.Combine(_Folder, name + ".obu"));

  [TestCase("inter", TestName = "Compound, warped, global and overlapped motion")]
  [TestCase("svt", TestName = "Ten bits with film grain and overlays from SVT-AV1")]
  [TestCase("grain10", TestName = "Ten bits with film grain in both chroma planes")]
  [TestCase("high422", TestName = "Twelve bits 4:2:2")]
  [TestCase("screen444", TestName = "Screen content 4:4:4 with palettes")]
  [TestCase("superres", TestName = "Super-resolution")]
  [TestCase("resized", TestName = "Scaled references")]
  [TestCase("mono", TestName = "Monochrome")]
  [TestCase("lossless", TestName = "Lossless")]
  [TestCase("qmatrix", TestName = "Quantiser matrices, segments and error resilience")]
  [TestCase("realtime", TestName = "Real-time coding with cyclic refresh")]
  [Category("Conformance")]
  public void AStream_DecodesLikeTheReferenceDecoders(string name) {
    var expected = File.ReadLines(Path.Combine(_Folder, "expected.txt")).Select(l => l.Split(' ')).Single(l => l[0] == name);
    var stream = _Stream(name);

    var pictures = new Av1Decoder().Decode(stream, 0, stream.Length);

    Assert.That(pictures, Has.Count.EqualTo(int.Parse(expected[1])));
    Assert.That(_Md5(pictures), Is.EqualTo(expected[2]));
  }

  [Test]
  [Category("Conformance")]
  public void TemporalUnitsPassedOneByOne_GiveTheSamePictures() {
    var stream = _Stream("inter");
    var starts = _TemporalUnits(stream);
    var decoder = new Av1Decoder();
    var pictures = new List<Av1DecodeResult>();
    for (var i = 0; i < starts.Count; ++i)
      pictures.AddRange(decoder.Decode(stream, starts[i], (i + 1 < starts.Count ? starts[i + 1] : stream.Length) - starts[i]));

    Assert.That(_Md5(pictures), Is.EqualTo(_Md5(new Av1Decoder().Decode(stream, 0, stream.Length))));
  }

  [Test]
  [Category("Unit")]
  public void AStreamThatStartsBehindItsKeyFrame_IsRefused() {
    var stream = _Stream("inter");
    var starts = _TemporalUnits(stream);
    var sequenceHeader = Av1ObuParser.ParseObus(stream, 0, stream.Length).First(o => o.Type == Av1ObuType.SequenceHeader);
    var decoder = new Av1Decoder();
    var header = sequenceHeader.PayloadOffset - 2;
    decoder.Decode(stream, header, sequenceHeader.PayloadSize + 2);

    Assert.That(() => decoder.Decode(stream, starts[2], starts[3] - starts[2]), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void ADamagedStream_IsRefusedOrDecodedButNeverFailsOtherwise([Values("inter", "superres", "screen444", "svt")] string name) {
    var original = _Stream(name);
    for (var seed = 0; seed < 60; ++seed) {
      var random = new Random(seed);
      var stream = original.AsSpan(0, seed % 5 == 0 ? random.Next(original.Length) : original.Length).ToArray();
      for (var i = 0; i < 3 && stream.Length > 20; ++i)
        stream[random.Next(20, stream.Length)] ^= (byte)(1 << random.Next(8));

      try {
        new Av1Decoder().Decode(stream, 0, stream.Length);
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
        // Refusing is what a decoder should do with most of these.
      }
    }
  }

  /// <summary>As a signed number the size of the second OBU would lead back to the first, for ever.</summary>
  [Test]
  [Category("Unit")]
  [CancelAfter(10000)]
  public void AnObuSizeBeyond31Bits_IsRefused() {
    byte[] stream = [0x12, 0x00, 0x7A, 0xF8, 0xFF, 0xFF, 0xFF, 0x0F, 0x00, 0x00];
    Assert.That(() => new Av1Decoder().Decode(stream, 0, stream.Length), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void WithoutFilmGrain_TheStoredPictureComesOut() {
    var stream = _Stream("grain10");
    var with = new Av1Decoder().Decode(stream, 0, stream.Length);
    var without = new Av1Decoder { ApplyFilmGrain = false }.Decode(stream, 0, stream.Length);
    var grain = with[0].Frame.FilmGrain;

    Assert.That(grain, Is.Not.Null);
    Assert.That(_Md5(without), Is.Not.EqualTo(_Md5(with)));
    Assert.That(_Md5([without[0] with { Picture = Av1FilmGrain.Apply(without[0].Picture, without[0].Sequence, grain!) }]),
      Is.EqualTo(_Md5([with[0]])));
  }

  /// <summary>Chroma scaled by a luma function without points carries no noise, yet it is clipped.</summary>
  [Test]
  [Category("Unit")]
  public void ChromaScaledByAnEmptyLumaFunction_IsStillClipped() {
    var seq = new Av1SequenceHeader { SubsamplingX = 1, SubsamplingY = 1 };
    var picture = new Av1DecodedFrame(seq, 8, 8);
    foreach (var plane in picture.Planes) {
      Array.Fill(plane, (short)255);
      plane[0] = 0;
    }

    var none = Array.Empty<(byte, byte)>();
    var coefficients = new sbyte[1];
    var result = Av1FilmGrain.Apply(picture, seq, new(
      1234, none, true, none, none, 8, 0, coefficients, coefficients, coefficients, 6, 0, 0, 0, 0, 0, 0, 0, true, true));

    Assert.Multiple(() => {
      Assert.That(result.Planes[0].Take(2), Is.EqualTo(new short[] { 0, 255 }), "luma without points stays as it is");
      Assert.That(result.Planes[1].Take(2), Is.EqualTo(new short[] { 16, 240 }));
      Assert.That(result.Planes[2].Take(2), Is.EqualTo(new short[] { 16, 240 }));
    });
  }

  /// <summary>AV1 5.9.3: the farthest order hint counts as earlier from both sides, so distances must not
  /// be negated.</summary>
  [TestCase(2, 0, ExpectedResult = -2)]
  [TestCase(0, 2, ExpectedResult = -2)]
  [TestCase(3, 0, ExpectedResult = -1)]
  [TestCase(0, 3, ExpectedResult = 1)]
  [Category("Unit")]
  public int RelativeDistance_OfTwoBitOrderHints(int a, int b) =>
    new Av1SequenceHeader { EnableOrderHint = true, OrderHintBits = 2 }.RelativeDistance(a, b);

  [Test]
  [Category("Conformance")]
  public void TheTestVectors_DecodeExactly() {
    var folder = Environment.GetEnvironmentVariable("AV1_VECTORS");
    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
      Assert.Ignore("Set AV1_VECTORS to a directory of .ivf files with their .md5 beside them.");

    var files = Directory.GetFiles(folder!, "*.ivf").Where(f => File.Exists(Path.ChangeExtension(f, ".md5"))).ToArray();
    Assert.That(files, Is.Not.Empty);
    var wrong = files.AsParallel().Where(file => {
      var data = File.ReadAllBytes(file);
      var decoder = new Av1Decoder();
      var pictures = new List<Av1DecodeResult>();
      for (var at = 32; at + 12 <= data.Length;) {
        var size = BitConverter.ToInt32(data, at);
        pictures.AddRange(decoder.Decode(data, at + 12, size));
        at += 12 + size;
      }

      return _Md5(pictures) != File.ReadAllText(Path.ChangeExtension(file, ".md5")).Split(' ')[0].Trim();
    }).Select(Path.GetFileName).ToArray();
    Assert.That(wrong, Is.Empty);
  }

  private static List<int> _TemporalUnits(byte[] stream) {
    var starts = new List<int>();
    var at = 0;
    foreach (var obu in Av1ObuParser.ParseObus(stream, 0, stream.Length)) {
      if (obu.Type == Av1ObuType.TemporalDelimiter)
        starts.Add(at);
      at += obu.TotalSize;
    }

    return starts;
  }

  /// <summary>The MD5 of the visible samples, plane after plane, two bytes each above eight bits.</summary>
  private static string _Md5(IEnumerable<Av1DecodeResult> pictures) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    foreach (var (_, _, picture) in pictures)
      for (var plane = 0; plane < picture.NumPlanes; ++plane)
        for (var y = 0; y < picture.Heights[plane]; ++y) {
          var line = picture.Planes[plane].AsSpan(y * picture.Strides[plane], picture.Widths[plane]);
          hash.AppendData(picture.BitDepth > 8 ? MemoryMarshal.AsBytes(line) : Array.ConvertAll(line.ToArray(), s => (byte)s));
        }

    return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
  }
}
