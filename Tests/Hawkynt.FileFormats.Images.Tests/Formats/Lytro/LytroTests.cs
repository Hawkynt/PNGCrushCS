using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Lytro.Tests;

[TestFixture]
public sealed class LytroTests {

  // ---- a package builder that follows the layout the real files have ----

  private static string _Name(byte[] data) => "sha1-" + Convert.ToHexStringLower(SHA1.HashData(data));

  private static byte[] _Package(params (char Kind, byte[] Data, string? Name)[] sections) {
    using var output = new MemoryStream();
    output.Write([0x89, 0x4C, 0x46, 0x50, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 1, 0, 0, 0, 0]);
    foreach (var (kind, data, name) in sections) {
      output.Write([0x89, (byte)'L', (byte)'F', (byte)kind, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]);
      var length = new byte[4];
      BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
      output.Write(length);
      var field = new byte[80];
      Encoding.ASCII.GetBytes(name ?? _Name(data)).CopyTo(field, 0);
      output.Write(field);
      output.Write(data);
      while (output.Length % 16 != 0)
        output.WriteByte(0);
    }

    return output.ToArray();
  }

  private static byte[] _Json(string text) => Encoding.UTF8.GetBytes(text);

  private static byte[] _Metadata(int width, int height, int bits, string endianness, string upperLeft, bool illumStyle) {
    var packing = $"\"pixelPacking\": {{ \"endianness\": \"{endianness}\", \"bitsPerPixel\": {bits} }}";
    var format = "\"pixelFormat\": { \"rightShift\": 0, \"black\": { \"r\": 10, \"gr\": 11, \"gb\": 12, \"b\": 13 }, \"white\": { \"r\": 900, \"gr\": 900, \"gb\": 900, \"b\": 900 } }";
    var mosaic = $"\"mosaic\": {{ \"tile\": \"r,gr:gb,b\", \"upperLeftPixel\": \"{upperLeft}\" }}";
    var details = illumStyle ? $"{packing}, {format}, {mosaic}" : $"\"rawDetails\": {{ {format}, {packing}, {mosaic} }}";
    return _Json($"{{ \"type\": \"lightField\", \"image\": {{ \"width\": {width}, \"height\": {height}, {details}, \"color\": {{ \"whiteBalanceGain\": {{ \"r\": 1.5, \"gr\": 1, \"gb\": 1, \"b\": 1.25 }} }} }}, \"camera\": {{ \"model\": \"{(illumStyle ? "ILLUM" : "F01")}\" }} }}");
  }

  /// <summary>A camera-style package: version-1 table of contents (F01) or version-2 (Illum, LFC first, LFM last).</summary>
  private static byte[] _Camera(byte[] raw, byte[] metadata, bool illumStyle, params (string Key, byte[] Data)[] extra) {
    var priv = _Json("{ \"camera\": { \"serialNumber\": \"X\" } }");
    var refs = $"\"imageRef\": \"{_Name(raw)}\", \"metadataRef\": \"{_Name(metadata)}\", \"privateMetadataRef\": \"{_Name(priv)}\"";
    var extras = string.Join("", extra.Select(e => $", {{ \"{e.Key}\": \"{_Name(e.Data)}\", \"representation\": \"jpeg\" }}"));
    var toc = illumStyle
      ? _Json($"{{ \"thumbnails\": [ {{ \"width\": 1 }}{extras} ], \"frames\": [ {{ \"frame\": {{ {refs} }} }} ] }}")
      : _Json($"{{ \"picture\": {{ \"frameArray\": [ {{ \"frame\": {{ {refs} }} }} ], \"accelerationArray\": [ {{ \"vendorContent\": {{ \"imageArray\": [ {{ \"x\": 0 }}{extras} ] }} }} ] }} }}");

    var sections = new List<(char, byte[], string?)>();
    if (!illumStyle)
      sections.Add(('M', toc, null));
    sections.Add(('C', raw, null));
    sections.Add(('C', metadata, null));
    sections.Add(('C', priv, null));
    foreach (var (_, data) in extra)
      sections.Add(('C', data, null));
    if (illumStyle)
      sections.Add(('M', toc, null));

    return _Package([.. sections]);
  }

