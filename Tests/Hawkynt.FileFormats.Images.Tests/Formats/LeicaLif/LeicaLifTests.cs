using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.LeicaLif.Tests;

[TestFixture]
public sealed class LeicaLifTests {

  private static LeicaLifImage _Image(byte[] memory, LeicaLifChannel[] channels, params LeicaLifDimension[] dimensions)
    => new() { Name = "Image", Channels = channels, Dimensions = dimensions, Memory = memory };

  private static LeicaLifChannel _U8(long bytesInc = 0, int tag = 0) => new(0, 8, bytesInc, tag, "Gray");

  /// <summary>A version 1 LIF built by hand: 32-bit memory block sizes, one 3x2 8-bit image, an XZ line scan and no Y.</summary>
  private static byte[] _VersionOne(string xml, params (string Id, byte[] Data)[] blocks) {
    var output = new MemoryStream();
    var text = Encoding.Unicode.GetBytes(xml);
    var head = new byte[13];
    BinaryPrimitives.WriteUInt32LittleEndian(head, 0x70);
    BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)(text.Length + 5));
    head[8] = 0x2A;
    BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(9), (uint)xml.Length);
    output.Write(head);
    output.Write(text);
    foreach (var (id, data) in blocks) {
      var block = new byte[18];
      BinaryPrimitives.WriteUInt32LittleEndian(block, 0x70);
      block[8] = 0x2A;
      BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(9), (uint)data.Length);
      block[13] = 0x2A;
      BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(14), (uint)id.Length);
      output.Write(block);
      output.Write(Encoding.Unicode.GetBytes(id));
      output.Write(data);
    }

    return output.ToArray();
  }

  private const string _CHANNEL = "<ChannelDescription DataType=\"0\" ChannelTag=\"0\" Resolution=\"8\" NameOfMeasuredQuantity=\"\" Min=\"0\" Max=\"255\" Unit=\"\" LUTName=\"Gray\" IsLUTInverted=\"0\" BytesInc=\"0\" BitInc=\"0\"/>";

  private static string _Dim(int id, int count, int bytesInc)
    => $"<DimensionDescription DimID=\"{id}\" NumberOfElements=\"{count}\" Origin=\"0\" Length=\"1e-5\" Unit=\"m\" BitInc=\"0\" BytesInc=\"{bytesInc}\"/>";

  private static string _Header(params (string Name, string Dimensions, string Block)[] images)
    => "<LMSDataContainerHeader Version=\"1\"><Element Name=\"Project\"><Data><Experiment/></Data><Memory Size=\"0\" MemoryBlockID=\"MemBlock_0\"/><Children>"
       + string.Concat(images.Select(static i => $"<Element Name=\"{i.Name}\"><Data><Image><ImageDescription><Channels>{_CHANNEL}</Channels><Dimensions>{i.Dimensions}</Dimensions></ImageDescription></Image></Data><Memory Size=\"1\" MemoryBlockID=\"{i.Block}\"/><Children/></Element>"))
       + "</Children></Element></LMSDataContainerHeader>";

  [Test]
  public void VersionOne_HandBuilt_PlanesAndLineScan() {
    var xml = _Header(("xyz", _Dim(1, 3, 1) + _Dim(2, 2, 3) + _Dim(3, 2, 6), "MemBlock_1"), ("xz", _Dim(1, 2, 1) + _Dim(3, 3, 2), "MemBlock_2"));
    var bytes = _VersionOne(xml, ("MemBlock_0", []), ("MemBlock_1", Enumerable.Range(1, 12).Select(static i => (byte)i).ToArray()), ("MemBlock_2", [10, 11, 20, 21, 30, 31]));

    var file = LeicaLifReader.FromBytes(bytes);
    Assert.That(file.Version, Is.EqualTo(1));
    Assert.That(file.Images.Select(static i => i.Path), Is.EqualTo(new[] { "Project/xyz", "Project/xz" }));
    Assert.That(LeicaLifFile.ImageCount(file), Is.EqualTo(3));
    Assert.That(LeicaLifFile.ToRawImage(file, 1).PixelData, Is.EqualTo(new byte[] { 7, 8, 9, 10, 11, 12 }), "second Z plane");

    var line = LeicaLifFile.ToRawImage(file, 2);
    Assert.That((line.Width, line.Height), Is.EqualTo((2, 3)), "an XZ scan takes its rows from Z");
    Assert.That(line.PixelData, Is.EqualTo(new byte[] { 10, 11, 20, 21, 30, 31 }));
  }

  [Test]
  public void Detection_DoesNotStealHomeworldLif() {
    var lif = FormatRegistry.Write(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Gray8, PixelData = [1, 2, 3, 4] }, ImageFormat.LeicaLif)!;
    Assert.That(FormatRegistry.DetectFromBytes(lif), Is.EqualTo(ImageFormat.LeicaLif));
    Assert.That(LeicaLifReader.HasSignature("Lif \0\0\0\0\0\0\0\0\0\0\0\0"u8), Is.False);

    // HomeworldLif has no content detection of its own; a Leica check must simply never claim its files.
    var homeworld = FormatRegistry.Write(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgba32, PixelData = new byte[64] }, ImageFormat.HomeworldLif);
    if (homeworld != null) {
      Assert.That(LeicaLifReader.HasSignature(homeworld), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(homeworld), Is.Not.EqualTo(ImageFormat.LeicaLif));
    }
  }

  [Test]
  public void Interleaved_RgbFromChannelTags() {
    // Blue first, as LAS X stores colour: B at +0, G at +1, R at +2.
    LeicaLifChannel[] channels = [new(0, 8, 0, 3, "Blue"), new(0, 8, 1, 2, "Green"), new(0, 8, 2, 1, "Red")];
    var image = _Image([1, 2, 3, 4, 5, 6], channels, new(1, 2, 3, 0, 0, "m"), new(2, 1, 6, 0, 0, "m"));
    var file = LeicaLifReader.FromBytes(LeicaLifWriter.ToBytes(new() { Images = [image] }));
    Assert.That(file.Images[0].IsRgb, Is.True);
    var page = LeicaLifFile.ToRawImage(file);
    Assert.That((page.Format, page.PixelData), Is.EqualTo((PixelFormat.Rgb24, new byte[] { 3, 2, 1, 6, 5, 4 })));
  }

  [Test]
  public void Planar_ChannelsArePages() {
    LeicaLifChannel[] channels = [_U8(0), new(0, 12, 4, 0, "Green")];
    var memory = new byte[4 + 8];
    memory[0] = 9;
    BinaryPrimitives.WriteUInt16LittleEndian(memory.AsSpan(4), 4095);
    var image = _Image(memory, channels, new(1, 2, 1, 0, 0, "m"), new(2, 2, 2, 0, 0, "m"));
    // The 12-bit channel's own stride is two bytes a sample; mixed widths need a per-channel layout,
    // so this image keeps the 8-bit grid and the second channel reads its first sample only.
    var file = LeicaLifReader.FromBytes(LeicaLifWriter.ToBytes(new() { Images = [image] }));
    Assert.That(LeicaLifFile.ImageCount(file), Is.EqualTo(2));
    Assert.That(LeicaLifFile.ToRawImage(file, 0).PixelData[0], Is.EqualTo(9));
    var twelve = LeicaLifFile.ToRawImage(file, 1);
    Assert.That(twelve.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(twelve.PixelData), Is.EqualTo(4095), "12-bit value kept");
  }

  [TestCase(PixelFormat.Gray8)]
  [TestCase(PixelFormat.Gray16)]
  [TestCase(PixelFormat.GrayF32)]
  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgb48)]
  public void Writer_RoundTrip(PixelFormat format) {
    var length = RawImage.BytesPerPixel(format) * 5 * 3;
    var data = Enumerable.Range(0, length).Select(static i => (byte)(i * 29 + 3)).ToArray();
    if (format == PixelFormat.GrayF32)
      for (var i = 0; i < 15; ++i)
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), i * 0.25f - 1f);
    var source = new RawImage { Width = 5, Height = 3, Format = format, PixelData = data };

    var bytes = FormatRegistry.Write(source, ImageFormat.LeicaLif)!;
    var back = LeicaLifFile.ToRawImage(LeicaLifReader.FromBytes(bytes));
    Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((5, 3, format)));
    Assert.That(back.PixelData, Is.EqualTo(data));
  }

  [Test]
  public void Writer_BlockHeaderMatchesLasX() {
    var bytes = LeicaLifWriter.ToBytes(LeicaLifFile.FromRawImage(new RawImage { Width = 1, Height = 1, Format = PixelFormat.Gray8, PixelData = [7] }));
    var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(9));
    var block = 13 + length * 2;
    // "MemBlock_0" is ten characters: LAS X writes 14 + 2 * 10 in the block's 32-bit field.
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(block + 4)), Is.EqualTo(34));
    Assert.That(bytes[^1], Is.EqualTo(7));
  }

  [Test]
  public void ObjectFile_SingleImage() {
    var memory = new byte[] { 5, 6, 7, 8 };
    var xml = $"<LMSDataContainerHeader Version=\"2\"><Element Name=\"obj\"><Data><Image><ImageDescription><Channels>{_CHANNEL}</Channels><Dimensions>{_Dim(1, 2, 1)}{_Dim(2, 2, 2)}</Dimensions></ImageDescription></Image></Data><Memory Size=\"4\" MemoryBlockID=\"MemBlock_9\"/></Element></LMSDataContainerHeader>";
    var output = new MemoryStream();
    void Text(string text) {
      var head = new byte[13];
      BinaryPrimitives.WriteUInt32LittleEndian(head, 0x70);
      BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)(text.Length * 2 + 5));
      head[8] = 0x2A;
      BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(9), (uint)text.Length);
      output.Write(head);
      output.Write(Encoding.Unicode.GetBytes(text));
    }

    Text("LMS_Object_File");
    output.Write([0x2A, 2, 0, 0, 0, 0x2A, 2, 0, 0, 0, 0x2A, 4, 0, 0, 0, 0, 0, 0, 0]);
    output.Write(memory);
    Text(xml);

    var file = LeicaLifReader.FromBytes(output.ToArray());
    Assert.That(file.IsObjectFile, Is.True);
    Assert.That(LeicaLifFile.ToRawImage(file).PixelData, Is.EqualTo(memory));
  }

  [Test]
  public void ForeignTruncatedAndAbsurdInputRefused() {
    Assert.That(() => LeicaLifReader.FromBytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0]), Throws.InstanceOf<InvalidDataException>());

    var good = LeicaLifWriter.ToBytes(LeicaLifFile.FromRawImage(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Gray8, PixelData = new byte[64] }));
    for (var cut = 20; cut < good.Length; cut += 97)
      Assert.That(() => LeicaLifReader.FromBytes(good[..cut]), Throws.InstanceOf<InvalidDataException>(), $"cut at {cut}");

    // A description claiming a 100000 x 100000 image over a 64-byte block is refused before decoding.
    var huge = _VersionOne(_Header(("big", _Dim(1, 100000, 1) + _Dim(2, 100000, 64), "MemBlock_1")), ("MemBlock_0", []), ("MemBlock_1", new byte[64]));
    Assert.That(() => LeicaLifReader.FromBytes(huge), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("more memory"));

    var missing = _VersionOne(_Header(("x", _Dim(1, 2, 1), "MemBlock_7")), ("MemBlock_0", []));
    Assert.That(() => LeicaLifReader.FromBytes(missing), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("MemBlock_7"));

    var doctype = _VersionOne("<!DOCTYPE x [<!ENTITY a \"b\">]><LMSDataContainerHeader Version=\"1\"/>");
    Assert.That(() => LeicaLifReader.FromBytes(doctype), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void ReadImageInfo_ReportsFirstImage() {
    var bytes = LeicaLifWriter.ToBytes(LeicaLifFile.FromRawImage(new RawImage { Width = 6, Height = 4, Format = PixelFormat.Rgb48, PixelData = new byte[144] }));
    var info = LeicaLifFile.ReadImageInfo(bytes);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel, info.Value.ColorMode), Is.EqualTo((6, 4, 48, "RGB")));
  }
}

