using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

[TestFixture]
public sealed class PentaxSensorTests {

  // Hand-derived from the canonical legacy prefix table and the two-pixel predictor.
  private static readonly byte[] _LegacyStream = [106, 210, 13, 218, 195, 35, 187, 161];
  private static readonly ushort[] _LegacySamples = [10, 20, 7, 11, 21, 8, 9, 18, 10, 12, 22, 6];
  // Explicit table with 15 four-bit prefixes, category 0..14.
  private static readonly byte[] _ModernStream = [235, 184, 59, 169, 139, 5, 251, 56, 142, 255, 255, 89, 2, 33, 88, 49, 25, 26, 200, 160];
  private static readonly ushort[] _ModernSamples = [12000, 15000, 10000, 5000, 16383, 10, 11999, 14999, 10001, 5001, 16380, 20];

  private static byte[] _Note(bool little, bool corrupt = false, bool aoc = false) {
    // PENTAX note: offsets are relative to the note.
    var note = new byte[10 + 2 + 12 + 4 + 14 + 15 * 3];
    "PENTAX"u8.CopyTo(note);
    note[8] = note[9] = (byte)(little ? 'I' : 'M');
    void U16(int at, ushort value) {
      if (little) BinaryPrimitives.WriteUInt16LittleEndian(note.AsSpan(at), value);
      else BinaryPrimitives.WriteUInt16BigEndian(note.AsSpan(at), value);
    }
    void U32(int at, uint value) {
      if (little) BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(at), value);
      else BinaryPrimitives.WriteUInt32BigEndian(note.AsSpan(at), value);
    }
    U16(10, 1);
    U16(12, 0x220);
    U16(14, 7);
    U32(16, 59);
    U32(20, 28);
    U16(28, 3);
    for (var i = 0; i < 15; ++i) {
      U16(42 + i * 2, (ushort)((corrupt && i == 1 ? 0 : i) << 8));
      note[72 + i] = 4;
    }
    if (!aoc) return note;

