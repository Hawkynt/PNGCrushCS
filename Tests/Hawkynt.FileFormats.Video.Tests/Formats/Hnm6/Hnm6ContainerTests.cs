using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Hnm6;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hnm6;

[TestFixture]
public sealed class Hnm6ContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenPaddedVideoAndAudio_WhenDemuxed_ThenFramingAndTimingArePreserved() {
    var file = _File(false);
    var container = Hnm6Container.FromBytes(file);
    var streams = Hnm6Container.Streams(container);
    var packets = Hnm6Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Hnm6));
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("hnm6")));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[0].Height, Is.EqualTo(8));
      Assert.That(streams[0].BitsPerPixel, Is.EqualTo(16));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(15, 1)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(packets[1].IsKeyFrame, Is.True);
      Assert.That(packets[2].IsKeyFrame, Is.True);
      Assert.That(Hnm6Container.ReadPackets(container, 1).Count(), Is.EqualTo(2));
    });
    file[0] ^= 1;
    Assert.That(Hnm6Container.MatchesSignature(file), Is.Not.True);
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenDemuxedPackets_WhenRemuxed_ThenPayloadAndFramingSurvive(bool riverworld) {
    var file = _File(riverworld);
    var container = Hnm6Container.FromBytes(file);
    var packets = Hnm6Container.ReadPackets(container).ToArray();
    var remuxed = VideoIO.Mux<Hnm6Writer>(Hnm6Container.Streams(container), packets, Hnm6Container.Metadata(container));
    Assert.That(remuxed, Is.EqualTo(file));
    var second = Hnm6Container.ReadPackets(Hnm6Container.FromBytes(remuxed)).ToArray();
    Assert.That(second.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    Assert.That(second.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(packets.Select(p => p.ContainerPrivateData.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void GivenRiverworldHeader_WhenDemuxed_ThenSeparateSoundIsNotVideoOrAssumedPcm() {
    var container = Hnm6Container.FromBytes(_File(true));
    var streams = Hnm6Container.Streams(container);
    var packets = Hnm6Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[1].CodecId, Is.EqualTo("hnm6-soun"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(16));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 7, 8, 9 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondGroup_WhenWalked_ThenFirstGroupSurvives() {
    var file = _File(false);
    var container = Hnm6Container.FromBytes(file[..^2]);
    using var packets = Hnm6Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenUnknownMember_WhenWalked_ThenItIsRefused() {
    var file = _File(false);
    "ZZ"u8.CopyTo(file.AsSpan(72));
    var container = Hnm6Container.FromBytes(file);
    Assert.That(Assert.Throws<NotSupportedException>(() => Hnm6Container.ReadPackets(container).ToArray())!.Message, Does.Contain("ZZ"));
  }

  [Test]
  [Category("Unit")]
  public void GivenApcHeaderAndIncorrectSoundFlags_WhenProbed_ThenApcGeometryWins() {
    var header = _File(false)[..64];
    header[6] = 0;
    var apc = new byte[35];
    "CRYO_APC1.20"u8.CopyTo(apc);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(16), 44100);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(28), 1);
    using var file = new MemoryStream();
    file.Write(header);
    _Group(file, _Member("AA"u8, apc), _Member("IV"u8, new byte[24]));
    var container = Hnm6Container.FromBytes(file.ToArray());
    var audio = Hnm6Container.Streams(container)[1];
    Assert.Multiple(() => {
      Assert.That(audio.SampleRate, Is.EqualTo(44100));
      Assert.That(audio.Channels, Is.EqualTo(2));
      Assert.That(Hnm6Container.ReadPackets(container).Last().IsKeyFrame, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenSoundHintWithoutAudioMembers_WhenProbed_ThenNoAudioStreamIsInvented() {
    var header = _File(false)[..64];
    using var file = new MemoryStream();
    file.Write(header);
    _Group(file, _Member("IX"u8, new byte[24]));
    file.Write(new byte[4]);
    var container = Hnm6Container.FromBytes(file.ToArray());
    Assert.That(Hnm6Container.Streams(container), Has.Count.EqualTo(1));
    Assert.That(Hnm6Container.ReadPackets(container).Count(), Is.EqualTo(1));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenExplicitEndMarker_WhenRemuxed_ThenItIsPreserved(bool riverworld) {
    var file = _File(riverworld);
    Array.Resize(ref file, file.Length + 4);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)file.Length);
    var container = Hnm6Container.FromBytes(file);
    Assert.That(Hnm6Container.Streams(container)[0].ContainerPrivateData.Length, Is.EqualTo(riverworld ? 132 : 68));
    Assert.That(VideoIO.Mux<Hnm6Writer>(Hnm6Container.Streams(container), Hnm6Container.ReadPackets(container)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenZeroBytesAtEndOfPicture_WhenRemuxed_ThenNoEndMarkerIsInvented() {
    var header = _File(false)[..64];
    header[6] = 0;
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 1);
    using var file = new MemoryStream();
    file.Write(header);
    _Group(file, _Member("IX"u8, new byte[24]));
    var bytes = file.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)bytes.Length);
    var container = Hnm6Container.FromBytes(bytes);
    Assert.That(Hnm6Container.Streams(container)[0].ContainerPrivateData.Length, Is.EqualTo(64));
    Assert.That(VideoIO.Mux<Hnm6Writer>(Hnm6Container.Streams(container), Hnm6Container.ReadPackets(container)), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioOnlyGroup_WhenRemuxed_ThenOnlyPicturesContributeToFrameCount() {
    var header = _File(false)[..64];
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 1);
    using var file = new MemoryStream();
    file.Write(header);
    _Group(file, _Member("AA"u8, [1, 2, 3]));
    _Group(file, _Member("IX"u8, new byte[24]), _Member("BB"u8, [4, 5]));
    var bytes = file.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)bytes.Length);
    var container = Hnm6Container.FromBytes(bytes);
    Assert.That(VideoIO.Mux<Hnm6Writer>(Hnm6Container.Streams(container), Hnm6Container.ReadPackets(container)), Is.EqualTo(bytes));
  }

  private static byte[] _File(bool riverworld) {
    var header = new byte[riverworld ? 128 : 64];
    "HNM6"u8.CopyTo(header);
    header[6] = riverworld ? (byte)0 : (byte)0xA1;
    header[7] = 16;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 2);
    "-Copyright CRYO-"u8.CopyTo(header.AsSpan(48));
    if (riverworld) {
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(64), 22050);
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), 16);
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72), 2);
      "HNMS 1.1 by SARRET Hubert"u8.CopyTo(header.AsSpan(84));
    }

    var first = new byte[25];
    BinaryPrimitives.WriteInt32LittleEndian(first, -50);
    var second = new byte[24];
    BinaryPrimitives.WriteInt32LittleEndian(second, 50);
    using var file = new MemoryStream();
    file.Write(header);
    if (riverworld) {
      _Group(file, _Member("IX"u8, first));
      _Sound(file, [7, 8, 9]);
      _Group(file, _Member("IW"u8, second));
      _Sound(file, [10, 11]);
    } else {
      _Group(file, _Member("AA"u8, [1, 2, 3]), _Member("IX"u8, first));
      _Group(file, _Member("IW"u8, second), _Member("BB"u8, [4, 5]));
    }

    var result = file.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), (uint)result.Length);
    return result;
  }

  private static byte[] _Member(ReadOnlySpan<byte> id, byte[] payload) {
    var size = 8 + payload.Length;
    var result = new byte[(size + 3) & ~3];
    BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)size);
    id.CopyTo(result.AsSpan(4));
    result[6] = 0x7B;
    payload.CopyTo(result, 8);
    result.AsSpan(size).Fill(0xCC);
    return result;
  }

  private static void _Group(Stream file, params byte[][] members) {
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(4 + members.Sum(m => m.Length)) | 0x01000000);
    file.Write(size);
    foreach (var member in members)
      file.Write(member);
  }

  private static void _Sound(Stream file, byte[] payload) {
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(8 + payload.Length));
    file.Write("SOUN"u8);
    file.Write(size);
    file.Write(payload);
  }
}
