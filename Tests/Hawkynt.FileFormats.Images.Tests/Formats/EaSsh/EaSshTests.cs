using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.EaSsh.Tests;

[TestFixture]
public sealed class EaSshTests {

  // --- RefPack, streams written by hand from the opcode layout ---

  [Test]
  [Category("Unit")]
  public void RefPack_ShortCopy() {
    // 4 literals "abcd", a short copy of 8 at distance 4, a stop carrying "X".
    byte[] stream = [0x10, 0xFB, 0x00, 0x00, 0x0D, 0xE0, 0x61, 0x62, 0x63, 0x64, 0x14, 0x03, 0xFD, 0x58];
    Assert.That(Encoding.ASCII.GetString(RefPack.Decompress(stream)), Is.EqualTo("abcdabcdabcdX"));
  }

  [Test]
  [Category("Unit")]
  public void RefPack_MediumCopy_WithFourByteSize() {
    byte[] stream = [0x90, 0xFB, 0x00, 0x00, 0x00, 0x0E, 0xE0, 0x61, 0x62, 0x63, 0x64, 0x86, 0x00, 0x03, 0xFC];
    Assert.That(Encoding.ASCII.GetString(RefPack.Decompress(stream)), Is.EqualTo("abcdabcdabcdab"));
  }

  [Test]
  [Category("Unit")]
  public void RefPack_LongCopy_CarriesItsLiterals() {
    // Long copy carrying "xy", 300 bytes at distance 2.
    byte[] stream = [0x10, 0xFB, 0x00, 0x01, 0x2E, 0xC6, 0x00, 0x01, 0x27, 0x78, 0x79, 0xFC];
    var output = RefPack.Decompress(stream);
    Assert.That(output.Length, Is.EqualTo(302));
    Assert.That(output.Where((_, i) => i % 2 == 0), Is.All.EqualTo((byte)'x'));
    Assert.That(output.Where((_, i) => i % 2 == 1), Is.All.EqualTo((byte)'y'));
  }

  [Test]
  [Category("Unit")]
  public void RefPack_SkipsCompressedSizeField() {
    byte[] stream = [0x11, 0xFB, 0x00, 0x00, 0x0E, 0x00, 0x00, 0x0D, 0xE0, 0x61, 0x62, 0x63, 0x64, 0x14, 0x03, 0xFD, 0x58];
    Assert.That(Encoding.ASCII.GetString(RefPack.Decompress(stream)), Is.EqualTo("abcdabcdabcdX"));
  }

  [Test]
  [Category("Unit")]
  public void RefPack_RefusesBackReferenceBeforeStart() {
    byte[] stream = [0x10, 0xFB, 0x00, 0x00, 0x08, 0x14, 0x03, 0xFC];
    Assert.Throws<InvalidDataException>(() => RefPack.Decompress(stream));
  }

  [Test]
  [Category("Unit")]
  public void RefPack_RefusesAbsurdSizeBeforeAllocating() {
    byte[] stream = [0x90, 0xFB, 0xFF, 0xFF, 0xFF, 0xF0, 0xFC];
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => RefPack.Decompress(stream));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  // --- PS2 swizzles against ReverseBox (bartlomiejduda/ReverseBox, swizzle_ps2.py / swizzle_ps2_4bit.py) ---

  private static byte[] _Gen(int n) => [.. Enumerable.Range(0, n).Select(i => (byte)((i * 7) ^ (i >> 7) ^ (i >> 11)))];