/// <summary>Compares this reader with liffile on public LAS X sample files, which are not committed.</summary>
/// <remarks>
/// Expected values captured with liffile 2026.2.16 (CPython 3.11, numpy 2.4): every page of every
/// image in this reader's page order (rows Y, or the first axis after X; the other axes first-listed
/// fastest; a page per channel), each page's samples hashed with SHA-256 (16 bits with the high byte first), the
/// lower-case hex digests concatenated and hashed again. The files are the readlif test artifacts
/// (<c>tests/artifacts</c>), the OME sample <c>PR2729_frameOrderCombinedScanTypes.lif</c>, and from Zenodo, with
/// liffile 2026.12.12, records 14976703 (16 bits), 23474545 (colour) and 3896128 (colour in padded rows); point
/// <c>LIF_CORPUS</c> at a folder holding them (subfolders are searched).
/// </remarks>
[TestFixture]
[Explicit("Needs LAS X sample files; set LIF_CORPUS.")]
[Category("Conformance")]
public sealed class LeicaLifCorpusTests {

  private static readonly (string File, string Image, string Geometry, int Pages, string Sha256)[] _Expected = [
    ("PR2729_frameOrderCombinedScanTypes.lif", "TileScan_001", "64x64", 48, "b03cb3f1b6a3321858c6bb93fe745976f61c66e7761b007a6e8f45a95245c887"),
    ("LeicaLASX_wavelength-sweep_example.lif", "x_y_lambdaEmi", "64x64", 20, "777533d7613f4fe9a5712673c9dcc5c9b9b6380d028114382531675fe5ed3325"),
    ("LeicaLASX_wavelength-sweep_example.lif", "x_y_lambdaExc", "64x64", 15, "5879d65d406c83be3e31b590cc6c95933f6ba8b83540b95758cbc681aa6ff9f3"),
    ("LeicaLASX_wavelength-sweep_example.lif", "x_y_z_t_lambdaEmi", "64x64", 220, "d3f6156ce063490bf55dffcb9fda9cd53a907d82206b4a2e2b2d91a7641bb70a"),
    ("new_lasx.lif", "test-im", "1024x1024", 78, "4ef3a165c95844d9b5b5fc022af8b8d66a1a9882b61a719e6cdda88504d0ab38"),
    ("xyzt-example.lif", "Series002", "1024x1024", 18, "088a5d70508a6e4fe08933938048dd35be16269d49c5d9c25a6bb829a9530cdf"),
    ("xz-example.lif", "xzt", "128x128", 40, "b546688acbe39469c44b6bfab0251a5208a0d077ae61da230610f26cadf894dd"),
    ("xz-example.lif", "xzy", "128x23", 256, "eaa08df1bea396e02b613a0d55a489daf3aa4a89b627a9a44f3c214c8d276790"),
    ("xz-example.lif", "xz", "512x512", 2, "27220b20ea180167019334ddc33963c28f41d7eeabb738e0da587fe108888be7"),
    ("Convalaria_LambdaScan.lif", "Series001", "512x512", 29, "ca1309f315d673c12c8c6957b996fffda3e42af960e4458cb3b456ceac8a3fe9"),
    ("LMD7_test_image.lif", "LMDPic__wol_11", "3072x2048", 1, "8f4438253fa13d4e78ae78317d0ea0e969df7a4bceecb237c699b2b029b8ce74"),
    ("f01_c_013_Series004.lif", "Image010Snapshot All1", "910x910", 1, "399ba9e732ea37d0e6f2f8fddba097ad26df74408822c63a97dcd5ccb5bc8f52"),
  ];

