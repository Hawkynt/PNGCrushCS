using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Cri.Tests;

[TestFixture]
public sealed class CriTests {

  [TestCase(76, RawCfaPattern.Bggr)]
  [TestCase(77, RawCfaPattern.Gbrg)]
  [TestCase(78, RawCfaPattern.Rggb)]
  [TestCase(79, RawCfaPattern.Grbg)]
  public void GivenPacked12BitOddWidth_WhenRead_ThenExactMosaicAndInfo(int model, RawCfaPattern phase) {
    // Least-significant bit first: 0x123, 0xABC and 0x456 in 36 bits.
    var bytes = _Frame(3, 1, model, [0x23, 0xC1, 0xAB, 0x56, 0x04]);
    var file = FormatIO.Read<CriFile>(bytes);
    Assert.Multiple(() => {
      Assert.That(file.SensorSamples, Is.EqualTo(new ushort[] { 0x1230, 0xABC0, 0x4560 }));
      Assert.That(file.Pattern, Is.EqualTo(phase));
      Assert.That(CriFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(3, 1, 12, phase.ToString(), "Uncompressed")));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Cri));
      Assert.That(CriFile.ToSensorRawImage(file).CfaInfo, Is.EqualTo(new RawCfaInfo(phase, 12)));
    });
  }

  [Test]
  public void GivenModel45_WhenRead_ThenNineSamplesAreUnpackedAcrossWords() {
    // All 27 meaningful bits per word set; the five padding bits in each word are clear.
    byte[] data = [0xFF, 0xFD, 0xF7, 0x1F, 0xFF, 0xFD, 0xF7, 0x1F,
                   0xFF, 0xFD, 0xF7, 0x1F, 0xFF, 0xFD, 0xF7, 0x1F];
    var file = FormatIO.Read<CriFile>(_Frame(3, 3, 45, data));
    Assert.That(file.SensorSamples, Is.All.EqualTo(0xFFF0));
    Assert.That(file.DeclaredBitDepth, Is.EqualTo(10));
  }

  [TestCase(RawCfaPattern.Bggr)]
  [TestCase(RawCfaPattern.Gbrg)]
  [TestCase(RawCfaPattern.Rggb)]
  [TestCase(RawCfaPattern.Grbg)]
  public void Given16BitCfa_WhenWrittenAndRead_ThenSamplesAndPhaseSurvive(RawCfaPattern phase) {
    var raw = new RawImage {
      Width = 3, Height = 1, Format = PixelFormat.Cfa16,
      CfaInfo = new(phase, 16), PixelData = [0x34, 0x12, 0x00, 0x80, 0xFF, 0xFF],
    };
    var bytes = FormatIO.Encode<CriFile>(raw);
    var file = FormatIO.Read<CriFile>(bytes);
    var reopened = CriFile.ToSensorRawImage(file);
    Assert.Multiple(() => {
      Assert.That(reopened.PixelData, Is.EqualTo(raw.PixelData));
      Assert.That(reopened.CfaInfo, Is.EqualTo(raw.CfaInfo));
      Assert.That(file.DeclaredBitDepth, Is.EqualTo(16));
      Assert.That(file.IsCompressed, Is.False);
      Assert.That(CriFile.ToRawImage(file).Format, Is.EqualTo(PixelFormat.Cfa16));
    });
  }

  [Test]
  public void Given16BitUncompressed_WhenRead_ThenLittleEndianWireSamplesAreRead() {
    var file = CriFile.FromSpan(_Frame(2, 1, 91, [0x34, 0x12, 0xCD, 0xAB]));
    Assert.That(file.SensorSamples, Is.EqualTo(new ushort[] { 0x1234, 0xABCD }));
    Assert.That(CriFile.ToSensorRawImage(file).PixelData, Is.EqualTo(new byte[] { 0x34, 0x12, 0xCD, 0xAB }));
  }

  [Test]
  public void GivenUnknownTag_WhenRewritten_ThenOpaqueBytesSurvive() {
    var file = FormatIO.Read<CriFile>(_Frame(1, 1, 91, [0x34, 0x12], (777, new byte[] { 9, 8, 7 })));
    var reopened = FormatIO.Read<CriFile>(FormatIO.Write(file));
    Assert.That(reopened.SensorSamples, Is.EqualTo(new ushort[] { 0x1234 }));
    Assert.That(reopened.MetadataTags, Has.Some.Matches<CriTag>(t => t.Id == 777 && t.Data.Length == 3 && t.Data[0] == 9 && t.Data[1] == 8 && t.Data[2] == 7));
  }

  [Test]
  public void GivenFourLosslessJpegTiles_WhenRead_ThenRowsAreReassembled() {
    byte[] lengths = new byte[32];
    using var payload = new MemoryStream();
    for (var i = 0; i < 4; ++i) {
      // One component 16-bit SOF3, size 2x1. DC category 0 has code 0; category 1 has code 10.
      // First sample +/-1/0 from the initial predictor, second sample equals the first.
      byte entropy = i switch { 0 => 0x3F, 1 => 0xAF, 2 => 0x8F, _ => 0x3F };
      byte[] tile = [0xFF, 0xD8, 0xFF, 0xC4, 0, 21, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1,
                     0xFF, 0xC3, 0, 11, 16, 0, 1, 0, 2, 1, 1, 0x11, 0,
                     0xFF, 0xDA, 0, 8, 1, 1, 0, 1, 0, 0, entropy, 0xFF, 0xD9];
      BinaryPrimitives.WriteUInt64LittleEndian(lengths.AsSpan(i * 8), (ulong)tile.Length);
      payload.Write(tile);
    }
    var frame = _Frame(4, 2, 91, payload.ToArray(), (102, "cintel_craw"u8.ToArray()), (119, lengths));
    var file = FormatIO.Read<CriFile>(frame);
    Assert.That(file.IsCompressed, Is.True);
    Assert.That(file.SensorSamples, Is.EqualTo(new ushort[] { 32768, 32769, 32767, 32768, 32768, 32769, 32767, 32768 }));
  }

  [Test]
  public void GivenTruncatedAndOversizedFrames_WhenRead_ThenRefused() {
    Assert.Throws<InvalidDataException>(() => FormatIO.Read<CriFile>(_Frame(3, 1, 79, [0x01])));
    Assert.Throws<InvalidDataException>(() => FormatIO.Read<CriFile>(_Frame(int.MaxValue, 2, 91, [0, 0])));
    var valid = _Frame(1, 1, 91, [0x34, 0x12]);
    Assert.Throws<InvalidDataException>(() => FormatIO.Read<CriFile>(valid[..^1]));
    Assert.Throws<NotSupportedException>(() => FormatIO.Read<CriFile>(_Frame(1, 1, 999, [0, 0])));
  }

  [Test]
  public void GivenPacked12Bit_WhenDecodedByFfmpeg_ThenNativeSamplesAgree() {
    _CompareWithFfmpeg(_Frame(2, 2, 79, [0x12, 0x3A, 0xBC, 0x45, 0x6F, 0xFF]));
  }

  [Test]
  public void GivenModel45WithDistinctSamples_WhenDecodedByFfmpeg_ThenNativeSamplesAgree() {
    // Two groups of four LE32 words with varied bits: every one of the nine sample positions differs.
    _CompareWithFfmpeg(_Frame(3, 6, 45, [0x5A, 0x3C, 0x96, 0x0F, 0xE1, 0x7B, 0x24, 0x1D, 0x88, 0x4F, 0xC3, 0x12, 0x6E, 0xB5, 0x09, 0x1A,
                                         0x13, 0x57, 0x9B, 0x1F, 0x24, 0x68, 0xAC, 0x0E, 0xF0, 0x0D, 0xBA, 0x19, 0x31, 0x41, 0x59, 0x16]));
  }

  [Test]
  public void GivenWritten16Bit_WhenDecodedByFfmpeg_ThenNativeSamplesAgree() {
    var file = new CriFile { Width = 2, Height = 2, Pattern = RawCfaPattern.Grbg,
      DeclaredBitDepth = 16, SensorSamples = [0x1234, 0xABCD, 0x4567, 0xFFFF] };
    _CompareWithFfmpeg(FormatIO.Write(file));
  }

  private static void _CompareWithFfmpeg(byte[] bytes) {
    var dir = Directory.CreateTempSubdirectory("cri-oracle");
    try {
      var input = Path.Combine(dir.FullName, "frame.cri");
      var output = Path.Combine(dir.FullName, "frame.raw");
      File.WriteAllBytes(input, bytes);
      using var process = ExternalTool.StartOrIgnore("ffmpeg", $"-v error -y -i \"{input}\" -frames:v 1 -c:v rawvideo -pix_fmt bayer_grbg16le -f rawvideo \"{output}\"");
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error);
      var expected = FormatIO.Read<CriFile>(bytes).SensorSamples;
      var actual = File.ReadAllBytes(output);
      Assert.That(actual.Length, Is.EqualTo(expected.Length * 2));
      for (var i = 0; i < expected.Length; ++i)
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(actual.AsSpan(i * 2)), Is.EqualTo(expected[i]));
    } finally {
      dir.Delete(recursive: true);
    }
  }

  private static byte[] _Frame(int width, int height, int model, byte[] payload, params (int Id, byte[] Data)[] extra) {
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    void Tag(int id, byte[] data) { writer.Write(id); writer.Write(data.Length); writer.Write(data); }
    Tag(1, "DVCC"u8.ToArray());
    writer.Write(100); writer.Write(16); writer.Write(width); writer.Write(height); writer.Write(model); writer.Write(1);
    Tag(101, new byte[4]);
    foreach (var (id, data) in extra)
      Tag(id, data);
    Tag(103, payload);
    return output.ToArray();
  }
}