  // ---- unpacking vectors (LFUnpackRawBuffer.m) ----

  [Test]
  public void Unpack_12BitBigEndian() {
    var samples = new ushort[4];
    LytroReader.Unpack([0x12, 0x3A, 0xBC, 0xFF, 0xF0, 0x01], samples, 12, bigEndian: true);
    Assert.That(samples, Is.EqualTo(new ushort[] { 0x123, 0xABC, 0xFFF, 0x001 }));
  }

  [Test]
  public void Unpack_10BitLittleEndianGroups() {
    // High bytes 0x80, 0x01, 0xFF, 0x00; the fifth byte holds the low bits 01, 10, 11, 00 from the bottom up.
    var samples = new ushort[4];
    LytroReader.Unpack([0x80, 0x01, 0xFF, 0x00, 0b00_11_10_01], samples, 10, bigEndian: false);
    Assert.That(samples, Is.EqualTo(new ushort[] { 0x201, 0x006, 0x3FF, 0x000 }));
  }

  [Test]
  public void Unpack_16BitLittleEndian() {
    var samples = new ushort[2];
    LytroReader.Unpack([0x34, 0x12, 0xFF, 0x03], samples, 16, bigEndian: false);
    Assert.That(samples, Is.EqualTo(new ushort[] { 0x1234, 0x03FF }));
  }

  // ---- package walk ----

