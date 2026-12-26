using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Nd2.Tests;

[TestFixture]
public sealed class Nd2Tests {

  private static Nd2File _File(int width, int height, int components, int channels, int bits, params byte[][] frames)
    => new() {
      Width = width, Height = height, Components = components, Channels = channels, BitsPerComponent = bits, SignificantBits = bits,
      RowBytes = width * components * bits / 8, Frames = frames,
    };

  [Test]
  public void ClxLite_KnownRecord() {
    // A level "SLxImageAttributes" holding uiWidth = 64 as written by NIS-Elements.
    var bytes = new Nd2ClxLite.Builder().Group("SLxImageAttributes", a => a.UInt("uiWidth", 64).Int("uiBpcInMemory", 8)).ToArray();
    Assert.That(bytes[..2], Is.EqualTo(new byte[] { 11, 19 }), "level type, 18 characters plus terminator");
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40)), Is.EqualTo(2), "item count");
    var length = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(44));
    Assert.That(bytes.Length, Is.EqualTo(length + 2 * 8), "length from the record start, then one offset per item");
    Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(length)), Is.EqualTo(52), "first item right after the 52-byte level header");

    var decoded = Nd2ClxLite.Decode(bytes);
    Assert.That(Nd2ClxLite.Find(decoded, "SLxImageAttributes", "uiWidth"), Is.EqualTo(64L));
    Assert.That(Nd2ClxLite.Find(decoded, "SLxImageAttributes", "uiBpcInMemory"), Is.EqualTo(8L));
  }

  [TestCase(PixelFormat.Gray8)]
  [TestCase(PixelFormat.Gray16)]
  [TestCase(PixelFormat.GrayF32)]
  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgb48)]
  public void Writer_RoundTrip(PixelFormat format) {
    var length = RawImage.BytesPerPixel(format) * 7 * 3;
    var data = Enumerable.Range(0, length).Select(static i => (byte)(i * 31 + 5)).ToArray();
    if (format == PixelFormat.GrayF32)
      for (var i = 0; i < 21; ++i)
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), i * 0.5f - 2f);
    var source = new RawImage { Width = 7, Height = 3, Format = format, PixelData = data };

    var bytes = FormatRegistry.Write(source, ImageFormat.Nd2)!;
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Nd2));
    var back = Nd2File.ToRawImage(Nd2Reader.FromBytes(bytes));
    Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((7, 3, format)));
    Assert.That(back.PixelData, Is.EqualTo(data));
  }

  [Test]
  public void Writer_ChunkLayoutMatchesNisElements() {
    var bytes = Nd2Writer.ToBytes(_File(4, 2, 1, 1, 8, [1, 2, 3, 4, 5, 6, 7, 8]));
    Assert.That(bytes.AsSpan(16, 32).SequenceEqual("ND2 FILE SIGNATURE CHUNK NAME01!"u8));
    Assert.That(Encoding.ASCII.GetString(bytes, 48, 6), Is.EqualTo("Ver3.0"));
    // The first frame chunk sits on the first 4 KiB boundary and its pixels on the next.
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4096)), Is.EqualTo(0x0ABECEDA));
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4100)), Is.EqualTo(4072));
    Assert.That(bytes.AsSpan(8192, 8).ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    Assert.That(bytes.AsSpan(bytes.Length - 40, 32).SequenceEqual("ND2 CHUNK MAP SIGNATURE 0000001!"u8));
  }

  [Test]
  public void Channels_PagesPerChannelAndRgbPerTriple() {
    // Two channels of one 16-bit sample, two frames: four grey pages.
    var frame0 = new byte[] { 1, 0, 2, 0, 3, 0, 4, 0 };
    var frame1 = new byte[] { 5, 0, 6, 0, 7, 0, 8, 0 };
    var file = Nd2Reader.FromBytes(Nd2Writer.ToBytes(_File(2, 1, 2, 2, 16, frame0, frame1)));
    Assert.That(Nd2File.ImageCount(file), Is.EqualTo(4));
    Assert.That(Nd2File.ToRawImage(file, 1).PixelData, Is.EqualTo(new byte[] { 0, 2, 0, 4 }), "frame 0, channel 1");
    Assert.That(Nd2File.ToRawImage(file, 2).PixelData, Is.EqualTo(new byte[] { 0, 5, 0, 7 }), "frame 1, channel 0");

    // Two channels of three 8-bit components: two RGB pages.
    var rgb = Nd2Reader.FromBytes(Nd2Writer.ToBytes(_File(1, 1, 6, 2, 8, [10, 20, 30, 40, 50, 60])));
    Assert.That(Nd2File.ImageCount(rgb), Is.EqualTo(2));
    var second = Nd2File.ToRawImage(rgb, 1);
    Assert.That((second.Format, second.PixelData), Is.EqualTo((PixelFormat.Rgb24, new byte[] { 40, 50, 60 })));
  }

  [Test]
  public void Lossless_FramesInflate() {
    var pixels = Enumerable.Range(0, 64).Select(static i => (byte)(i / 3)).SelectMany(static v => new byte[] { v, 0x0F }).ToArray();
    using var buffer = new MemoryStream();
    using (var zlib = new System.IO.Compression.ZLibStream(buffer, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(pixels);
    var compressed = new Nd2File {
      Width = 8, Height = 8, Components = 1, Channels = 1, BitsPerComponent = 16, SignificantBits = 12,
      RowBytes = 16, IsCompressed = true, Frames = [buffer.ToArray()],
    };

    var file = Nd2Reader.FromBytes(Nd2Writer.ToBytes(compressed));
    Assert.That(file.IsCompressed, Is.True);
    Assert.That(file.SignificantBits, Is.EqualTo(12));
    Assert.That(file.Frame(0), Is.EqualTo(pixels));
    Assert.That(Nd2File.ToRawImage(file).PixelData[..4], Is.EqualTo(new byte[] { 0x0F, 0, 0x0F, 0 }));

    var damaged = new Nd2File {
      Width = 8, Height = 8, Components = 1, Channels = 1, BitsPerComponent = 16, RowBytes = 16, IsCompressed = true, Frames = [[0x78, 0x9C, 1, 2, 3]],
    };
    Assert.That(() => damaged.Frame(0), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void ForeignTruncatedAndAbsurdInputRefused() {
    Assert.That(() => Nd2Reader.FromBytes(new byte[200]), Throws.InstanceOf<InvalidDataException>());

    var good = Nd2Writer.ToBytes(_File(4, 4, 1, 1, 8, new byte[16]));
    foreach (var cut in new[] { 120, 4100, 8200, good.Length - 41, good.Length - 1 })
      Assert.That(() => Nd2Reader.FromBytes(good[..cut]), Throws.InstanceOf<InvalidDataException>(), $"cut at {cut}");

    // Attributes claiming a 1048576 x 1048576 frame over a 16-byte frame chunk are refused before decoding.
    var huge = Nd2Writer.ToBytes(_File(4, 4, 1, 1, 8, new byte[16]));
    var attributes = huge.AsSpan().IndexOf(Encoding.Unicode.GetBytes("uiWidth\0"));
    BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(attributes + 16), 1 << 20);
    var height = huge.AsSpan().IndexOf(Encoding.Unicode.GetBytes("uiHeight\0"));
    BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(height + 18), 1 << 20);
    Assert.That(() => Nd2Reader.FromBytes(huge), Throws.InstanceOf<InvalidDataException>());

    // A JPEG 2000 based ND2 is refused by name.
    byte[] jp2 = [0, 0, 0, 12, (byte)'j', (byte)'P', (byte)' ', (byte)' ', 13, 10, 0x87, 10, 0, 0, 0, 0];
    Assert.That(() => Nd2Reader.FromBytes(jp2), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("JPEG 2000"));
  }

  [Test]
  public void ReadImageInfo_ReportsGeometry() {
    var info = Nd2File.ReadImageInfo(Nd2Writer.ToBytes(_File(3, 2, 3, 1, 16, new byte[36])));
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel, info.Value.ColorMode, info.Value.FrameCount), Is.EqualTo((3, 2, 48, "RGB", 1)));
  }
}

