using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.FreeSurferMgh.Tests;

[TestFixture]
public sealed class FreeSurferMghTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "FreeSurferMghFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static FreeSurferMghFile _Read(string name) => FreeSurferMghReader.FromFile(new(_Fixture(name)));

  private static FreeSurferMghFile _Again(FreeSurferMghFile file) => FreeSurferMghReader.FromBytes(FreeSurferMghWriter.ToBytes(file));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  private static byte[] _BigEndian<T>(params T[] values) where T : unmanaged, INumber<T> => values.SelectMany(static v => v switch {
    byte b => [b],
    short s => BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(s)),
    int i => BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(i)),
    float f => BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(BitConverter.SingleToInt32Bits(f))),
    _ => throw new NotSupportedException(),
  }).ToArray();

  private static FreeSurferMghFile _Volume(FreeSurferMghDataType type, int width, byte[] voxels) => new() { Width = width, Height = 1, DataType = type, Voxels = voxels };

  private static ushort[] _Words(RawImage image) => image.PixelData.Chunk(2).Select(static w => (ushort)(w[0] << 8 | w[1])).ToArray();

  // ------------------------------------------------------------------------------------------
  // Against nibabel
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of what nibabel reads.</summary>
  public sealed record Expected(string Name, int[] Size, string Type, string Voxels, bool HasGeometry, double[] Matrix, double[] Scan) {

    public override string ToString() => this.Name;
  }

  private static double[] _Numbers(string text) => text.Split(' ').Select(static v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1..5].Select(int.Parse).ToArray(), e[5], e[6], e[7] == "1", _Numbers(e[8]), _Numbers(e[9]));
  });

  /// <summary>Volumes this package writes; nibabel has read each.</summary>
  private static readonly Dictionary<string, Func<FreeSurferMghFile>> _written = new() {
    ["written-gray8.mgh"] = static () => FreeSurferMghFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.mgz"] = static () => _FromPicture(_Picture(13, 9, PixelFormat.Gray16, 2, static i => (byte)(i * 11)), ".mgz"),
    ["written-1x1.mgh.gz"] = static () => _FromPicture(_Picture(1, 1, PixelFormat.Gray8, 1, static _ => 77), ".mgh.gz"),
    ["written-floats.mgh"] = static () => FreeSurferMghFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-shorts.mgh"] = static () => new() {
      Width = 5, Height = 4, Depth = 3, Frames = 2, DataType = FreeSurferMghDataType.Short, DegreesOfFreedom = 7,
      Voxels = _BigEndian(Enumerable.Range(0, 120).Select(static i => (short)(i * 541 - 32768)).ToArray()),
      Geometry = new(new(0.5f, 1.5f, 2), new(0, 1, 0), new(0, 0, -1), new(1, 0, 0), new(3, -4, 5.5f)),
      ScanParameters = new(2300, 0.125f, 2.5f, 900, 256),
      Tags = [new(FreeSurferMghTagId.CommandLine, "made up\0"u8.ToArray())],
      IsCompressed = false,
    },
    ["written-labels.mgz"] = static () => new() {
      Width = 7, Height = 5, Depth = 2, DataType = FreeSurferMghDataType.Int, IsCompressed = true,
      Voxels = _BigEndian(Enumerable.Range(0, 70).Select(static i => i % 4 * 1000003 - 5).ToArray()),
      Geometry = FreeSurferMghGeometry.Coronal,
    },
  };

  private static FreeSurferMghFile _FromPicture(RawImage picture, string extension) => _FromPicture<FreeSurferMghFile>(picture, extension);

  private static T _FromPicture<T>(RawImage picture, string extension) where T : IImageFromRawImage<T> => T.FromRawImage(picture, extension);

  private static string? _PathOf(string name)
    => new[] { _Fixture(name), Path.Combine(Environment.GetEnvironmentVariable("MGH_CORPUS") ?? "", name) }.FirstOrDefault(File.Exists);

  private static IEnumerable<TestCaseData> Volumes() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenVolumes() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(FreeSurferMghFile file, Expected expected) {
    Assert.That(new[] { file.Width, file.Height, file.Depth, file.Frames }, Is.EqualTo(expected.Size));
    Assert.That(file.DataType, Is.EqualTo(expected.Type switch {
      "uint8" => FreeSurferMghDataType.UChar,
      "int16" => FreeSurferMghDataType.Short,
      "uint16" => FreeSurferMghDataType.UShort,
      "int32" => FreeSurferMghDataType.Int,
      _ => FreeSurferMghDataType.Float,
    }));
    Assert.That(Convert.ToHexString(SHA256.HashData(file.Voxels)).ToLowerInvariant(), Is.EqualTo(expected.Voxels));
    Assert.That(file.Geometry != null, Is.EqualTo(expected.HasGeometry));
    if (expected.HasGeometry)
      Assert.That(file.VoxelToRas().Cast<double>(), Is.EqualTo(expected.Matrix).Within(1e-3));

    var scan = file.ScanParameters ?? default;
    Assert.That(new double[] { scan.RepetitionTime, scan.FlipAngle, scan.EchoTime, scan.InversionTime, scan.FieldOfView }, Is.EqualTo(expected.Scan));
  }

  private static byte[] _Unpacked(byte[] data) {
    if (data[0] != 0x1F)
      return data;

    using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
    using var result = new MemoryStream();
    gzip.CopyTo(result);
    return result.ToArray();
  }

  [TestCaseSource(nameof(Volumes))]
  [Category("Unit")]
  public void EveryVoxelAndItsPlace_AgreeWithNibabel(Expected expected) {
    if (_PathOf(expected.Name) is not { } path) {
      Assert.Ignore($"MGH_CORPUS does not point at a folder with {expected.Name}.");
      return;
    }

    var file = FreeSurferMghReader.FromFile(new(path));
    _Compare(file, expected);
    var data = File.ReadAllBytes(path);
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.FreeSurferMgh));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.FreeSurferMgh));

    // And written again it is the same file, tags and all, however gzip packs it.
    Assert.That(_Unpacked(FreeSurferMghWriter.ToBytes(file)).AsSpan().SequenceEqual(_Unpacked(data)), Is.True);
  }

  [TestCaseSource(nameof(WrittenVolumes))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatNibabelRead(string name) {
    var bytes = FreeSurferMghWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("UPDATE_MGH_VOLUMES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore("Written for capture_oracle.py.");
    }

    Assert.That(FreeSurferMghReader.IsGzip(bytes), Is.EqualTo(name.EndsWith('z')));
    _Compare(FreeSurferMghReader.FromBytes(bytes), _Expected().Single(e => e.Name == name));
  }

  // ------------------------------------------------------------------------------------------
  // What nibabel leaves out
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheTags_AreTakenApart() {
    var labels = _Read("labels.mgh");
    Assert.That(labels.CommandLines, Is.EqualTo(new[] { "first --step", "second --step" }));
    Assert.That(labels.Tags.Select(static t => (int)t.Id), Is.EqualTo(new[] { 3, 1, 3 }));
    Assert.That(labels.TrailingData, Is.Empty);

    var table = labels.ColorTable!;
    Assert.That(table.FileName, Is.EqualTo("made-up.txt"));
    Assert.That(table.Labels, Is.EqualTo(new FreeSurferMghLabel[] {
      new(0, "Unknown", 0, 0, 0, 0), new(1000, "ctx-lh-unknown", 25, 5, 25, 0), new(2000, "ctx-rh-unknown", 25, 5, 25, 55),
    }));

    // FreeSurfer's own file.
    var scan = _Read("test.mgz");
    Assert.That(scan.Tags.Select(static t => ((int)t.Id, t.Data.Length)), Is.EqualTo(new[] { (41, 7), (42, 22400) }));
    Assert.That(scan.PhaseEncodingDirection, Is.EqualTo("UNKNOWN"));
    Assert.That((scan.ColorTable, scan.FieldStrength, scan.TransformPath), Is.EqualTo(((FreeSurferMghColorTable?)null, (float?)null, (string?)null)));
  }

  [Test]
  [Category("Unit")]
  public void TagsOfEveryKind_SurviveBeingWritten() {
    byte[] firstVersion = [.. _BigEndian(1), .. _BigEndian(2), .. "a\0"u8, .. _BigEndian(4), .. "one\0"u8, .. _BigEndian(1, 2, 3, 4)];
    var file = new FreeSurferMghFile {
      Width = 1, Height = 1, Voxels = [9],
      Tags = [
        new(FreeSurferMghTagId.OldTransform, "old.xfm\0"u8.ToArray()),
        new(FreeSurferMghTagId.Transform, "new.xfm\0"u8.ToArray()),
        new(FreeSurferMghTagId.FieldStrength, [0, 0, 0x40, 0x40]),
        new(FreeSurferMghTagId.ColorTable, firstVersion),
        new((FreeSurferMghTagId)77, [1, 2, 3]),
        new(FreeSurferMghTagId.CommandLine, []),
      ],
      TrailingData = [0, 0, 0, 12, 5, 6, 7],
    };

    var again = _Again(file);
    Assert.That(again.Tags.Select(static t => t.Id), Is.EqualTo(file.Tags.Select(static t => t.Id)));
    Assert.That(again.Tags.Select(static t => t.Data), Is.EqualTo(file.Tags.Select(static t => t.Data)));
    Assert.That(again.TrailingData, Is.EqualTo(file.TrailingData));
    Assert.That((again.TransformPath, again.FieldStrength), Is.EqualTo(("new.xfm", (float?)3f)));
    Assert.That(again.ColorTable!.Labels, Is.EqualTo(new[] { new FreeSurferMghLabel(0, "one", 1, 2, 3, 4) }));
    Assert.That(again.ScanParameters, Is.EqualTo(default(FreeSurferMghScanParameters)), "tags cannot be found without them");
  }

  /// <summary>FreeSurfer takes a volume whose footer is damaged, so that is no reason to refuse one.</summary>
  [Test]
  [Category("Unit")]
  public void AFooterCutOff_GivesWhatIsLeftOfIt() {
    var whole = _Bytes("labels.mgh");
    var voxelsEnd = FreeSurferMghHeader.Size + 7 * 5 * 3 * 4;
    var file = FreeSurferMghReader.FromBytes(whole);
    for (var length = voxelsEnd; length < whole.Length; ++length) {
      var cut = FreeSurferMghReader.FromBytes(whole[..length]);
      Assert.That(cut.Voxels.AsSpan().SequenceEqual(file.Voxels), Is.True);
      Assert.That(cut.ScanParameters != null, Is.EqualTo(length >= voxelsEnd + 4));
      Assert.That(cut.Tags, Has.Count.LessThan(3));
      if (length >= voxelsEnd + 20)
        Assert.That(FreeSurferMghWriter.ToBytes(cut), Is.EqualTo(whole[..length]));
    }

    var header = _Changed("short.mgz", static _ => { });
    var end = FreeSurferMghHeader.Size + 7 * 5 * 3 * 2 * 2;
    Assert.That(FreeSurferMghReader.FromBytes(header[..(end + 9)]).ScanParameters, Is.EqualTo(new FreeSurferMghScanParameters(2300, 0.125f, 0, 0, 0)));
  }

  [Test]
  [Category("Unit")]
  public void AVolumeWithoutGeometry_IsCoronal() {
    var file = _Read("tiny.mgh");
    Assert.That(file.Geometry, Is.Null);
    Assert.That(file.VoxelToRas(), Is.EqualTo(new[,] { { -1, 0, 0, 1.5 }, { 0, 0, 1, -1.5 }, { 0, -1, 0, 1.5 } }));
  }

  [Test]
  [Category("Unit")]
  public void WhatAVolumeIsFor_IsReadFromTheVersion() {
    var data = _Bytes("uchar.mgh");
    data[2] = 3;
    var file = FreeSurferMghReader.FromBytes(data);
    Assert.That(file.Intent, Is.EqualTo(3));
    Assert.That(FreeSurferMghWriter.ToBytes(file), Is.EqualTo(data));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.FreeSurferMgh));
  }

  [Test]
  [Category("Unit")]
  public void TensorsAndComplexNumbers_AreRead() {
    var tensor = new FreeSurferMghFile {
      Width = 2, Height = 1, Frames = 1, DataType = FreeSurferMghDataType.Tensor,
      Voxels = _BigEndian(Enumerable.Range(0, 18).Select(static i => (float)i).ToArray()),
    };
    var again = _Again(tensor);
    Assert.That((again.Frames, FreeSurferMghFile.ImageCount(again)), Is.EqualTo((9, 9)));
    Assert.That(FreeSurferMghWriter.ToBytes(again), Is.EqualTo(FreeSurferMghWriter.ToBytes(tensor)));
    Assert.That(_Words(FreeSurferMghFile.ToRawImage(again, 8)), Is.EqualTo(new ushort[] { 61680, 65535 }));

    var complex = _Again(_Volume(FreeSurferMghDataType.FloatComplex, 3, _BigEndian(0f, 0, 3, -4, -6, 8)));
    Assert.That(_Words(FreeSurferMghFile.ToRawImage(complex)), Is.EqualTo(new ushort[] { 0, 32768, 65535 }));
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Numbers_AreShownAsTheyAreOrSpread() {
    static ushort[] Words(FreeSurferMghDataType type, int width, byte[] voxels) => _Words(FreeSurferMghFile.ToRawImage(_Volume(type, width, voxels)));

    Assert.That(Words(FreeSurferMghDataType.Short, 3, _BigEndian<short>(0, 300, 32767)), Is.EqualTo(new ushort[] { 0, 300, 32767 }));
    Assert.That(Words(FreeSurferMghDataType.Short, 3, _BigEndian<short>(-1, 0, 1)), Is.EqualTo(new ushort[] { 0, 32768, 65535 }));
    Assert.That(Words(FreeSurferMghDataType.Int, 2, _BigEndian(2035, 65535)), Is.EqualTo(new ushort[] { 2035, 65535 }));
    Assert.That(Words(FreeSurferMghDataType.Int, 2, _BigEndian(0, 65536)), Is.EqualTo(new ushort[] { 0, 65535 }));
    Assert.That(Words(FreeSurferMghDataType.Float, 5, _BigEndian(-1, float.NaN, 1, float.PositiveInfinity, float.NegativeInfinity)), Is.EqualTo(new ushort[] { 0, 0, 65535, 65535, 0 }));
    Assert.That(Words(FreeSurferMghDataType.Float, 2, _BigEndian(4f, 4f)), Is.EqualTo(new ushort[] { 0, 0 }));
    Assert.That(Words(FreeSurferMghDataType.Float, 1, _BigEndian(float.NaN)), Is.EqualTo(new ushort[] { 0 }));
    Assert.That(Words(FreeSurferMghDataType.Float, 2, _BigEndian(float.MinValue, float.MaxValue)), Is.EqualTo(new ushort[] { 0, 65535 }));
  }

  [Test]
  [Category("Unit")]
  public void EverySliceOfEveryFrame_IsAnImage() {
    // The fixture counts up by 311 from -32768, seven columns by five rows by three slices by two frames.
    var file = _Read("short.mgz");
    var images = FormatRegistry.GetEntry(ImageFormat.FreeSurferMgh)!.LoadAllRawImages!(new(_Fixture("short.mgz")))!;
    Assert.That((FreeSurferMghFile.ImageCount(file), images.Count), Is.EqualTo((6, 6)));
    for (var i = 0; i < 6; ++i) {
      Assert.That((images[i].Width, images[i].Height, images[i].Format), Is.EqualTo((7, 5, PixelFormat.Gray16)));
      Assert.That(_Words(images[i]), Is.EqualTo(Enumerable.Range(i * 35, 35).Select(static n => (ushort)Math.Round(n / 209d * 65535))), $"slice {i}");
    }

    Assert.That(() => FreeSurferMghFile.ToRawImage(file, 6), Throws.TypeOf<ArgumentOutOfRangeException>());
    Assert.That(() => FreeSurferMghFile.ToRawImage(file, -1), Throws.TypeOf<ArgumentOutOfRangeException>());
  }

  [TestCase(PixelFormat.Gray8, 1, 1)]
  [TestCase(PixelFormat.Gray8, 1, 17)]
  [TestCase(PixelFormat.Gray16, 2, 1)]
  [TestCase(PixelFormat.Gray16, 2, 17)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int bytes, int size) {
    var picture = _Picture(size, size, format, bytes, static i => (byte)(i * 73 + 5));
    foreach (var extension in new[] { ".mgh", ".mgz" }) {
      var back = FreeSurferMghFile.ToRawImage(_Again(_FromPicture(picture, extension)));
      Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((size, size, format)));
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
    }
  }

  [Test]
  [Category("Unit")]
  public void ASlice_SurvivesBeingAPng() {
    foreach (var name in new[] { "uchar.mgh", "short.mgz", "ushort.mgh", "labels.mgh", "tiny.mgh" }) {
      var file = _Read(name);
      var png = FormatRegistry.Write(FreeSurferMghFile.ToRawImage(file), ImageFormat.Png)!;
      var again = FreeSurferMghFile.FromRawImage(FormatRegistry.Read(png)!);
      Assert.That(again.DataType, Is.EqualTo(file.DataType), name);
      Assert.That(again.Voxels, Is.EqualTo(file.Voxels[..again.Voxels.Length]), name);
    }

    // Fractions come back as closely as sixteen bits tell them apart.
    var floats = _Read("test.mgz");
    var close = FreeSurferMghFile.FromRawImage(FormatRegistry.Read(FormatRegistry.Write(FreeSurferMghFile.ToRawImage(floats), ImageFormat.Png)!)!);
    Assert.That(close.DataType, Is.EqualTo(FreeSurferMghDataType.Float));
    for (var i = 0; i < close.Voxels.Length; i += 4)
      Assert.That(BinaryPrimitives.ReadSingleBigEndian(close.Voxels.AsSpan(i)), Is.EqualTo(BinaryPrimitives.ReadSingleBigEndian(floats.Voxels.AsSpan(i))).Within(0.01));
  }

  [Test]
  [Category("Unit")]
  public void ColoursBecomeGrey() {
    var file = FreeSurferMghFile.FromRawImage(_Picture(2, 1, PixelFormat.Rgb24, 3, static i => (byte)(i < 3 ? 255 : 0)));
    Assert.That((file.DataType, file.Voxels[0], file.Voxels[1]), Is.EqualTo((FreeSurferMghDataType.UChar, (byte)255, (byte)0)));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  private static byte[] _Changed(string fixture, Action<byte[]> change) {
    var data = _Unpacked(_Bytes(fixture));
    change(data);
    return data;
  }

  private static byte[] _Gzip(byte[] data) {
    using var result = new MemoryStream();
    using (var gzip = new GZipStream(result, CompressionLevel.Optimal, true))
      gzip.Write(data);

    return result.ToArray();
  }

  private static IEnumerable<TestCaseData> Broken() {
    static TestCaseData Case(string name, Func<byte[]> data) => new TestCaseData(data).SetName($"{{m}}({name})");
    static byte[] With(int offset, int value) => _Changed("uchar.mgh", d => BinaryPrimitives.WriteInt32BigEndian(d.AsSpan(offset), value));

    yield return Case("empty", static () => []);
    yield return Case("another version", static () => With(0, 2));
    yield return Case("the other byte order", static () => With(0, 0x01000000));
    yield return Case("no columns", static () => With(4, 0));
    yield return Case("negative rows", static () => With(8, -5));
    yield return Case("no slices", static () => With(12, 0));
    yield return Case("no frames", static () => With(16, 0));
    yield return Case("a type there is not", static () => With(20, 9));
    yield return Case("as large as can be stated", static () => _Changed("uchar.mgh", static d => {
      for (var i = 4; i < 20; i += 4)
        BinaryPrimitives.WriteInt32BigEndian(d.AsSpan(i), int.MaxValue);
    }));
    yield return Case("more slices than there are", static () => With(12, 1 << 20));
    yield return Case("gzip that cannot hold what it states", static () => _Gzip(With(12, 1 << 20)));
    yield return Case("gzip with a voxel missing", static () => _Gzip(_Bytes("uchar.mgh")[..(FreeSurferMghHeader.Size + 104)]));
    yield return Case("a voxel missing", static () => _Bytes("uchar.mgh")[..(FreeSurferMghHeader.Size + 104)]);
    yield return Case("the header alone", static () => _Bytes("uchar.mgh")[..FreeSurferMghHeader.Size]);
    yield return Case("half a header", static () => _Bytes("uchar.mgh")[..100]);
    yield return Case("gzip damaged inside", static () => {
      var data = _Bytes("int.mgz");
      data.AsSpan(100, 40).Fill(0xFF);
      return data;
    });
    yield return Case("gzip cut off", static () => _Bytes("int.mgz")[..300]);
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenVolumes_AreRefused(Func<byte[]> data)
    => Assert.That(() => FreeSurferMghReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(FreeSurferMghFile file) => Assert.That(() => FreeSurferMghWriter.ToBytes(file), Throws.ArgumentException);

    Refuses(new() { Width = 2, Height = 2, Voxels = [1] });
    Refuses(new() { Width = 0, Height = 2 });
    Refuses(new() { Width = 1, Height = 1, Voxels = [1], DataType = (FreeSurferMghDataType)9 });
    Refuses(new() { Width = 1, Height = 1, Voxels = [1], Intent = 65536 });
    Refuses(new() { Width = 1, Height = 1, Voxels = [1], Tags = [new((FreeSurferMghTagId)12, [1])] });
  }

  // ------------------------------------------------------------------------------------------
  // Detection and header
  // ------------------------------------------------------------------------------------------

  [TestCase("uchar.mgh", 8, "None", 3)]
  [TestCase("short.mgz", 16, "GZip", 6)]
  [TestCase("float.mgh", 16, "None", 6)]
  [TestCase("labels.mgh", 16, "None", 3)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int bits, string compression, int frames) {
    var data = _Bytes(name);
    var image = FreeSurferMghFile.ToRawImage(FreeSurferMghReader.FromBytes(data));
    var info = new ImageInfo(image.Width, image.Height, bits, "Grayscale", compression, frames);
    Assert.That(FreeSurferMghFile.ReadImageInfo(data), Is.EqualTo(info));
    Assert.That(image.PixelData.Length * 8, Is.EqualTo(image.Width * image.Height * bits));
    Assert.That(FreeSurferMghFile.ReadImageInfo(data.AsSpan(0, 10)), Is.Null);
    if (compression == "None")
      Assert.That(FreeSurferMghFile.ReadImageInfo(data.AsSpan(0, 64)), Is.EqualTo(info));
  }

  [Test]
  [Category("Unit")]
  public void AOneAlone_IsNoSignature() {
    var data = new byte[64];
    data[3] = 1;
    Assert.That(FreeSurferMghFile.MatchesSignature(data), Is.Null);
    Assert.That(FreeSurferMghFile.MatchesSignature(_Bytes("uchar.mgh").AsSpan(0, 20)), Is.Null);
    Assert.That(FreeSurferMghFile.MatchesSignature(_Changed("uchar.mgh", static d => d[29] = 9)), Is.Null);
    Assert.That(FreeSurferMghFile.MatchesSignature(_Gzip(new byte[400])), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("mgh");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
      foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.FreeSurferMgh))
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => FreeSurferMghReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      folder.Delete(true);
    }
  }
}
