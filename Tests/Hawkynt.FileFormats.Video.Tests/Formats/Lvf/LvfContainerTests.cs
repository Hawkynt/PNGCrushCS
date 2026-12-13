using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Lvf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lvf;

[TestFixture]
public sealed class LvfContainerTests {

  private static void _U32(Stream stream, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    stream.Write(bytes);
  }

  private static void _Chunk(Stream stream, ReadOnlySpan<byte> id, ReadOnlySpan<byte> body) {
    stream.Write(id);
    _U32(stream, (uint)body.Length);
    stream.Write(body);
  }

  private static MemoryStream _Header(bool audio = true) {
    var stream = new MemoryStream();
    stream.Write("LVFF"u8);
    stream.Position = 16;
    _U32(stream, audio ? 2u : 1u);
    stream.Position = 1032;
    var video = new byte[20];
    BinaryPrimitives.WriteUInt32LittleEndian(video.AsSpan(4), 320);
    BinaryPrimitives.WriteUInt32LittleEndian(video.AsSpan(8), 240);
    "H264"u8.CopyTo(video.AsSpan(16));
    _Chunk(stream, "00fm"u8, video);
    if (audio) {
      var sound = new byte[15];
      BinaryPrimitives.WriteUInt16LittleEndian(sound, 6);
      BinaryPrimitives.WriteUInt16LittleEndian(sound.AsSpan(2), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(sound.AsSpan(4), 8000);
      sound[14] = 8;
      _Chunk(stream, "01fm"u8, sound);
    }
    stream.SetLength(2056);
    stream.Position = 2056;
    return stream;
  }

  private static void _Packet(Stream stream, ReadOnlySpan<byte> id, uint pts, uint flags, params byte[] payload) {
    stream.Write(id);
    _U32(stream, (uint)payload.Length + 8);
    _U32(stream, pts);
    _U32(stream, flags);
    stream.Write(payload);
  }

  [Test]
  [Category("Unit")]
  public void DeclaredStreamsAndInterleavedPackets_AreExposedWithoutDecoding() {
    using var file = _Header();
    _Packet(file, "00dc"u8, 42, 0x1000, 0, 0, 1, 0x65, 0xab);
    _Chunk(file, "JUNK"u8, [1, 2, 3]);
    _Packet(file, "01wb"u8, 43, 0, 0x11, 0x22, 0x33);
    _Packet(file, "00dc"u8, uint.MaxValue, 0x10, 0xde, 0xad);
    var bytes = file.ToArray();
    Assert.That(LvfContainer.MatchesSignature(bytes), Is.True);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Lvf));
    var container = LvfContainer.FromBytes(bytes);
    var streams = LvfContainer.Streams(container);
    var packets = LvfContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("H264")));
      Assert.That((streams[0].Width, streams[0].Height), Is.EqualTo((320, 240)));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag(6)));
      Assert.That((streams[1].Channels, streams[1].SampleRate, streams[1].BitsPerSample), Is.EqualTo((1, 8000, 8)));
      Assert.That(streams.All(s => s.TimeBase == new Rational(1, 1000)), Is.True);
      Assert.That(streams[0].FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 42, 43, uint.MaxValue }));
      Assert.That(packets.All(p => p.DecodeTimestamp == null), Is.True);
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [0, 0, 1, 0x65, 0xab], [0x11, 0x22, 0x33], [0xde, 0xad] }));
      Assert.That(LvfContainer.ReadPackets(container, 1).Single(), Is.EqualTo(packets[1]));
      Assert.That(LvfContainer.ReadPackets(container), Is.EqualTo(packets));
      Assert.That(LvfContainer.Metadata(container).Streams, Has.Count.EqualTo(2));
      Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Name == "Lvf"), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void UnknownVideoTag_IsPreserved() {
    using var file = _Header(false);
    _Packet(file, "00dc"u8, 5, 0, 7);
    var bytes = file.ToArray();
    "ZZZZ"u8.CopyTo(bytes.AsSpan(1056));
    var container = LvfContainer.FromBytes(bytes);
    Assert.That(LvfContainer.Streams(container).Single().Codec, Is.EqualTo(CodecTag.FromCharacters("ZZZZ")));
    Assert.That(LvfContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(new byte[] { 7 }));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedBlockAndImpossibleSize_ResynchroniseAndTruncatedTailIsNotEmitted() {
    using var file = _Header(false);
    _Packet(file, "00dc"u8, 0, 0x1000, 1);
    file.Write(new byte[4096]);
    file.Write("00dc"u8);
    _U32(file, 0x80000000);
    _Packet(file, "00dc"u8, 80, 0x1000, 2, 3);
    file.Write("00dc"u8);
    _U32(file, 100);
    _U32(file, 120);
    var packets = LvfContainer.ReadPackets(LvfContainer.FromBytes(file.ToArray())).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 80 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 2, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void EndMarker_StopsEvenIfAnotherPacketFollows() {
    using var file = _Header(false);
    _Packet(file, "00dc"u8, 0, 0, 1);
    file.Write("00dc"u8);
    _U32(file, uint.MaxValue);
    _Packet(file, "00dc"u8, 1, 0, 2);
    Assert.That(LvfContainer.ReadPackets(LvfContainer.FromBytes(file.ToArray())).Count(), Is.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void BadHeadersAndUnknownStreamLayouts_AreRejected() {
    Assert.That(LvfContainer.MatchesSignature(new byte[2056]), Is.Not.True);
    Assert.That(() => LvfContainer.FromBytes(new byte[2056]), Throws.TypeOf<InvalidDataException>());
    using var file = _Header(false);
    var bytes = file.ToArray();
    Assert.That(() => LvfContainer.FromSpan(bytes.AsSpan(0, 1040)), Throws.TypeOf<InvalidDataException>());
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 0);
    Assert.That(LvfContainer.MatchesSignature(bytes), Is.Not.True);
    Assert.That(() => LvfContainer.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 3);
    Assert.That(() => LvfContainer.FromBytes(bytes), Throws.TypeOf<NotSupportedException>());
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(1036), uint.MaxValue);
    Assert.That(() => LvfContainer.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
  }
}
