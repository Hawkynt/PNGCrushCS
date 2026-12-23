using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Lepton.Tests;

[TestFixture]
public sealed class LeptonTests {

  // lepton_jpeg_rust branch.rs: test_branch_update_false / test_branch_update_true.
  [TestCase((ushort)0x0101, false, (ushort)0x0201)]
  [TestCase((ushort)0x80FF, false, (ushort)0x81FF)]
  [TestCase((ushort)0xFF01, false, (ushort)0xFF01)]
  [TestCase((ushort)0xFF02, false, (ushort)0x8101)]
  [TestCase((ushort)0xFFFF, false, (ushort)0x8180)]
  [TestCase((ushort)0x0101, true, (ushort)0x0102)]
  [TestCase((ushort)0xFF80, true, (ushort)0xFF81)]
  [TestCase((ushort)0x01FF, true, (ushort)0x01FF)]
  [TestCase((ushort)0x02FF, true, (ushort)0x0181)]
  [TestCase((ushort)0xFFFF, true, (ushort)0x8081)]
  [Category("Unit")]
  public void Branch_Update_MatchesReference(ushort before, bool bit, ushort after) {
    var branch = new LeptonBranch { Counts = before };
    branch.Record(bit);
    Assert.That(branch.Counts, Is.EqualTo(after));
  }

  [Test]
  [Category("Unit")]
  public void Branch_Fresh_IsEven() => Assert.That(LeptonBranch.Fresh.Probability, Is.EqualTo(128));

  [Test]
  [Category("Unit")]
  public void BoolCoder_RoundTrips() {
    var random = new Random(564);
    var bits = new bool[20000];
    var contexts = new int[bits.Length];
    for (var i = 0; i < bits.Length; ++i) {
      contexts[i] = random.Next(4);
      bits[i] = random.Next(10) < contexts[i] * 3;
    }

    var encoder = new LeptonBoolEncoder();
    var write = LeptonBranch.NewArray(4);
    for (var i = 0; i < bits.Length; ++i)
      encoder.Put(bits[i], ref write[contexts[i]]);
    var data = encoder.Finish();

    var decoder = new LeptonBoolDecoder(data);
    var read = LeptonBranch.NewArray(4);
    for (var i = 0; i < bits.Length; ++i)
      Assert.That(decoder.Get(ref read[contexts[i]]), Is.EqualTo(bits[i]), $"bit {i}");
  }

  [Test]
  [Category("Unit")]
  public void FixedHeader_Parses() {
    var header = LeptonCodec.ReadFixedHeader(LeptonSamples.ColorswapLep);
    Assert.Multiple(() => {
      Assert.That(header.Progressive, Is.False);
      Assert.That(header.Streams, Is.EqualTo(1));
      Assert.That(header.JpegFileSize, Is.EqualTo((uint)LeptonSamples.ColorswapJpg.Length));
      Assert.That(header.HasFlags, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void Tiny_RestoresOriginalJpeg() {
    var jpeg = LeptonReader.ToJpegBytes(LeptonSamples.TinyLep);
    Assert.That(jpeg, Is.EqualTo(LeptonSamples.TinyJpg));
  }

  [Test]
  [Category("Unit")]
  public void Colorswap_RestoresOriginalJpeg() {
    var jpeg = LeptonReader.ToJpegBytes(LeptonSamples.ColorswapLep);
    Assert.That(jpeg, Is.EqualTo(LeptonSamples.ColorswapJpg));
  }

  [Test]
  [Category("Unit")]
  public void Reader_DecodesPicture() {
    var file = LeptonReader.FromBytes(LeptonSamples.TinyLep);
    var image = LeptonFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.JpegBytes, Is.EqualTo(LeptonSamples.TinyJpg));
      Assert.That(file.IsProgressive, Is.False);
      Assert.That(image.Width, Is.EqualTo(file.Width));
      Assert.That(image.Height, Is.EqualTo(file.Height));
      Assert.That(file.Width, Is.GreaterThan(0));
    });
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_ReadsFrameWithoutDecoding() {
    var file = LeptonReader.FromBytes(LeptonSamples.TinyLep);
    var info = LeptonFile.ReadImageInfo(LeptonSamples.TinyLep);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((file.Width, file.Height)));
  }

  [TestCase("tiny")]
  [TestCase("colorswap")]
  [Category("Unit")]
  public void Writer_CompressesSampleJpeg_AndRestoresIt(string name) {
    var jpeg = name == "tiny" ? LeptonSamples.TinyJpg : LeptonSamples.ColorswapJpg;
    var lep = LeptonWriter.FromJpegBytes(jpeg);
    Assert.Multiple(() => {
      Assert.That(LeptonCodec.HasSignature(lep), Is.True);
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(lep.AsSpan(lep.Length - 4)), Is.EqualTo((uint)lep.Length));
      Assert.That(LeptonReader.ToJpegBytes(lep), Is.EqualTo(jpeg));
    });
  }