  /// <summary>SHA-256 of ReverseBox's unswizzle of the same generated data.</summary>
  [TestCase(128, 64, "3fb9f3aa5a6cbab866612f4ce2aea3542bcfcf7e1ec524a4c33e5573960a48c3")]
  [TestCase(64, 32, "22c26a958d22ad4811289ac6c7b3e450659d221d391be054863560aa76660333")]
  [TestCase(256, 128, "caf6512d4e5ade6718cca4c454c9f8337222a3e69768f1ba09e016cc9edfe760")]
  [Category("Unit")]
  public void Unswizzle8_MatchesReverseBox(int width, int height, string sha256) {
    var output = Ps2Swizzle.Unswizzle8(_Gen(width * height), width, height);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(output)), Is.EqualTo(sha256));
    Assert.That(Ps2Swizzle.Swizzle8(output, width, height), Is.EqualTo(_Gen(width * height)));
  }

  [TestCase(128, 128, "21dc891e5a09afbc4021af02b02ad99ca52f2e6aad776bea84d48dbd3868b012")]
  [TestCase(64, 64, "ef14ebb354f8feb029a4fa1a4d8c8a62934c469b90b13e6326ec182f58a8c437")]
  [TestCase(256, 128, "911bbeac6e824a8fc57d23522db7130dd0154e9f53da5d1fcd4b83d3d67d5a16")]
  [Category("Unit")]
  public void Unswizzle4_MatchesReverseBox(int width, int height, string sha256) {
    var output = Ps2Swizzle.Unswizzle4(_Gen(width * height / 2), width, height);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(output)), Is.EqualTo(sha256));
  }

  [Test]
  [Category("Unit")]
  public void PaletteReorder_MatchesReverseBox() {
    var palette = Enumerable.Range(0, 1024).Select(i => (byte)(i % 256)).ToArray();
    var entries = Enumerable.Range(0, 256).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(palette.AsSpan(i * 4))).ToArray();
    Ps2Swizzle.ReorderPalette<uint>(entries);
    var bytes = new byte[1024];
    for (var i = 0; i < 256; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), entries[i]);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo("8d32a8a03691ac729230e6b93af26158e8cd0211bd9464a096b5086e2fae6cc6"));
  }

  // --- The container, laid out by hand from the RE wiki's description ---

  private static byte[] _Record(byte type, int width, int height, byte[] data, ushort shapeX = 0, byte[][]? attachments = null) {
    var body = new List<byte>();
    var head = new byte[16];
    head[0] = type;
    BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(4), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(6), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(12), shapeX);
    var dataLength = 16 + data.Length;
    if (attachments is { Length: > 0 }) {
      head[1] = (byte)dataLength;
      head[2] = (byte)(dataLength >> 8);
    }

    body.AddRange(head);
    body.AddRange(data);
    for (var a = 0; a < (attachments?.Length ?? 0); ++a) {
      var attachment = attachments![a];
      if (a + 1 < attachments.Length) {
        attachment[1] = (byte)attachment.Length;
        attachment[2] = (byte)(attachment.Length >> 8);
      }

      body.AddRange(attachment);
    }

    return [.. body];
  }

  private static byte[] _PaletteAttachment(uint[] rgba, bool swizzled) {
    var block = new byte[16 + rgba.Length * 4];
    block[0] = 0x21;
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), (ushort)rgba.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(6), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(8), (ushort)rgba.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(12), swizzled ? (ushort)0x2000 : (ushort)0);
    for (var i = 0; i < rgba.Length; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(16 + i * 4), rgba[i]);
    return block;
  }

  private static byte[] _Archive(params byte[][] records) {
    var header = new byte[16 + records.Length * 8];
    "SHPS"u8.CopyTo(header);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), records.Length);
    "G354"u8.CopyTo(header.AsSpan(12));
    var offset = header.Length;
    for (var i = 0; i < records.Length; ++i) {
      Encoding.ASCII.GetBytes($"im{i:D2}").CopyTo(header, 16 + i * 8);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16 + i * 8 + 4), offset);
      offset += records[i].Length;
    }

    var file = header.Concat(records.SelectMany(r => r)).ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), file.Length);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void Pal8_SwizzledWithCsm1Palette_IsDecoded() {
    const int W = 128, H = 64;
    var indices = Enumerable.Range(0, W * H).Select(i => (byte)(i % 32)).ToArray();
    var stored = Ps2Swizzle.Swizzle8(indices, W, H);
    // Palette entry n is (n, 2n, 3n, 0x80); stored in CSM1 order, entries 8-15 and 16-23 swapped.
    var linear = Enumerable.Range(0, 256).Select(n => (uint)((n & 0xFF) << 24 | (2 * n & 0xFF) << 16 | (3 * n & 0xFF) << 8 | 0x80)).ToArray();
    var csm1 = (uint[])linear.Clone();
    Ps2Swizzle.ReorderPalette<uint>(csm1);
    var file = EaSshReader.FromSpan(_Archive(_Record(0x02, W, H, stored, 0x2000, [_PaletteAttachment(csm1, true)])));
    var raw = EaSshFile.ToRawImage(file);
    Assert.That(raw.PixelData, Is.EqualTo(indices));
    Assert.That(raw.Palette![(9 * 3)..(9 * 3 + 3)], Is.EqualTo(new byte[] { 9, 18, 27 }));
    Assert.That(raw.Palette[(17 * 3)..(17 * 3 + 3)], Is.EqualTo(new byte[] { 17, 34, 51 }));
    Assert.That(raw.AlphaTable![9], Is.EqualTo(255), "GS alpha 0x80 is opaque");
  }

  [Test]
  [Category("Unit")]
  public void Pal4_UsesLowNibbleFirst() {
    var palette = Enumerable.Range(0, 16).Select(n => (uint)(n * 16 << 24 | 0x80)).ToArray();
    var file = EaSshReader.FromSpan(_Archive(_Record(0x01, 4, 1, [0x21, 0x43], 0, [_PaletteAttachment(palette, false)])));
    Assert.That(EaSshFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void Rgba8888_ScalesGsAlpha() {
    var file = EaSshReader.FromSpan(_Archive(_Record(0x05, 2, 1, [10, 20, 30, 0x80, 40, 50, 60, 0x40])));
    Assert.That(EaSshFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 10, 20, 30, 255, 40, 50, 60, 127 }));
  }

  [Test]
  [Category("Unit")]
  public void Rgba5551_And_Rgb888_AreDecoded() {
    var file = EaSshReader.FromSpan(_Archive(
      _Record(0x03, 2, 1, [0x1F, 0x80, 0xE0, 0x03]),
      _Record(0x04, 1, 1, [1, 2, 3])));
    var bgra = EaSshFile.ToRawImage(file, 0).ToBgra32();
    Assert.That(bgra, Is.EqualTo(new byte[] { 0, 0, 255, 255, 0, 255, 0, 0 }));
    Assert.That(EaSshFile.ToRawImage(file, 1).ToRgb24(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(EaSshFile.ImageCount(file), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void CompressedEntry_IsExpanded() {
    // 4x1 RGBA8888 as RefPack: 16 literals in one run, then a stop.
    byte[] pixels = [1, 2, 3, 0x80, 4, 5, 6, 0x80, 7, 8, 9, 0x80, 10, 11, 12, 0x80];
    byte[] packed = [0x10, 0xFB, 0x00, 0x00, 0x10, 0xE3, .. pixels, 0xFC];
    var file = EaSshReader.FromSpan(_Archive(_Record(0x85, 4, 1, packed)));
    Assert.That(file.Entries[0].Compressed, Is.True);
    Assert.That(EaSshFile.ToRawImage(file).PixelData[..3], Is.EqualTo(new byte[] { 1, 2, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void CompressedFile_IsExpanded() {
    var archive = _Archive(_Record(0x04, 1, 1, [7, 8, 9]));
    var packed = new List<byte> { 0x10, 0xFB, 0, 0, (byte)archive.Length };
    var literalRun = archive.Length / 4 * 4;
    for (var i = 0; i < literalRun; i += 112) {
      var n = Math.Min(112, literalRun - i);
      packed.Add((byte)(0xE0 + n / 4 - 1));
      packed.AddRange(archive.Skip(i).Take(n));
    }

    packed.Add((byte)(0xFC + archive.Length % 4));
    packed.AddRange(archive.Skip(literalRun));
    var file = EaSshReader.FromSpan([.. packed]);
    Assert.That(EaSshFile.ToRawImage(file).ToRgb24(), Is.EqualTo(new byte[] { 7, 8, 9 }));
  }

  [Test]
  [Category("Unit")]
  public void NameAndCommentAttachments_AreKept() {
    var name = new byte[16];
    name[0] = 0x70;
    "tp01"u8.CopyTo(name.AsSpan(4));
    var file = EaSshReader.FromSpan(_Archive(_Record(0x04, 1, 1, [1, 2, 3], 0, [name])));
    Assert.That(file.Entries[0].Attachments.Single().Id, Is.EqualTo(0x70));
  }

  [Test]
  [Category("Integration")]
  public void RawImage_RoundTrips() {
    var rgba = new byte[3 * 2 * 4];
    for (var i = 0; i < rgba.Length; ++i)
      rgba[i] = (byte)(i * 11);
    for (var i = 3; i < rgba.Length; i += 4)
      rgba[i] = 255;
    var image = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgba32, PixelData = rgba };
    var bytes = FormatIO.Encode<EaSshFile>(image);
    Assert.That(bytes[..4], Is.EqualTo("SHPS"u8.ToArray()));
    Assert.That(EaSshFile.ToRawImage(EaSshReader.FromSpan(bytes)).PixelData, Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReadsBackItsOwnArchive() {
    var name = new byte[16];
    name[0] = 0x70;
    var palette = Enumerable.Range(0, 16).Select(n => (uint)(n << 24 | 0x80)).ToArray();
    var original = EaSshReader.FromSpan(_Archive(_Record(0x01, 4, 1, [0x21, 0x43], 0, [_PaletteAttachment(palette, false), name])));
    var back = EaSshReader.FromSpan(EaSshWriter.ToBytes(original));
    Assert.That(back.Entries[0].Attachments.Select(a => a.Id), Is.EqualTo(new byte[] { 0x21, 0x70 }));
    Assert.That(EaSshFile.ToRawImage(back).PixelData, Is.EqualTo(EaSshFile.ToRawImage(original).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void GstType_IsRefusedByName() {
    var file = EaSshReader.FromSpan(_Archive(_Record(0x0E, 4, 4, new byte[16])));
    Assert.That(() => EaSshFile.ToRawImage(file), Throws.TypeOf<NotSupportedException>().With.Message.Contains("GST"));
  }

  [Test]
  [Category("Unit")]
  public void Type2Layout_IsRefusedByName() {
    var data = _Archive(_Record(0x05, 1, 1, [0, 0, 0, 0]));
    "ShpS"u8.CopyTo(data);
    Assert.Throws<NotSupportedException>(() => EaSshReader.FromSpan(data));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var data = _Archive(_Record(0x05, 1, 1, [0, 0, 0, 0]));
    foreach (var length in (int[])[0, 8, 16, 23, 30])
      Assert.Throws<InvalidDataException>(() => EaSshReader.FromSpan(data.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var file = EaSshReader.FromSpan(_Archive(_Record(0x05, 0xFFFF, 0xFFFF, new byte[16])));
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => EaSshFile.ToRawImage(file));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void PaletteMissing_IsRefused() {
    var file = EaSshReader.FromSpan(_Archive(_Record(0x02, 2, 1, [0, 1])));
    Assert.Throws<InvalidDataException>(() => EaSshFile.ToRawImage(file));
  }
}