/// <summary>Compares this reader with the nd2 package on its public test files, which are not committed.</summary>
/// <remarks>
/// Expected values captured with nd2 0.12.1 (CPython 3.11, numpy 2.4): for every frame in sequence
/// order and every page of it (a page per channel, RGB for three components), the SHA-256 of the
/// page's samples (uint8 as stored, uint16 big-endian), the lower-case hex digests concatenated and
/// hashed again. The JPEG 2000 based <c>aryeh_but3_cont200-1.nd2</c> is refused by name. Point
/// <c>ND2_CORPUS</c> at a folder holding the files.
/// </remarks>
[TestFixture]
[Explicit("Needs the nd2 package's test files; set ND2_CORPUS.")]
[Category("Conformance")]
public sealed class Nd2CorpusTests {

  private static readonly (string File, string Geometry, int Pages, string Sha256)[] _Expected = [
    ("10audrosophila.nd2", "512x512", 1, "48400f7e52a644586f34483d558a59c9cb6ca81c30d3f634716146b4d2a9f7ce"),
    ("1.2audrosophila.nd2", "512x512", 1, "fc8f8546c9944acb8ca707864051e94be09a8f99618700254468f3b588686465"),
    ("5audrosophila.nd2", "512x512", 1, "6fe22717ca39bedd83c7d8f818d6d98da2f5eeac6e10e77e6c0a00cbc35fca91"),
    ("accPB_specUNMX.nd2", "256x256", 4, "2e250cfeaba8938fe5784b8636cf1f0120aa54cf02376129384fb9ea582b1f37"),
    ("bottom_to_top.nd2", "128x128", 5, "47a2b335be5df8ad689b64d601ff4471954c3dfa51a7b7cb0042d92331758495"),
    ("cluster.nd2", "38x31", 60, "36969d1c02b5a09e27fdf73575fc9fa26d8ca29aeda4492f93467af70d7a21fd"),
    ("compressed_lossless.nd2", "256x256", 2, "22ebe4de36b7329db757e9a530bf6ee8a00bdc85516f8c6b50b112a6c8889e0c"),
    ("dims_5z3t2c-jagged.nd2", "64x64", 6, "a955e4c8fd7a35df614a0877f4791fd679f7c5a06ed71a226bde875ff7b2cd21"),
    ("dims_c1y32x32.nd2", "32x32", 1, "e612faaf2c9ae777ded88ef59d9da90d7c188b50d029c8204b20936ec60bd953"),
    ("dims_c2y32x32.nd2", "32x32", 2, "f040d4b3cd970dc443e93ca2ed90aaa0412d8de21b167b276191c63401fd2dda"),
    ("dims_p1z5t3c2y32x32.nd2", "32x32", 30, "655845a37a55ef2020c9bf734a0ba9db26b402a11e53e84cc12ce5aaa82ea7e0"),
    ("dims_p2z5t3-2c4y32x32.nd2", "32x32", 200, "d4ee7131a1f79a8c570bafa6ec84aa59626b0f2a8c72d7afde78284049af6dc3"),
    ("dims_p4z5t3c2y32x32.nd2", "32x32", 120, "c359a26a7b43247df07603304a8f81969994f5cd10482ce89e37be2578dd27ec"),
    ("dims_p4z5t3c2y32x32-tile2x3.nd2", "61x90", 120, "564f827a24b76bfb106f534c8674ec56933d1af71de758e8ae4d3d05ada6fa23"),
    ("dims_p4z5t3c2y32x32-Zlambda.nd2", "32x32", 120, "4f45a98b6b32bb6c6463a6962902acfdcd1561cf15744cdb2ec46e6cd066eed4"),
    ("dims_rgb_c2x64y64.nd2", "64x64", 2, "fa7836111b447358a0d6fe7099180f5fe50ddeea42b47b95769f974f0091b5a8"),
    ("dims_rgb.nd2", "64x64", 1, "c0b46a4d17ee5ca361366f10d1ec182fc6531fc29c176a30745059f93d3b0b0e"),
    ("dims_rgb_t3p2c2z3x64y64.nd2", "32x32", 36, "da14627a8616e8a0d9eda6083e933e2a195cafe9ebb5276ac1130a7c854f7b59"),
    ("dims_snap.nd2", "32x32", 1, "6d0fa394e3f2f30131c81088a76ec6cf3c31948a0bec9e7c2a4ceb0d7d9e6a1b"),
    ("dims_t3c2y32x32.nd2", "32x32", 6, "5e7abb653840b1b86043eaafe56645b160ef43829d78872c3cacd6e5e69e6b08"),
    ("dims_t3y32x32.nd2", "32x32", 3, "2236b22cf5cd4cf3e8fc0157ef15d5fa46b70366d39a764fc99d8628022e6660"),
    ("dims_y32x32_custom_meta.nd2", "32x32", 1, "e6ca4216785c13722fb29980d5b74adfa5ff623fca624355162da65db94db8fc"),
    ("dims_z5t3c2y32x32.nd2", "32x32", 30, "14180c969e3e95c51002bb456833472f0f6f4b2f096ea0ba58d5818085afaef6"),
    ("dims_z5t3c4_0all_1firstt_2homez_3every2thomez_y32x32.nd2", "32x32", 60, "31835ea57e91d750640846dbf132047cceda179382941026cdf637b9f986f5dd"),
    ("JOBS_Platename_WellA01_ChannelWidefield_Green_Seq0000.nd2", "32x32", 5, "b87c61473ecfa0262ad077ad9a5cd809e4fd5da892e0bfa6bb8dc3b1aad3dfbc"),
    ("maxime_BF007.nd2", "164x156", 1, "90b0d4065c8324393a88ce811a7bbbe6f8ea8acd3f61fecec19fea3f27139c77"),
    ("rois.nd2", "100x100", 1, "53a618aa9299c34172073bd140381e73b564d42d09ce1122520a8c9b51c986de"),
    ("stim1001.nd2", "64x64", 7, "d3dbccf5cacbdc4070d74e8966f7a5b75cf7d8a7e6591ad2d1286643c7e3cb2f"),
    ("t3p3c3z5.nd2", "64x64", 135, "ce233186a1741475a179ad5353f9cd7669867a2749d448a4619a4f98128f876b"),
    ("top_to_bottom.nd2", "128x128", 5, "22196d1b0fdc4a58f201e34e9a661e7c466b19d1c65b07c9b85dcce278b53f74"),
    ("wellplate96_4_wells_with_jobs.nd2", "128x128", 4, "e34aed211ccf1a4f7b73f0e4a7677ceabd773e97d91ae6e117519429f8fbc122"),
    ("JOBS_Platename_WellA02_ChannelWidefield_Green_Seq0001.nd2", "32x32", 5, "a31b18b2ab7f6b58bd5a45976de765d4af8640e0e2e91efdfb128f78dca35098"),
    ("JOBS_Platename_WellB01_ChannelWidefield_Green_Seq0003.nd2", "32x32", 5, "2efd25c48ece742ecc2df75be40b7984e91e03f74ed7611adfa490a964b6a03b"),
    ("JOBS_Platename_WellB02_ChannelWidefield_Green_Seq0002.nd2", "32x32", 5, "b8f51bc40065e6f84c225ded44ea007d850cfd87f289d4e32b6e1d88926246d5"),
    ("t1t1t1p3c3z5.nd2", "64x64", 135, "d4aefd8270890a952f993927c3d086c789e4efbebb40626854e938dd6b8665c2"),
    ("t3p3z5c3.nd2", "64x64", 135, "77995b897c3e8a4518102c611f0bac9c7f24298b6524514267394b1caee62c05"),
    ("wellplate96_4_wells_without_jobs.nd2", "128x128", 4, "460f0f0a558f60fb7ebe998e4edcd5464d6a3cc03a395fdb307d5d75919e2d55"),
    ("with_binary_and_rois.nd2", "32x32", 120, "c359a26a7b43247df07603304a8f81969994f5cd10482ce89e37be2578dd27ec"),
  ];