  // SHA-256 of everything after the zlib header (CMP, packets) in the file lepton_jpeg_util 0.5.9
  // (commit ce95840) writes with --threads 1. Only the zlib bytes and the encoder version differ.
  [TestCase("tiny", "803c3ff0db39804691b3bbfeef8679ff7c2c261e50220243d00f36c0e8d14c53")]
  [TestCase("colorswap", "8de9ec8073d13f7bb91f24ea8e5bf2ffadf6882d70351c4c1064c0e96262784a")]
  [Category("Unit")]
  public void Writer_CodedStream_MatchesLeptonJpegUtil(string name, string sha256) {
    var lep = LeptonWriter.FromJpegBytes(name == "tiny" ? LeptonSamples.TinyJpg : LeptonSamples.ColorswapJpg);
    var headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(lep.AsSpan(24));
    var coded = lep.AsSpan(LeptonCodec.FixedHeaderSize + headerSize, lep.Length - LeptonCodec.FixedHeaderSize - headerSize - 4);
    Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(coded)), Is.EqualTo(sha256));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromPixels() {
    const int width = 37, height = 21;
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = (y * width + x) * 3;
        pixels[i] = (byte)(x * 7);
        pixels[i + 1] = (byte)(y * 12);
        pixels[i + 2] = (byte)((x ^ y) * 5);
      }

    var raw = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    var file = LeptonFile.FromRawImage(raw);
    var lep = LeptonWriter.ToBytes(file);
    var back = LeptonReader.FromBytes(lep);
    Assert.Multiple(() => {
      Assert.That(back.JpegBytes, Is.EqualTo(file.JpegBytes));
      Assert.That((back.Width, back.Height), Is.EqualTo((width, height)));
      Assert.That(LeptonFile.ToRawImage(back).PixelData, Is.EqualTo(LeptonFile.ToRawImage(file).PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void Signature_AcceptsOnlyLeptonTypes() {
    Assert.Multiple(() => {
      Assert.That(LeptonCodec.HasSignature([0xCF, 0x84, 0x01, (byte)'Z']), Is.True);
      Assert.That(LeptonCodec.HasSignature([0xCF, 0x84, 0x01, (byte)'X']), Is.True);
      Assert.That(LeptonCodec.HasSignature([0xCF, 0x84, 0x01, (byte)'Y']), Is.False);
      Assert.That(LeptonCodec.HasSignature([0xFF, 0xD8, 0xFF, 0xE0]), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var lep = LeptonSamples.TinyLep;
    foreach (var length in new[] { 0, 3, 27, 28, 60, lep.Length / 2, lep.Length - 5, lep.Length - 1 })
      Assert.That(() => LeptonReader.FromBytes(lep[..length]), Throws.InstanceOf<InvalidDataException>(), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void Foreign_IsRefused() {
    Assert.That(() => LeptonReader.FromBytes(LeptonSamples.TinyJpg), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => LeptonReader.FromBytes(new byte[64]), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void UnknownVersion_IsRefusedByName() {
    var lep = (byte[])LeptonSamples.TinyLep.Clone();
    lep[2] = 2;
    Assert.That(() => LeptonReader.FromBytes(lep), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("version"));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdJpegSize_IsRefusedBeforeAllocating() {
    var lep = (byte[])LeptonSamples.TinyLep.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(lep.AsSpan(20), 0xFFFFFFF0);
    Assert.That(() => LeptonReader.FromBytes(lep), Throws.InstanceOf<NotSupportedException>());
  }

  [Test]
  [Category("Unit")]
  public void AbsurdHeaderSize_IsRefused() {
    var lep = (byte[])LeptonSamples.TinyLep.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(lep.AsSpan(24), 0x7FFFFFFF);
    Assert.That(() => LeptonReader.FromBytes(lep), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void WrongTrailerSize_IsRefused() {
    var lep = (byte[])LeptonSamples.TinyLep.Clone();
    lep[^1] ^= 0x40;
    Assert.That(() => LeptonReader.FromBytes(lep), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void BitFlips_FailCleanly() {
    var source = LeptonSamples.ColorswapLep;
    for (var i = 0; i < source.Length * 8; ++i) {
      var lep = (byte[])source.Clone();
      lep[i >> 3] ^= (byte)(1 << (i & 7));
      try {
        LeptonReader.ToJpegBytes(lep);
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void Writer_RefusesEmptyFile()
    => Assert.That(() => LeptonWriter.ToBytes(default), Throws.ArgumentException);
}
