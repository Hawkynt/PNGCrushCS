using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CameraRaw.Tests;

/// <summary>The Kodak layouts that live outside one plain sensor directory: eight-bit DCS strips, EasyShare and P-series
/// packed data behind private tags, lossless JPEG mosaics, and how files are told apart from ordinary TIFFs.</summary>
[TestFixture]
public sealed class KodakLayoutTests {

  [Test]
  [Category("Unit")]
  public void EightBitDcs_ExpandsThroughGrayResponseCurveAndCropsTheMargins() {
    byte[] mosaic = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
    var curve = Enumerable.Range(0, 256).Select(i => (ushort)(i * 16 + 1)).ToArray();
    var file = new TiffBuilder("Kodak", "DCS460D").Strip(8, 2, 8, 1, 1, mosaic).Shorts(291, curve).Build();
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(mosaic.Select(b => (ushort)(b * 16 + 1)).ToArray()));
      Assert.That(sensor.Codec, Is.EqualTo("Kodak 8-bit"));
      Assert.That(sensor.CropLeft, Is.EqualTo(2));
      Assert.That(sensor.CropWidth, Is.EqualTo(4));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(255 * 16 + 1));
    });
  }

  [Test]
  [Category("Unit")]
  public void EightBitTiffFromAnotherKodakDevice_IsAnOrdinaryTiff() {
    var file = new TiffBuilder("Eastman Kodak Company", "KODAK Professional RFS 3600 Film Scanner").Strip(8, 2, 8, 1, 1, new byte[16]).Build();
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(file), Is.EqualTo(ImageFormat.Tiff));
      Assert.Throws<NotSupportedException>(() => CameraRawReader.ReadSensor(file));
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase("KODAK P712 ZOOM DIGITAL CAMERA", 0x3000 + 0x40)]
  [TestCase("KODAK EASYSHARE Z1015 IS DIGITAL CAMERA", 0x15000)]
  public void PackedKdc_ReadsTwelveBitMsbFirstAtTheOffsetTheModelImplies(string model, int expectedOffset) {
    // Four samples 0x123, 0x456, 0x789, 0xABC; the height rounds up to even.
    var builder = new TiffBuilder("EASTMAN KODAK COMPANY", model)
      .Kodak(0xFE00, (0xFA13, 2), (0xFA14, 1))
      .Longs(0xFD04, [0, 0, 0, 0, 0x3000, 0, 0, 0, 0, 0, 0, 0, 0x40])
      .Bytes(0xFD09, [1, 0, 2, 1]);
    var file = builder.Build(minimumLength: expectedOffset + 6);
    new byte[] { 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC }.CopyTo(file, expectedOffset);
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Width, Is.EqualTo(2));
      Assert.That(sensor.Height, Is.EqualTo(2));
      Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 0x123, 0x456, 0x789, 0xABC }));
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void LosslessJpegDcs_FillsTheMosaicAndAppliesTheKodakCurve() {
    ushort[] stored = [10, 20, 30, 40, 50, 60, 70, 80];
    var jpeg = LosslessJpegEncoder.Encode(stored, 4, 2, 1, 12);
    var curve = Enumerable.Range(0, 4096).Select(i => (ushort)(4095 - i)).ToArray();
    var file = new TiffBuilder("Kodak", "DCS520C").Strip(4, 2, 12, 7, 32803, jpeg).Kodak(0x8290, curve).Build();
    var sensor = CameraRawReader.ReadSensor(file);
    Assert.Multiple(() => {
      Assert.That(sensor.Samples, Is.EqualTo(stored.Select(v => (ushort)(4095 - v)).ToArray()));
      Assert.That(sensor.Codec, Is.EqualTo("Kodak lossless JPEG"));
    });
  }

  [Test]
  [Category("Unit")]
  public void SensorFileOnDisk_IsDetectedAsCameraRawThoughItsMagicIsTiff() {
    var mosaic = Enumerable.Range(0, 64).Select(i => (byte)(i * 3)).ToArray();
    var file = new TiffBuilder("Kodak", "DCS460D").Strip(8, 8, 8, 1, 1, mosaic).Build();
    var raw = new FileInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".tif"));
    var plain = new FileInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".tif"));
    try {
      File.WriteAllBytes(raw.FullName, file);
      File.WriteAllBytes(plain.FullName, new TiffBuilder("Kodak", "EasyShare Gallery").Strip(8, 8, 8, 1, 1, mosaic).Build());
      Assert.Multiple(() => {
        Assert.That(FormatRegistry.DetectFromFile(raw), Is.EqualTo(ImageFormat.CameraRaw));
        Assert.That(FormatRegistry.DetectFromFile(plain), Is.EqualTo(ImageFormat.Tiff));
        Assert.That(FormatRegistry.Read(raw), Is.Not.Null);
      });
    } finally {
      raw.Delete();
      plain.Delete();
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedEightBitStrip_IsRefused() {
    var file = new TiffBuilder("Kodak", "DCS460D").Strip(8, 2, 8, 1, 1, new byte[16]).Build();
    var directory = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
    var stripOffset = Enumerable.Range(0, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(directory)))
      .Select(i => directory + 2 + 12 * i)
      .Where(at => BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)) == 273)
      .Select(at => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 8)))
      .Single();
    Assert.Throws<InvalidDataException>(() => CameraRawReader.ReadSensor(file[..(stripOffset + 12)]));
  }

  /// <summary>A little-endian TIFF: one root directory, a sensor strip, and an optional Kodak private directory.</summary>
  private sealed class TiffBuilder(string make, string model) {
    private readonly List<(int Tag, int Type, byte[] Value)> _root = [];
    private (int Tag, List<(int Tag, int Type, byte[] Value)> Entries)? _kodak;
    private byte[] _strip = [];

    private static byte[] _Shorts(IEnumerable<ushort> values) => values.SelectMany(v => BitConverter.GetBytes(v)).ToArray();
    private static byte[] _Longs(IEnumerable<int> values) => values.SelectMany(v => BitConverter.GetBytes(v)).ToArray();

    public TiffBuilder Strip(int width, int height, int bits, int compression, int photometric, byte[] data) {
      this._root.Add((256, 4, _Longs([width])));
      this._root.Add((257, 4, _Longs([height])));
      this._root.Add((258, 3, _Shorts([(ushort)bits])));
      this._root.Add((259, 3, _Shorts([(ushort)compression])));
      this._root.Add((262, 3, _Shorts([(ushort)photometric])));
      this._root.Add((277, 3, _Shorts([1])));
      this._strip = data;
      return this;
    }

    public TiffBuilder Shorts(int tag, ushort[] values) { this._root.Add((tag, 3, _Shorts(values))); return this; }
    public TiffBuilder Longs(int tag, int[] values) { this._root.Add((tag, 4, _Longs(values))); return this; }
    public TiffBuilder Bytes(int tag, byte[] values) { this._root.Add((tag, 1, values)); return this; }

    public TiffBuilder Kodak(int tag, params (int Tag, int Value)[] longs) {
      this._kodak = (tag, longs.Select(e => (e.Tag, 4, _Longs([e.Value]))).ToList());
      return this;
    }

    public TiffBuilder Kodak(int tag, ushort[] curve) {
      this._kodak = (tag, [(0x090D, 3, _Shorts(curve))]);
      return this;
    }

    public byte[] Build(int minimumLength = 0) {
      var output = new List<byte>(new byte[8]);
      "II"u8.ToArray().CopyTo(output.ToArray(), 0);
      var entries = new List<(int Tag, int Type, byte[] Value)>(this._root) {
        (271, 2, System.Text.Encoding.ASCII.GetBytes(make + "\0")),
        (272, 2, System.Text.Encoding.ASCII.GetBytes(model + "\0")),
      };
      if (this._strip.Length > 0) {
        entries.Add((273, 4, new byte[4]));
        entries.Add((279, 4, _Longs([this._strip.Length])));
      }
      if (this._kodak is { } kodak)
        entries.Add((kodak.Tag, 4, new byte[4]));

      var layout = new Dictionary<int, int>();
      var data = new List<byte>();
      int Place(byte[] bytes) { var at = data.Count; data.AddRange(bytes); if (data.Count % 2 == 1) data.Add(0); return at; }

      // Directory sizes are known up front, so values can follow them.
      var rootSize = 2 + 12 * entries.Count + 4;
      var kodakSize = this._kodak is { } k ? 2 + 12 * k.Entries.Count + 4 : 0;
      var valueBase = 8 + rootSize + kodakSize;
      byte[] Directory(List<(int Tag, int Type, byte[] Value)> list, Func<int, int?> pointer) {
        var bytes = new List<byte>(BitConverter.GetBytes((ushort)list.Count));
        foreach (var (tag, type, value) in list.OrderBy(e => e.Tag)) {
          var size = type switch { 3 => 2, 4 => 4, _ => 1 };
          bytes.AddRange(BitConverter.GetBytes((ushort)tag));
          bytes.AddRange(BitConverter.GetBytes((ushort)type));
          bytes.AddRange(BitConverter.GetBytes(value.Length / size));
          var field = new byte[4];
          if (pointer(tag) is { } p)
            BitConverter.GetBytes(p).CopyTo(field, 0);
          else if (value.Length <= 4)
            value.CopyTo(field, 0);
          else
            BitConverter.GetBytes(valueBase + Place(value)).CopyTo(field, 0);
          bytes.AddRange(field);
        }
        bytes.AddRange(new byte[4]);
        return bytes.ToArray();
      }

      var kodakBytes = this._kodak is { } kd ? Directory(kd.Entries, _ => null) : [];
      var root = Directory(entries, tag => tag == 273 ? 0 : this._kodak is { } kk && tag == kk.Tag ? 8 + rootSize : null);
      if (this._strip.Length > 0) {
        // The strip goes last, so a cut file loses sensor data, not its headers.
        var stripAt = valueBase + Place(this._strip);
        var index = entries.Select(e => e.Tag).Order().ToList().IndexOf(273);
        BitConverter.GetBytes(stripAt).CopyTo(root, 2 + 12 * index + 8);
      }

      var file = new byte[Math.Max(minimumLength, valueBase + data.Count)];
      file[0] = file[1] = (byte)'I';
      file[2] = 42;
      BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 8);
      root.CopyTo(file, 8);
      kodakBytes.CopyTo(file, 8 + rootSize);
      data.CopyTo(file, valueBase);
      return file;
    }
  }
}
