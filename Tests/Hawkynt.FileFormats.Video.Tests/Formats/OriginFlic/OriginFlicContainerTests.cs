using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.OriginFlic.Tests;

[TestFixture]
public sealed class OriginFlicContainerTests {

  [TestCase("INTR")]
  [TestCase("ENDG")]
  [Category("Unit")]
  public void NamedAnimationsAndOpaqueObjectsKeepTheirOwnStreams(string type) {
    var first = _Flic(2, 3, 7);
    var second = _Flic(4, 5, 14);
    var data = _Form(type, _Object("FLIC", "first", first), _Object("FONT", "font", [1, 2, 3]), _Object("FLIC", "second", second));
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.OriginFlic));
    var streams = VideoFormatRegistry.ReadStreams(data);
    Assert.That(streams.Count, Is.EqualTo(3));
    Assert.That(streams.Select(s => s.Name), Is.EqualTo(new[] { "first", "font", "second" }));
    Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Data, MediaStreamKind.Video }));
    Assert.That(streams[0].Width, Is.EqualTo(2));
    Assert.That(streams[2].Height, Is.EqualTo(5));
    Assert.That(streams[1].Codec.ToString(), Is.EqualTo("FONT"));
    Assert.That(streams[2].TimeBase, Is.EqualTo(new Rational(1, 70)));
    var packets = VideoFormatRegistry.ReadPackets(data).ToArray();
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 1, 2, 2 }));
    Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(packets[2].PresentationTimestamp, Is.Null);
    Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(7));
    Assert.That(packets[3].PresentationTimestamp, Is.Zero);
    Assert.That(packets[4].PresentationTimestamp, Is.EqualTo(14));
    Assert.That(VideoFormatRegistry.ReadPackets(data, 2).Count(), Is.EqualTo(2));
    Assert.That(VideoFormatRegistry.DecodeFrames(data, 2).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void WrongFormOrFirstObjectTypeDoesNotMatch() {
    var animation = _Object("FLIC", "first", _Flic(2, 2, 7));
    Assert.That(OriginFlicContainer.MatchesSignature(_Form("ANIM", animation)), Is.False);
    animation[0] ^= 1;
    Assert.That(OriginFlicContainer.MatchesSignature(_Form("INTR", animation)), Is.False);
  }

  [TestCase("form")]
  [TestCase("object")]
  [TestCase("name")]
  [TestCase("pad")]
  [Category("Unit")]
  public void InvalidBoundariesAreRefused(string damage) {
    var animation = _Object("FLIC", "first", _Flic(2, 2, 7));
    var resource = _Object("FONT", "font", [1, 2, 3]);
    var data = _Form("INTR", animation, resource);
    switch (damage) {
      case "form": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), uint.MaxValue); break;
      case "object": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), uint.MaxValue); break;
      case "name": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), 7); break;
      case "pad":
        Array.Resize(ref data, data.Length - 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)(data.Length - 8));
        break;
    }
    Assert.Throws<InvalidDataException>(() => OriginFlicContainer.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedInnerFrameIsReportedAfterTheCompleteFrame() {
    var flic = _Flic(2, 2, 7);
    Array.Resize(ref flic, flic.Length - 1);
    var archive = OriginFlicContainer.FromBytes(_Form("ENDG", _Object("FLIC", "first", flic)));
    using var packets = OriginFlicContainer.ReadPackets(archive).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase("INTR")]
  [TestCase("ENDG")]
  [Category("Unit")]
  public void GivenCompleteObjects_WhenPacked_ThenTheArchiveIsByteExact(string formType) {
    var fli = _Flic(320, 200, 7);
    Array.Resize(ref fli, fli.Length + 22);
    fli.AsSpan(128, 22).CopyTo(fli.AsSpan(172));
    BinaryPrimitives.WriteUInt32LittleEndian(fli, (uint)fli.Length);
    var animation = _Object("FLIC", "fli", fli);
    animation[15] = 0x80;
    var font = _Object("FONT", "font", [1, 2, 3]);
    font[^1] = 0xAA;
    var data = _Form(formType, animation, font);
    var archive = OriginFlicContainer.FromBytes(data);

    Assert.That(archive.FormType, Is.EqualTo(CodecTag.FromCharacters(formType)));
    Assert.That(OriginFlicWriter.Pack(archive.FormType, archive.Objects), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void GivenMixedNativeClocksAndAResource_WhenMuxed_ThenEveryStreamKeepsItsDialectAndPackets() {
    var af11 = _Flic(320, 200, 7);
    var af12 = _Flic(4, 5, 37);
    BinaryPrimitives.WriteUInt16LittleEndian(af12.AsSpan(4), 0xAF12);
    BinaryPrimitives.WriteUInt16LittleEndian(af12.AsSpan(12), 16);
    var data = _Form("ENDG", _Object("FLIC", "intro001", af11), _Object("VOCF", "speech", [0, 0xFF, 3]),
      _Object("FLIC", "outro001", af12));
    var streams = VideoFormatRegistry.ReadStreams(data);
    var packets = VideoFormatRegistry.ReadPackets(data).ToArray();

    var written = VideoFormatRegistry.Mux(VideoFormat.OriginFlic, streams, packets, VideoFormatRegistry.ReadMetadata(data));
    var archive = OriginFlicContainer.FromBytes(written);
    var stored = VideoFormatRegistry.ReadStreams(written);
    var unpacked = VideoFormatRegistry.ReadPackets(written).ToArray();

    Assert.That(archive.FormType, Is.EqualTo(CodecTag.FromCharacters("ENDG")));
    Assert.That(archive.Objects.Select(o => o.Tag.ToString()), Is.EqualTo(new[] { "FLIC", "VOCF", "FLIC" }));
    Assert.That(stored.Select(s => (s.Name, s.Codec, s.TimeBase, s.FrameRate, s.BitsPerPixel)),
      Is.EqualTo(streams.Select(s => (s.Name, s.Codec, s.TimeBase, s.FrameRate, s.BitsPerPixel))));
    Assert.That(unpacked.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Duration)),
      Is.EqualTo(packets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Duration))));
    Assert.That(unpacked.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(archive.Objects[0].Payload.Span[4..]), Is.EqualTo(0xAF11));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(archive.Objects[2].Payload.Span[4..]), Is.EqualTo(0xAF12));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(archive.Objects[2].Payload.Span[12..]), Is.EqualTo(16));
    Assert.That(archive.Objects[1].AlignmentByte, Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void GivenAResourceWithNoPacket_WhenMuxed_ThenTheArchiveIsRejected() {
    var data = _Form("INTR", _Object("FLIC", "first", _Flic(320, 200, 7)), _Object("FONT", "font", [1]));
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.Mux(VideoFormat.OriginFlic,
      VideoFormatRegistry.ReadStreams(data), VideoFormatRegistry.ReadPackets(data, 0)));
  }

  [TestCase("INTR")]
  [TestCase("ENDG")]
  [Category("Conformance")]
  public void FreshNamedAnimationsDecodeWithNaGameTool(string formType) => VerifyWithNaGameTool(formType);

  internal static void VerifyWithNaGameTool(string formType) {
    var streams = new MediaStreamInfo[] {
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLIC"),
        Width = 320, Height = 200, BitsPerPixel = 8, TimeBase = new(1, 70), FrameRate = new(10, 1), Name = "red" },
      new() { Index = 1, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLIC"),
        Width = 320, Height = 200, BitsPerPixel = 8, TimeBase = new(1, 70), FrameRate = new(10, 1), Name = "green" },
      new() { Index = 2, Kind = MediaStreamKind.Data, Codec = CodecTag.FromCharacters("FONT"), Name = "font" },
    };
    var writer = OriginFlicWriter.Create(CodecTag.FromCharacters(formType), streams);
    writer.WritePacket(new(0, _IndexedPicture(63, 0), Duration: 7));
    writer.WritePacket(new(1, _IndexedPicture(0, 63), Duration: 7));
    writer.WritePacket(new(2, new byte[] { 1, 2, 3 }));

    var pictures = NaGameToolOracle.DecodePictures(writer.Finish(), ".dat", "origin-fli", 320, 200, 2);
    var expected = new byte[320 * 200 * 3 * 2];
    for (var i = 0; i < 320 * 200 * 3; i += 3) {
      expected[i] = 255;
      expected[320 * 200 * 3 + i + 1] = 255;
    }

    Assert.That(pictures, Is.EqualTo(expected));
  }

  private static byte[] _IndexedPicture(byte red, byte green) {
    var picture = new byte[320 * 200 + 19];
    new byte[] { 13, 0, 0, 0, 11, 0, 1, 0, 1, 1, red, green, 0 }.CopyTo(picture, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(13), 320 * 200 + 6);
    BinaryPrimitives.WriteUInt16LittleEndian(picture.AsSpan(17), 16);
    picture.AsSpan(19).Fill(1);
    return picture;
  }

  private static byte[] _Flic(ushort width, ushort height, ushort speed) {
    var bytes = new byte[128 + 44];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 0xAF11);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), width);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), height);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), speed);
    for (var at = 128; at < bytes.Length; at += 22) {
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), 22);
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 4), 0xF1FA);
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 6), 1);
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 16), 6);
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 20), 13);
    }
    return bytes;
  }

  private static byte[] _Object(string type, string name, byte[] payload) {
    var size = 8 + payload.Length;
    var bytes = new byte[8 + size + (size & 1)];
    System.Text.Encoding.ASCII.GetBytes(type).CopyTo(bytes, 0);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)size);
    System.Text.Encoding.ASCII.GetBytes(name).CopyTo(bytes, 8);
    payload.CopyTo(bytes, 16);
    return bytes;
  }

  private static byte[] _Form(string type, params byte[][] objects) {
    var bytes = new byte[12 + objects.Sum(o => o.Length)];
    "FORM"u8.CopyTo(bytes);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
    System.Text.Encoding.ASCII.GetBytes(type).CopyTo(bytes, 8);
    var offset = 12;
    foreach (var obj in objects) {
      obj.CopyTo(bytes, offset);
      offset += obj.Length;
    }
    return bytes;
  }
}