  [Test]
  public void F01Package_RawFrameMatchesMetadata() {
    var raw = new byte[4 * 2 * 3 / 2];
    raw[0] = 0x12; raw[1] = 0x3A; raw[2] = 0xBC;
    var bytes = _Camera(raw, _Metadata(4, 2, 12, "big", "b", illumStyle: false), illumStyle: false);

    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Lytro));
    var file = LytroReader.FromBytes(bytes);
    Assert.That(file.Sections, Has.Count.EqualTo(4));
    Assert.That(file.Sections.All(static s => s.HashMatches), Is.True, "every name is the SHA-1 of its payload");
    Assert.That(file.CameraModel, Is.EqualTo("F01"));
    Assert.That(file.PrivateMetadata, Does.Contain("serialNumber"));

    var sensor = file.Sensor!;
    Assert.That((sensor.Width, sensor.Height, sensor.BitsPerSample), Is.EqualTo((4, 2, 12)));
    Assert.That(sensor.Samples[..2], Is.EqualTo(new ushort[] { 0x123, 0xABC }));
    Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 2, 1, 1, 0 }), "upper-left blue: bggr, as LFReadLFP's F01 DemosaicOrder");
    Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 13, 12, 11, 10 }));
    Assert.That(sensor.WhiteLevel, Is.EqualTo(900));
    Assert.That(sensor.WhiteBalance, Is.EqualTo(new[] { 1.5f, 1f, 1.25f }));

    Assert.That(LytroFile.ImageCount(file), Is.EqualTo(1));
    var page = LytroFile.ToRawImage(file);
    Assert.That((page.Width, page.Height, page.Format), Is.EqualTo((4, 2, PixelFormat.Rgb24)));

    var info = LytroFile.ReadImageInfo(bytes);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((4, 2, 1)));
  }

  [Test]
  public void IllumPackage_TocLastAndThumbnailPage() {
    var raw = new byte[4 * 2 * 10 / 8];
    raw[0] = 0x80; raw[4] = 0b01;
    var thumbnail = FormatRegistry.Write(new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[18] }, ImageFormat.Png)!;
    var bytes = _Camera(raw, _Metadata(4, 2, 10, "little", "gr", illumStyle: true), illumStyle: true, ("imageRef", thumbnail));

    var file = LytroReader.FromBytes(bytes);
    Assert.That(file.Sections[0].Kind, Is.EqualTo('C'), "the Illum package starts with content, not the table of contents");
    Assert.That(file.Sensor!.Samples[0], Is.EqualTo(0x201));
    Assert.That(file.Sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }), "upper-left gr: grbg, as LFReadLFP's Illum DemosaicOrder");
    Assert.That(LytroFile.ImageCount(file), Is.EqualTo(2));
    var preview = LytroFile.ToRawImage(file, 1);
    Assert.That((preview.Width, preview.Height), Is.EqualTo((3, 2)));
  }

  [Test]
  public void DesktopStack_JpegPagesAndDepthTable() {
    var jpeg = FormatRegistry.Write(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] }, ImageFormat.Jpeg)!;
    var depth = new byte[20 * 20 * 4];
    BinaryPrimitives.WriteSingleLittleEndian(depth.AsSpan(4), 2.5f);
    var toc = _Json($"{{ \"picture\": {{ \"accelerationArray\": [ {{ \"vendorContent\": {{ \"depthLut\": {{ \"width\": 20, \"height\": 20, \"imageRef\": \"{_Name(depth)}\" }}, \"imageArray\": [ {{ \"representation\": \"jpeg\", \"imageRef\": \"{_Name(jpeg)}\" }} ] }} }} ] }} }}");
    var bytes = _Package(('M', toc, null), ('C', depth, null), ('C', jpeg, null));

    var file = LytroReader.FromBytes(bytes);
    Assert.That(file.Sensor, Is.Null);
    Assert.That(LytroFile.ImageCount(file), Is.EqualTo(2));
    Assert.That(LytroFile.ToRawImage(file, 0).Width, Is.EqualTo(8));
    var table = LytroFile.ToRawImage(file, 1);
    Assert.That((table.Width, table.Height, table.Format), Is.EqualTo((20, 20, PixelFormat.GrayF32)));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(table.PixelData.AsSpan(4)), Is.EqualTo(2.5f));
  }

  // ---- refusals ----

  [Test]
  public void DesktopBlockOfImages_OnePagePerMetadataEntry() {
    var block = new byte[] { 0, 0, 0, 1, 0x09, 0x10 };
    var toc = _Json($"{{ \"picture\": {{ \"accelerationArray\": [ {{ \"type\": \"com.lytro.acceleration.refocusStack\", \"vendorContent\": {{ \"blockOfImages\": {{ \"representation\": \"h264\", \"blockOfImagesRef\": \"{_Name(block)}\", \"metadataArray\": [ {{ \"width\": 16, \"height\": 16, \"lambda\": -2.5 }}, {{ \"width\": 16, \"height\": 16, \"lambda\": 3 }} ] }} }} }} ] }} }}");
    var file = LytroReader.FromBytes(_Package(('M', toc, null), ('C', block, null)));
    Assert.That(file.Stacks, Has.Count.EqualTo(1));
    Assert.That(file.Stacks[0].Type, Is.EqualTo("com.lytro.acceleration.refocusStack"));
    Assert.That(file.Stacks[0].Images.Select(i => i.Lambda), Is.EqualTo(new double?[] { -2.5, 3 }));
    Assert.That(LytroFile.ImageCount(file), Is.EqualTo(2));
    // A stream without pictures does not match its two metadata entries.
    Assert.Throws<InvalidDataException>(() => LytroFile.ToRawImage(file, 0));
  }

  [Test]
  public void Refuses_BlockOfImagesInUnknownRepresentationOrWithoutMetadata() {
    var block = new byte[] { 0, 0, 0, 1, 0x09, 0x10 };
    var other = _Json($"{{ \"picture\": {{ \"accelerationArray\": [ {{ \"vendorContent\": {{ \"blockOfImages\": {{ \"representation\": \"vp8\", \"blockOfImagesRef\": \"{_Name(block)}\", \"metadataArray\": [ {{ \"width\": 16, \"height\": 16 }} ] }} }} }} ] }} }}");
    Assert.Throws<NotSupportedException>(() => LytroReader.FromBytes(_Package(('M', other, null), ('C', block, null))));
    var empty = _Json($"{{ \"picture\": {{ \"accelerationArray\": [ {{ \"vendorContent\": {{ \"blockOfImages\": {{ \"representation\": \"h264\", \"blockOfImagesRef\": \"{_Name(block)}\" }} }} }} ] }} }}");
    Assert.Throws<InvalidDataException>(() => LytroReader.FromBytes(_Package(('M', empty, null), ('C', block, null))));
  }

  [Test]
  public void Refuses_ForeignAndTruncated() {
    Assert.Throws<InvalidDataException>(() => LytroReader.FromBytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0]));
    var raw = new byte[12];
    var bytes = _Camera(raw, _Metadata(4, 2, 12, "big", "b", illumStyle: false), illumStyle: false);
    Assert.Throws<InvalidDataException>(() => LytroReader.FromBytes(bytes[..200]));
    Assert.Throws<InvalidDataException>(() => LytroReader.FromBytes(_Package(('C', raw, null))), "no table of contents");
  }

  [Test]
  public void Refuses_RawFrameSmallerThanMetadataBeforeAllocating() {
    var raw = new byte[12];
    var bytes = _Camera(raw, _Metadata(16000, 16000, 12, "big", "b", illumStyle: false), illumStyle: false);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => LytroReader.FromBytes(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  public void Refuses_SectionLengthBeyondFile() {
    var bytes = _Package(('M', _Json("{}"), null));
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16 + 12), 0x7FFFFFF0);
    Assert.Throws<InvalidDataException>(() => LytroReader.FromBytes(bytes));
  }

  [Test]
  public void Refuses_UnknownPacking() {
    var bytes = _Camera(new byte[16], _Metadata(4, 2, 14, "big", "b", illumStyle: false), illumStyle: false);
    Assert.Throws<NotSupportedException>(() => LytroReader.FromBytes(bytes));
  }

  // ---- real files, compared against imageio (run locally only: the samples are 16 and 56 MB) ----

  /// <summary>
  /// The imageio test corpus' Guitar.lfp (F01) and Ankylosaurus_&amp;_Stegosaurus.LFR (Illum), from
  /// https://github.com/imageio/test_images, placed in the folder named by LYTRO_SAMPLES. The digests
  /// are the SHA-256 of imageio 2.x's <c>lytro-lfp</c>/<c>lytro-lfr</c> decode multiplied back by
  /// 4095/1023 and stored as little-endian uint16, row-major.
  /// </summary>
  [TestCase("Guitar.lfp", 3280, 3280, "72d3afd8151c420a7836316200b88def57de156ce88cad006dfb54aabe667dc7", 0)]
  [TestCase("Ankylosaurus_&_Stegosaurus.LFR", 7728, 5368, "f26f44527381c1187a63bd2001cf6a453b1e740284951c5bde3291892b7831ff", 1)]
  public void RealSample_MatchesImageio(string name, int width, int height, string sha256, int previews) {
    var folder = Environment.GetEnvironmentVariable("LYTRO_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, name);
    if (path == null || !File.Exists(path))
      Assert.Ignore("LYTRO_SAMPLES does not hold " + name);

    var file = LytroReader.FromFile(new FileInfo(path!));
    Assert.That(file.Sections.All(static s => s.HashMatches), Is.True);
    Assert.That((file.Sensor!.Width, file.Sensor.Height), Is.EqualTo((width, height)));
    var bytes = new byte[file.Sensor.Samples.Length * 2];
    for (var i = 0; i < file.Sensor.Samples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), file.Sensor.Samples[i]);

    Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo(sha256));
    Assert.That(file.Previews, Has.Count.EqualTo(previews));
    Assert.That(LytroFile.ImageCount(file), Is.EqualTo(1 + previews));
    var developed = LytroFile.ToRawImage(file, 0);
    Assert.That((developed.Width, developed.Height), Is.EqualTo((width, height)));
    if (previews > 0) {
      // The Illum table of contents states its thumbnail as 704x480 JPEG.
      var thumbnail = LytroFile.ToRawImage(file, 1);
      Assert.That((thumbnail.Width, thumbnail.Height), Is.EqualTo((704, 480)));
    }
  }

  /// <summary>
  /// Lytro Desktop exports from python-lfp-reader's samples folder
  /// (https://github.com/behnam/python-lfp-reader/tree/master/samples), placed in LYTRO_SAMPLES:
  /// IMG_0001-stk.lfp (Desktop 1: twelve JPEG refocus pictures and a 20x20 depth table),
  /// IMG_0002-dm.lfp (Desktop 2: 330x330 depth and confidence maps) and IMG_0002-stk.lfp (Desktop 2:
  /// a 37-picture parallax and an 11-picture refocus H.264 block, and the 330x330 depth table). The
  /// stack digests are SHA-256 of FFmpeg 9.1's decode of the extracted Annex B streams
  /// (<c>ffmpeg -i block.h264 -f rawvideo -pix_fmt yuv420p</c>), all frames concatenated.
  /// </summary>
  [TestCase("IMG_0001-stk.lfp", 12, new[] { "depthLut" }, new int[0])]
  [TestCase("IMG_0002-dm.lfp", 0, new[] { "depthMap", "confidenceMap" }, new int[0])]
  [TestCase("IMG_0002-stk.lfp", 0, new[] { "depthLut" }, new[] { 37, 11 })]
  public void RealDesktopSample_PagesAndStacksMatchFfmpeg(string name, int previews, string[] tables, int[] stacks) {
    var folder = Environment.GetEnvironmentVariable("LYTRO_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, name);
    if (path == null || !File.Exists(path))
      Assert.Ignore("LYTRO_SAMPLES does not hold " + name);

    var file = LytroReader.FromFile(new FileInfo(path!));
    Assert.That(file.Sections.All(static s => s.HashMatches), Is.True);
    Assert.That(file.Sensor, Is.Null);
    Assert.That(file.Previews, Has.Count.EqualTo(previews));
    Assert.That(file.DepthMaps.Select(d => d.Role), Is.EqualTo(tables));
    Assert.That(file.Stacks.Select(s => s.Images.Count), Is.EqualTo(stacks));
    Assert.That(LytroFile.ImageCount(file), Is.EqualTo(previews + tables.Length + stacks.Sum()));
    // The -dm table of contents states minLambda -20 and maxLambda 11.
    foreach (var map in file.DepthMaps.Where(d => d.Role == "depthMap"))
      Assert.That(map.Values, Is.All.InRange(-20f, 11f));
    for (var i = 0; i < previews; ++i)
      Assert.That((LytroFile.ToRawImage(file, i).Width, LytroFile.ToRawImage(file, i).Height), Is.EqualTo((1080, 1080)));
    if (stacks.Length == 0)
      return;

    Assert.That(file.Stacks.Select(s => s.Type), Is.EqualTo(new[] { "com.lytro.acceleration.edofParallax", "com.lytro.acceleration.refocusStack" }));
    string[] expected = ["7b8edc2f969ab18c8c8afd97cc301a15c7eb1e9150ad00dbc9b076a7cd97e983", "ec2a318df0495031bb6f99fb79b30ec33f80f2164e191d4109b682bfdf95efd4"];
    var page = previews + tables.Length;
    for (var s = 0; s < stacks.Length; ++s) {
      using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
      for (var i = 0; i < stacks[s]; ++i) {
        var frame = LytroFile.ToRawImage(file, page++);
        Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((1080, 1080, PixelFormat.Yuv420P8)));
        hash.AppendData(frame.PixelData);
      }
      Assert.That(Convert.ToHexStringLower(hash.GetHashAndReset()), Is.EqualTo(expected[s]), file.Stacks[s].Type);
    }
  }
}