    var old = new byte[note.Length - 4];
    "AOC\0"u8.CopyTo(old);
    note.AsSpan(8).CopyTo(old.AsSpan(4));
    return old;
  }

  private static byte[] _Pef(bool modern = false, bool little = true, int frames = 1, bool corrupt = false,
    uint width = 3, uint height = 4, byte[]? stream = null, string make = "PENTAX Corporation", bool aoc = false) {
    var builder = new RawTiffBuilder(little);
    var first = builder.Add().Set(271, make).Set(272, "K-1");
    if (modern) {
      var exif = new RawTiffBuilder.Ifd().Set(0x927c, _Note(!little, corrupt, aoc));
      first.Set(0x8769, new RawTiffBuilder.SubDirectory(exif));
    }
    for (var i = 0; i < frames; ++i) {
      var data = stream ?? (modern ? _ModernStream : _LegacyStream);
      if (i > 0) data = modern ? new byte[6] : new byte[] { 0xf7, 0xbd, 0xef, 0x7b, 0xde, 0xf7, 0xbd, 0xe0 };
      builder.Add()
        .Set(256, new[] { width }).Set(257, new[] { height })
        .Set(258, new ushort[] { (ushort)(modern ? 14 : 12) })
        .Set(259, new ushort[] { 65535 }).Set(262, new ushort[] { 32803 })
        .Set(273, new RawTiffBuilder.Blob(data)).Set(277, new ushort[] { 1 })
        .Set(278, new[] { height }).Set(279, new[] { (uint)data.Length })
        .Set(33421, new ushort[] { 2, 2 }).Set(33422, new byte[] { 0, 1, 1, 2 });
    }
    var file = builder.Build();
    if (modern && aoc) {
      var start = file.AsSpan().IndexOf("AOC\0"u8);
      var relative = (uint)(start + 24);
      if (little) BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(start + 16), relative);
      else BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(start + 16), relative);
    }
    return file;
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void DefaultTable_PreservesTheTwelveBitCfa(bool little) {
    var data = _Pef(little: little);
    var sensor = CameraRawReader.ReadSensor(data);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(_LegacySamples));
      Assert.That(sensor.BitsPerSample, Is.EqualTo(12));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 0, 1, 1, 2 }));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.CameraRaw));
      Assert.That(FormatRegistry.DetectFromExtension(".ptx"), Is.EqualTo(ImageFormat.CameraRaw));
    });
  }

  [TestCase(true, false)]
  [TestCase(false, false)]
  [TestCase(true, true)]
  [TestCase(false, true)]
  [Category("Unit")]
  public void MakerNoteTable_PreservesFourteenBitCfa(bool little, bool aoc) {
    var data = _Pef(modern: true, little: little, aoc: aoc);
    var sensor = CameraRawReader.ReadSensor(data);
    Assert.That(sensor.Samples, Is.EqualTo(_ModernSamples));
    Assert.That(sensor.BitsPerSample, Is.EqualTo(14));
    var image = CameraRawReader.FromBytes(data);
    var info = CameraRawFile.ReadImageInfo(data);
    Assert.Multiple(() => {
      Assert.That(info?.Width, Is.EqualTo(image.Width));
      Assert.That(info?.Height, Is.EqualTo(image.Height));
      Assert.That(info?.Compression, Is.EqualTo(sensor.Codec));
      Assert.That(image.Manufacturer, Is.EqualTo(CameraRawManufacturer.Pentax));
      Assert.That(image.Model, Is.EqualTo("K-1"));
    });
  }

  [Test]
  [Category("Unit")]
  public void PixelShift_ExposesFourIndependentlyDecodedFrames() {
    var data = _Pef(modern: true, frames: 4);
    var image = CameraRawReader.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(CameraRawFile.ReadImageInfo(data)?.FrameCount, Is.EqualTo(4));
      Assert.That(CameraRawFile.ImageCount(image), Is.EqualTo(4));
      Assert.That(CameraRawFile.ToRawImage(image, 0).PixelData, Is.EqualTo(image.PixelData));
      Assert.That(CameraRawFile.ToRawImage(image, 3).PixelData, Is.All.EqualTo(0));
      Assert.That(CameraRawReader.ReadSensor(data, 3).Samples, Is.All.EqualTo(0));
    });
    Assert.Throws<ArgumentOutOfRangeException>(() => CameraRawFile.ToRawImage(image, 4));
    Assert.Throws<ArgumentOutOfRangeException>(() => CameraRawReader.ReadSensor(data, 4));
  }

  [Test]
  [Category("Unit")]
  public void OnePixelAndHeaderOnlyAreSupported() {
    // Legacy category zero is 11110; a one-pixel image needs only that code.
    var data = _Pef(width: 1, height: 1, stream: [0xf0]);
    Assert.That(CameraRawReader.ReadSensor(data).Samples, Is.EqualTo(new ushort[] { 0 }));
    Assert.That(CameraRawFile.ReadImageInfo(data[..^1])?.Width, Is.EqualTo(1));
    // Legacy category one is 110, followed by a zero magnitude bit: delta -1 from zero.
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_Pef(width: 1, height: 1, stream: [0xc0])));
  }

  [Test]
  [Category("Unit")]
  public void InvalidPrefixTableAndBadEntropy_AreRefused() {
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_Pef(modern: true, corrupt: true)));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_Pef(stream: [0])));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(_Pef(width: 60000)));
    var full = _Pef();
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(full[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void ForeignMaker_IsNotClaimedEvenWithCompression65535() {
    var data = _Pef(make: "OTHER");
    Assert.That(CameraRawFile.MatchesSignature(data), Is.Not.True);
  }

  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [Category("Unit")]
  public void ForeignPictures_AreRefused(ImageFormat format) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] };
    var data = FormatRegistry.Write(picture, format)!;
    Assert.That(CameraRawFile.MatchesSignature(data), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => CameraRawReader.FromBytes(data));
  }

  [Test]
  [Explicit("Reads real compressed PEF files from CAMERA_RAW_CORPUS.")]
  public void Corpus_MatchesLibRaw() {
    var files = LibRawOracle.CorpusFiles(".pef", ".ptx").ToList();
    var compared = 0;
    foreach (var path in files) {
      var bytes = File.ReadAllBytes(path);
      if (CameraRawFile.MatchesSignature(bytes) != true) continue;
      var theirs = LibRawOracle.UnprocessedFile(path);
      if (theirs == null) continue;
      Assert.That(LibRawOracle.FirstDifference(CameraRawReader.ReadSensor(bytes), theirs.Value), Is.Null, path);
      ++compared;
    }
    if (compared == 0) Assert.Inconclusive("No compressed Pentax corpus files could be compared.");
  }
}
