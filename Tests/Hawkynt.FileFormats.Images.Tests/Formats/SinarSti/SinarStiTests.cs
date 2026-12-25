using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.CameraRaw.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.SinarSti.Tests;

[TestFixture]
public sealed class SinarStiTests {

  private const int _W = 8;
  private const int _H = 6;

  private static ushort[] _Frame(int shot) => Enumerable.Range(0, _W * _H).Select(i => (ushort)(100 + shot * 1000 + i * 37 % 900)).ToArray();

  private static byte[] _Bytes(ushort[] samples, bool littleEndian) {
    var bytes = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i)
      if (littleEndian)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
      else
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), samples[i]);
    return bytes;
  }

  /// <summary>A CaptureShop-shaped file: an RGB preview in IFD0, the CFA directory as IFD1 with one tile per shot.</summary>
  private static byte[] _Sti(int shots, bool littleEndian = false, ushort orientation = 1, string make = "Sinar AG", int width = _W, int height = _H) {
    var builder = new RawTiffBuilder(littleEndian);
    builder.Add()
      .Set(256, new uint[] { 2 })
      .Set(257, new uint[] { 2 })
      .Set(258, new ushort[] { 8, 8, 8 })
      .Set(259, new ushort[] { 1 })
      .Set(262, new ushort[] { 2 })
      .Set(271, make)
      .Set(272, "Sinarback eVolution 75")
      .Set(273, new RawTiffBuilder.Blob(new byte[12]))
      .Set(277, new ushort[] { 3 })
      .Set(279, new uint[] { 12 })
      .Set(50454, Encoding.ASCII.GetBytes("Gamma 1\nNeutral 1.5 1.25 1.0 0 0 0 0\nDesaturateNeutrals -1\n\0"));

    var cfa = builder.Add()
      .Set(256, new uint[] { (uint)width })
      .Set(257, new uint[] { (uint)height })
      .Set(258, new ushort[] { 16 })
      .Set(259, new ushort[] { 1 })
      .Set(262, new ushort[] { 32803 })
      .Set(274, new ushort[] { orientation })
      .Set(277, new ushort[] { 1 })
      .Set(322, new uint[] { (uint)width })
      .Set(323, new uint[] { (uint)height })
      .Set(33421, new ushort[] { 2, 2 })
      .Set(33422, new byte[] { 1, 0, 2, 1 });

    // RawTiffBuilder places one blob per entry, so the frames are laid out by hand behind the directories.
    var frames = Enumerable.Range(0, shots).Select(s => _Bytes(_Frame(s), littleEndian)).ToArray();
    var placeholder = new uint[shots];
    cfa.Set(324, placeholder);
    cfa.Set(325, Enumerable.Repeat((uint)(width * height * 2), shots).ToArray());
    var head = builder.Build();
    var file = head.Concat(frames.SelectMany(f => f)).ToArray();

    // Patch the tile offsets: find the TileOffsets entry in IFD1 and write the frame positions.
    var all = FileFormat.Dng.DngDirectory.ReadAll(file);
    var directory = all.Single(d => d.Has(324));
    var entry = _EntryOffset(file, directory.Offset, 324, littleEndian);
    var count = shots;
    var valueAt = count == 1 ? entry + 8 : (int)_Read32(file, entry + 8, littleEndian);
    for (var s = 0; s < shots; ++s)
      _Write32(file, valueAt + s * 4, (uint)(head.Length + s * frames[0].Length), littleEndian);
    return file;
  }

  private static int _EntryOffset(byte[] file, int ifd, ushort tag, bool little) {
    var count = little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(ifd));
    for (var i = 0; i < count; ++i) {
      var at = ifd + 2 + i * 12;
      var t = little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));
      if (t == tag)
        return at;
    }

    throw new InvalidOperationException("tag missing");
  }

  private static uint _Read32(byte[] data, int at, bool little) => little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));

  private static void _Write32(byte[] data, int at, uint value, bool little) {
    if (little)
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
    else
      BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), value);
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void OneShot_ReadsMosaicAndMetadata(bool littleEndian) {
    var data = _Sti(1, littleEndian);
    Assert.That(SinarStiFile.MatchesSignature(data), Is.True);
    var file = SinarStiFile.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That(file.Make, Is.EqualTo("Sinar AG"));
      Assert.That(file.Shots, Has.Count.EqualTo(1));
      Assert.That(file.Composite, Is.Null);
      Assert.That(file.Shots[0].Samples, Is.EqualTo(_Frame(0)));
      Assert.That(file.Shots[0].CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
      Assert.That(file.Shots[0].WhiteBalance, Is.EqualTo(new[] { 1.2f, 1f, 0.8f }));
      Assert.That(SinarStiFile.ImageCount(file), Is.EqualTo(1));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.SinarSti));
    });
    var image = SinarStiFile.ToRawImage(file);
    Assert.That((image.Width, image.Height), Is.EqualTo((_W, _H)));
  }

  [Test]
  [Category("Unit")]
  public void FourShot_MergesAsLibRawDoes() {
    var file = SinarStiFile.FromSpan(_Sti(4));
    var composite = file.Composite!;
    Assert.That(SinarStiFile.ImageCount(file), Is.EqualTo(5));
    for (var shot = 0; shot < 4; ++shot) {
      var frame = _Frame(shot);
      for (var row = 0; row < _H; ++row)
        for (var col = 0; col < _W; ++col) {
          var r = row - (shot >> 1 & 1);
          var c = col - (shot & 1);
          if (r < 0 || c < 0)
            continue;
          var slot = (row & 1) * 3 ^ (~col & 1);
          Assert.That(composite.Samples[(r * _W + c) * 4 + slot], Is.EqualTo(frame[row * _W + col]), $"shot {shot} row {row} col {col}");
        }
    }

    Assert.That(SinarStiFile.ToRawImage(file, 0).Width, Is.EqualTo(_W));
  }

  [Test]
  [Category("Unit")]
  public void Orientation_TurnsDevelopedPicture() {
    var file = SinarStiFile.FromSpan(_Sti(1, orientation: 6));
    var image = SinarStiFile.ToRawImage(file);
    Assert.That((image.Width, image.Height), Is.EqualTo((_H, _W)));
    Assert.That(SinarStiFile.ReadImageInfo(_Sti(1, orientation: 6))!.Value.Width, Is.EqualTo(_H));
  }

  [Test]
  [Category("Unit")]
  public void NotClaimed_OtherMake() {
    Assert.That(SinarStiFile.MatchesSignature(_Sti(1, make: "Leaf")), Is.Null);
    Assert.Throws<InvalidDataException>(() => SinarStiFile.FromSpan(_Sti(1, make: "Leaf")));
    Assert.Throws<InvalidDataException>(() => SinarStiFile.FromSpan(new byte[64]));
  }

  [Test]
  [Category("Unit")]
  public void Refuses_TruncatedAndAbsurd() {
    var data = _Sti(4);
    Assert.Throws<InvalidDataException>(() => SinarStiFile.FromSpan(data[..(data.Length - 2)]));

    // A 60000 x 60000 frame would need 6.7 GiB per shot; refused before any allocation.
    var huge = _Sti(1);
    var directory = FileFormat.Dng.DngDirectory.ReadAll(huge).Single(d => d.Has(324));
    foreach (var tag in new ushort[] { 256, 257, 322, 323 })
      _Write32(huge, _EntryOffset(huge, directory.Offset, tag, false) + 8, 60000, false);
    Assert.Throws<InvalidDataException>(() => SinarStiFile.FromSpan(huge));
  }

  [Test]
  [Category("Conformance")]
  public void OneShot_MatchesLibRaw() {
    var data = _Sti(1);
    var theirs = LibRawOracle.Unprocessed(data, ".sti");
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not decode the constructed Sinar file.");
    Assert.That(LibRawOracle.FirstDifference(SinarStiFile.FromSpan(data).Shots[0], theirs!.Value), Is.Null);
  }

  /// <summary>
  /// A real one-shot CaptureShop file (Tomatio_03.sti, 4992x6668, big-endian, turned 180°; read from
  /// STI_SAMPLES, not committed): the mosaic hashes to LibRaw 0.22.3's raw_image (little-endian words).
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void RealFile_MatchesLibRaw() {
    var folder = Environment.GetEnvironmentVariable("STI_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, "Tomatio_03.sti");
    if (path == null || !File.Exists(path))
      Assert.Ignore("Set STI_SAMPLES to a folder holding Tomatio_03.sti.");

    var data = File.ReadAllBytes(path!);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.SinarSti));
    var file = SinarStiFile.FromSpan(data);
    var shot = file.Shots.Single();
    Assert.Multiple(() => {
      Assert.That((shot.Width, shot.Height), Is.EqualTo((4992, 6668)));
      Assert.That(file.Orientation, Is.EqualTo(3));
      Assert.That(shot.WhiteBalance![0], Is.EqualTo(1.354516f).Within(1e-5));
      Assert.That(shot.WhiteBalance[2], Is.EqualTo(1.242928f).Within(1e-5));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(_Bytes(shot.Samples, true))), Is.EqualTo("7e216fba4c02dc42cec104a98888ba3e7c9b8c9af2bd052550cc2d2f9f778c90"));
    });
  }
}