  private static IEnumerable<TestCaseData> _Files() => _Expected.Select(static e => new TestCaseData(e.File).SetName("ND2 corpus " + e.File));

  [TestCaseSource(nameof(_Files))]
  public void SamplesMatchNd2Package(string name) {
    var root = Environment.GetEnvironmentVariable("ND2_CORPUS");
    if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
      Assert.Ignore("Set ND2_CORPUS to a folder holding the nd2 test files.");
    var path = Path.Combine(root, name);
    if (!File.Exists(path))
      Assert.Ignore($"{name} is not in {root}.");

    var expected = _Expected.Single(e => e.File == name);
    var file = Nd2Reader.FromFile(new FileInfo(path));
    Assert.That($"{file.Width}x{file.Height}", Is.EqualTo(expected.Geometry));
    Assert.That(Nd2File.ImageCount(file), Is.EqualTo(expected.Pages));
    var digests = new StringBuilder();
    for (var page = 0; page < expected.Pages; ++page)
      digests.Append(Convert.ToHexStringLower(SHA256.HashData(Nd2File.ToRawImage(file, page).PixelData)));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(digests.ToString()))), Is.EqualTo(expected.Sha256));
  }

  [Test]
  public void JpegTwoThousandSampleRefusedByName() {
    var root = Environment.GetEnvironmentVariable("ND2_CORPUS");
    var path = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "aryeh_but3_cont200-1.nd2");
    if (path == null || !File.Exists(path))
      Assert.Ignore("aryeh_but3_cont200-1.nd2 is not in ND2_CORPUS.");
    Assert.That(() => Nd2Reader.FromFile(new FileInfo(path)), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("JPEG 2000"));
  }
}