  private static IEnumerable<TestCaseData> _Files()
    => _Expected.Select(static e => e.File).Distinct().Select(static f => new TestCaseData(f).SetName("LIF corpus " + f));

  [TestCaseSource(nameof(_Files))]
  public void SamplesMatchLiffile(string name) {
    var root = Environment.GetEnvironmentVariable("LIF_CORPUS");
    if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
      Assert.Ignore("Set LIF_CORPUS to a folder holding the LAS X sample files.");
    var path = Directory.EnumerateFiles(root, name, SearchOption.AllDirectories).FirstOrDefault();
    if (path == null)
      Assert.Ignore($"{name} is not under {root}.");

    var file = LeicaLifReader.FromFile(new FileInfo(path));
    foreach (var expected in _Expected.Where(e => e.File == name)) {
      var image = file.Images.Single(i => i.Name == expected.Image);
      Assert.That($"{image.Width}x{image.Height}", Is.EqualTo(expected.Geometry), expected.Image);
      Assert.That(image.Pages, Is.EqualTo(expected.Pages), expected.Image);
      var digests = new StringBuilder();
      for (var page = 0L; page < image.Pages; ++page) {
        var raw = image.IsRgb ? LeicaLifFile.ToRawImage(image, page, -1) : LeicaLifFile.ToRawImage(image, page / image.Channels.Count, (int)(page % image.Channels.Count));
        digests.Append(Convert.ToHexStringLower(SHA256.HashData(raw.PixelData)));
      }

      Assert.That(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(digests.ToString()))), Is.EqualTo(expected.Sha256), expected.Image);
    }
  }
}
