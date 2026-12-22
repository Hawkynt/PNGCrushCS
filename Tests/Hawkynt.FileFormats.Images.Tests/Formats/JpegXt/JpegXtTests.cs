using System;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.JpegXt.Tests;

[TestFixture]
public sealed class JpegXtTests {

  private const int _Width = 37;
  private const int _Height = 23;

  /// <summary>SHA-256 over the decoded samples as little-endian 16-bit words, as the reference tool decodes the same files.</summary>
  private static string _Hash(ushort[] samples) {
    var bytes = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i) {
      bytes[i * 2] = (byte)samples[i];
      bytes[i * 2 + 1] = (byte)(samples[i] >> 8);
    }

    return Convert.ToHexStringLower(SHA256.HashData(bytes));
  }

  private static byte[] _Fixture(string name)
    => (byte[])typeof(JpegXtFixtures).GetProperty(name)!.GetValue(null)!;

  [TestCase("ProfileC", 16, true, JpegXtProfile.HdrProfileC, "a8ea1fd2881db948e6e36d9a938f9c7a03a1b977b29305cd2d349ec0261cbf36")]
  [TestCase("ProfileCResidualHidden", 16, true, JpegXtProfile.HdrProfileC, "d99132f5cb99f59e633f7f31e557fb42c812d89178382ab92aff1a81a3b7fe5b")]
  [TestCase("ProfileCProgressive", 16, true, JpegXtProfile.HdrProfileC, "a8ea1fd2881db948e6e36d9a938f9c7a03a1b977b29305cd2d349ec0261cbf36")]
  [TestCase("IntermediateRange12", 12, false, JpegXtProfile.IntermediateRange, "b6652be25a16942e7f84f5437714267c131ddf8e6771769418c1fe9c969c634c")]
  [TestCase("IntermediateRange8", 12, false, JpegXtProfile.IntermediateRange, "938d3cc7fd76976b5b48bee5a6b5689908102bf939ffc2a28761314c64b12468")]
  [TestCase("Lossless16", 16, false, JpegXtProfile.Lossless, "522026afff0f7ea7b523bf2c755b19e59a14ad7c4cb3848d16cc8b1e1e5943fe")]
  [TestCase("Lossless16Identity", 16, false, JpegXtProfile.Lossless, "522026afff0f7ea7b523bf2c755b19e59a14ad7c4cb3848d16cc8b1e1e5943fe")]
  [TestCase("Lossless8", 8, false, JpegXtProfile.Lossless, "25ccae35da5aaea66003ad259ea4a2e82f167077b8a471c212b422c2bfc502bc")]
  [TestCase("LosslessFloat", 16, true, JpegXtProfile.Lossless, "2e511e8e9c3080d00660bdb1ef66e98dcb07be3c25c2e710b5a9076c60fd4e14")]
  [TestCase("NearLossless16", 16, false, JpegXtProfile.Lossless, "75be625e433d7645041ce65e9d646f555fed49961fab854b1bd99766ae41cb56")]
  [TestCase("NearLossless16Noise", 16, false, JpegXtProfile.Lossless, "5fbef4d7dfeef22ac2d741c04ba6d02fa223f68930a5d56bfba284bbb5350313")]
  [TestCase("HiddenBits", 12, false, JpegXtProfile.IntermediateRange, "91ce8f7efecf2d83e299b6ea9ec79a7a2210bff82abcb3fa3ff8b0427d8aa1d4")]
  [TestCase("Alpha", 8, false, JpegXtProfile.IntermediateRange, "20a2dda180983ac1a27691e77b84b22386f629d67aa4df60a0ddd7bd820c54ad")]
  public void Decode_ReferenceFile_MatchesReferenceDecoder(string fixture, int bits, bool half, JpegXtProfile profile, string expected) {
    var file = JpegXtReader.FromBytes(_Fixture(fixture));

    Assert.That(file.Width, Is.EqualTo(_Width));
    Assert.That(file.Height, Is.EqualTo(_Height));
    Assert.That(file.Channels, Is.EqualTo(3));
    Assert.That(file.Bits, Is.EqualTo(bits));
    Assert.That(file.IsHalfFloat, Is.EqualTo(half));
    Assert.That(file.Profile, Is.EqualTo(profile));
    Assert.That(file.ExtensionDiscarded, Is.False);
    Assert.That(_Hash(file.Samples), Is.EqualTo(expected));
  }

  [Test]
  public void Decode_Alpha_MatchesReferenceAlphaOutput() {
    var file = JpegXtReader.FromBytes(JpegXtFixtures.Alpha);

    Assert.That(file.Alpha, Is.Not.Null);
    Assert.That(file.AlphaBits, Is.EqualTo(8));
    Assert.That(file.AlphaMode, Is.EqualTo(1));
    Assert.That(_Hash(file.Alpha!), Is.EqualTo("385430430357844ef17c4b891578b6cba470fd58f5451ec7a4999c997d584664"));

    var raw = JpegXtFile.ToRawImage(file);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgba32));
  }

  [Test]
  public void Decode_Lossless16_IsTheSyntheticInput() {
    // The input the reference tool coded: (x*1777+y*311, x*x*13+y*7, y*2711) mod 65536.
    var file = JpegXtReader.FromBytes(JpegXtFixtures.Lossless16);
    for (var y = 0; y < _Height; ++y)
      for (var x = 0; x < _Width; ++x) {
        var at = (y * _Width + x) * 3;
        Assert.That(file.Samples[at], Is.EqualTo((ushort)(x * 1777 + y * 311)));
        Assert.That(file.Samples[at + 1], Is.EqualTo((ushort)(x * x * 13 + y * 7)));
        Assert.That(file.Samples[at + 2], Is.EqualTo((ushort)(y * 2711)));
      }
  }

  [Test]
  public void ToRawImage_HalfFloat_IsRgbF16() {
    var raw = JpegXtFile.ToRawImage(JpegXtReader.FromBytes(JpegXtFixtures.ProfileC));
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.RgbF16));
    Assert.That(raw.PixelData.Length, Is.EqualTo(_Width * _Height * 6));
  }

  [Test]
  public void ToRawImage_TwelveBits_IsRgb48BitReplicated() {
    var file = JpegXtReader.FromBytes(JpegXtFixtures.IntermediateRange12);
    var raw = JpegXtFile.ToRawImage(file);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgb48));
    var v = file.Samples[0];
    var wide = (raw.PixelData[0] << 8) | raw.PixelData[1];
    Assert.That(wide, Is.EqualTo((v << 4) | (v >> 8)));
  }

  [Test]
  public void Detect_XtFile_IsJpegXt() {
    Assert.That(FormatRegistry.DetectFromBytes(JpegXtFixtures.ProfileC), Is.EqualTo(ImageFormat.JpegXt));
    // Exif and JFIF segments come first here.
    Assert.That(FormatRegistry.DetectFromBytes(JpegXtFixtures.ProfileCProgressive), Is.EqualTo(ImageFormat.JpegXt));
  }

  private static byte[] _PlainJpeg() {
    var rgb = new byte[_Width * _Height * 3];
    for (var i = 0; i < rgb.Length; ++i)
      rgb[i] = (byte)(i * 7);
    return FileFormat.Jpeg.JpegWriter.LossyEncode(rgb, _Width, _Height, 90, FileFormat.Jpeg.JpegMode.Baseline,
      FileFormat.Jpeg.JpegSubsampling.Chroma420, optimizeHuffman: false, isGrayscale: false);
  }

  [Test]
  public void Detect_PlainJpeg_StaysJpeg() {
    var plain = _PlainJpeg();
    Assert.That(FormatRegistry.DetectFromBytes(plain), Is.EqualTo(ImageFormat.Jpeg));
    Assert.Throws<InvalidDataException>(() => JpegXtReader.FromBytes(plain));
  }

  [Test]
  public void Decode_FileTypeBoxOnly_IsTheLegacyPicture() {
    // The reference tool marks even a plain JPEG with an ftyp box; that is a JPEG XT file whose
    // reconstruction is the legacy picture.
    var file = JpegXtReader.FromBytes(JpegXtFixtures.Plain);
    Assert.That(file.Bits, Is.EqualTo(8));
    Assert.That(file.Profile, Is.EqualTo(JpegXtProfile.Legacy));
    Assert.That(_Hash(file.Samples), Is.EqualTo("12e80fc4df628588f399140b037c4cc46dcc071447ced7ce88d9748fb42e4903"));
  }

  [Test]
  public void Detect_LegacyJpegHdrSegment_StaysJpeg() {
    // A JPEG with a Ward/Simmons JPEG-HDR APP11 segment, which is not an XT box.
    var plain = _PlainJpeg();
    byte[] segment = [0xFF, 0xEB, 0x00, 0x10, .. "HDR_RI ver=11\n"u8];
    byte[] data = [.. plain.AsSpan(0, 2), .. segment, .. plain.AsSpan(2)];
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Jpeg));
  }

  [Test]
  public void Detect_Header64Bytes_IsEnough() {
    var data = JpegXtWriter.ToBytes(_Synthetic16());
    Assert.That(FormatRegistry.DetectFromBytes(data.AsSpan(0, 64)), Is.EqualTo(ImageFormat.JpegXt));
  }

  [Test]
  public void ReadImageInfo_ReportsFrameSize() {
    var info = JpegXtReader.ReadImageInfo(JpegXtFixtures.ProfileC);
    Assert.That(info, Is.Not.Null);
    Assert.That(info!.Value.Width, Is.EqualTo(_Width));
    Assert.That(info.Value.Height, Is.EqualTo(_Height));
  }

  [TestCase("Subsampled")]
  [TestCase("Lifting")]
  public void Decode_UnsupportedCoding_IsRefusedByName(string fixture)
    => Assert.Throws<NotSupportedException>(() => JpegXtReader.FromBytes(_Fixture(fixture)));

  [Test]
  public void Decode_ProfileABrand_IsRefusedByName() {
    var data = JpegXtWriter.ToBytes(_Synthetic16());
    var at = data.AsSpan().IndexOf("lsfp"u8);
    "xrdd"u8.CopyTo(data.AsSpan(at));
    var e = Assert.Throws<NotSupportedException>(() => JpegXtReader.FromBytes(data));
    Assert.That(e!.Message, Does.Contain("HdrProfileA"));
  }

  [Test]
  public void Decode_ChecksumMismatch_KeepsOnlyLegacyPicture() {
    var data = JpegXtWriter.ToBytes(_Synthetic16());
    var at = data.AsSpan().IndexOf("LCHK"u8);
    data[at + 4] ^= 0xFF;
    data[at + 5] ^= 0xFF;
    data[at + 6] ^= 0xFF;
    data[at + 7] ^= 0xFF;
    var file = JpegXtReader.FromBytes(data);
    Assert.That(file.ExtensionDiscarded, Is.True);
    Assert.That(file.Bits, Is.EqualTo(8));
  }

  [Test]
  public void Decode_Truncated_Throws() {
    var data = JpegXtFixtures.Lossless16;
    foreach (var length in new[] { 3, 30, 200, data.Length / 2, data.Length - 2 })
      Assert.That(() => JpegXtReader.FromBytes(data.AsSpan(0, length).ToArray()), Throws.InstanceOf<Exception>().And.Not.InstanceOf<OutOfMemoryException>(), $"length {length}");
  }

  [Test]
  public void Decode_AbsurdSize_IsRefusedBeforeAllocating() {
    var data = JpegXtWriter.ToBytes(_Synthetic16());
    var sof = data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xC0]);
    data[sof + 5] = 0xFF;
    data[sof + 6] = 0xFF;
    data[sof + 7] = 0xFF;
    data[sof + 8] = 0xFF;
    Assert.Throws<InvalidDataException>(() => JpegXtReader.FromBytes(data));
  }

  [Test]
  public void Decode_BoxLengthBeyondFile_IsRefused() {
    var data = JpegXtWriter.ToBytes(_Synthetic16());
    var at = data.AsSpan().IndexOf("RESI"u8);
    data[at - 4] = 0x7F; // LBox
    Assert.Throws<InvalidDataException>(() => JpegXtReader.FromBytes(data));
  }

  private static JpegXtFile _Synthetic16(int channels = 3) {
    var samples = new ushort[_Width * _Height * channels];
    for (var y = 0; y < _Height; ++y)
      for (var x = 0; x < _Width; ++x)
        for (var c = 0; c < channels; ++c)
          samples[(y * _Width + x) * channels + c] = (ushort)((x * 1777 + y * 311 + c * 9001) * (c + 1));
    return new() { Width = _Width, Height = _Height, Channels = channels, Bits = 16, Samples = samples };
  }

  [TestCase(1)]
  [TestCase(3)]
  public void RoundTrip_Sixteen_IsExact(int channels) {
    var original = _Synthetic16(channels);
    var back = JpegXtReader.FromBytes(JpegXtWriter.ToBytes(original));
    Assert.That(back.Bits, Is.EqualTo(16));
    Assert.That(back.Channels, Is.EqualTo(channels));
    Assert.That(back.Profile, Is.EqualTo(JpegXtProfile.Lossless));
    Assert.That(back.Samples, Is.EqualTo(original.Samples));
  }

  [Test]
  public void RoundTrip_Eight_IsExact() {
    var samples = new ushort[_Width * _Height * 3];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = (ushort)((i * 37) & 0xFF);
    var original = new JpegXtFile { Width = _Width, Height = _Height, Bits = 8, Samples = samples };
    var back = JpegXtReader.FromBytes(JpegXtWriter.ToBytes(original));
    Assert.That(back.Bits, Is.EqualTo(8));
    Assert.That(back.Samples, Is.EqualTo(samples));
  }

  [Test]
  public void RoundTrip_HalfFloat_IsExact() {
    var samples = new ushort[_Width * _Height * 3];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = BitConverter.HalfToUInt16Bits((Half)(Math.Exp((i % 101) / 10.0 - 5) * (i % 7 == 0 ? -1 : 1)));
    samples[0] = 0x7C00; // +infinity
    samples[1] = 0x8000; // -0
    var original = new JpegXtFile { Width = _Width, Height = _Height, Bits = 16, IsHalfFloat = true, Samples = samples };
    var back = JpegXtReader.FromBytes(JpegXtWriter.ToBytes(original));
    Assert.That(back.IsHalfFloat, Is.True);
    Assert.That(back.Samples, Is.EqualTo(samples));
  }

  [Test]
  public void RoundTrip_Alpha_IsExact() {
    var original = _Synthetic16();
    var alpha = new ushort[_Width * _Height];
    for (var i = 0; i < alpha.Length; ++i)
      alpha[i] = (ushort)(i * 263);
    var file = new JpegXtFile {
      Width = _Width, Height = _Height, Bits = 16, Samples = original.Samples, Alpha = alpha, AlphaBits = 16, AlphaMode = 1,
    };
    var back = JpegXtReader.FromBytes(JpegXtWriter.ToBytes(file));
    Assert.That(back.Samples, Is.EqualTo(original.Samples));
    Assert.That(back.Alpha, Is.EqualTo(alpha));
    Assert.That(back.AlphaMode, Is.EqualTo(1));
  }

  [Test]
  public void RoundTrip_RawImage_Rgb48() {
    var data = new byte[_Width * _Height * 6];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i * 131 + (i >> 7));
    var raw = new RawImage { Width = _Width, Height = _Height, Format = PixelFormat.Rgb48, PixelData = data };
    var back = JpegXtFile.ToRawImage(JpegXtReader.FromBytes(JpegXtWriter.ToBytes(JpegXtFile.FromRawImage(raw))));
    Assert.That(back.Format, Is.EqualTo(PixelFormat.Rgb48));
    Assert.That(back.PixelData, Is.EqualTo(data));
  }

  [Test]
  public void Written_LegacyLayer_IsReadableAsPlainJpeg() {
    var data = JpegXtWriter.ToBytes(_Synthetic16());
    var legacy = FileFormat.Jpeg.JpegReader.FromBytes(data);
    Assert.That(legacy.Width, Is.EqualTo(_Width));
    Assert.That(legacy.Height, Is.EqualTo(_Height));
  }
}
