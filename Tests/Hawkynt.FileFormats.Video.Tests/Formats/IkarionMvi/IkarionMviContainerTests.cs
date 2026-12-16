using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.IkarionMvi;

namespace Hawkynt.FileFormats.Video.Tests;

[TestFixture]
public sealed class IkarionMviContainerTests {

  [TestCase(0x302)]
  [TestCase(0x310)]
  [Category("Unit")]
  public void Mvi1WalkPreservesFlagsAndVariableLengthFrames(int version) {
    var frame = new byte[128];
    frame[0] = 8; // Palette update.
    frame[^1] = 42;
    var file = _Mvi1(version, [0x80, 1, 2], [.. frame, 4, 99]);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.IkarionMvi));
    var container = IkarionMviContainer.FromBytes(file);
    var stream = IkarionMviContainer.Streams(container).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("mvi1")));
    Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
    var packets = IkarionMviContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { frame, [4, 99] }));
    Assert.That(IkarionMviContainer.ReadPackets(container, 1), Is.Empty);
    Assert.That(IkarionMviContainer.ReadPackets(container).Count(), Is.EqualTo(2));
    file[0] ^= 1;
    Assert.That(IkarionMviContainer.MatchesSignature(file), Is.Not.EqualTo(true));
  }

  [Test]
  [Category("Unit")]
  public void Mvi2WalkPreservesRecordsAndTiming() {
    var file = _Mvi2();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.IkarionMvi));
    var container = IkarionMviContainer.FromBytes(file);
    var stream = IkarionMviContainer.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("mvi2")));
      Assert.That(stream.Width, Is.EqualTo(128));
      Assert.That(stream.Height, Is.EqualTo(64));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(40, 1000)));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(1000, 40)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
    });
    var packets = IkarionMviContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [0, 7], [1, 8, 9] }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.All(p => !p.IsKeyFrame), Is.True);
    });
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.IkarionMvi)!.Mux, Is.Null);
    file[12] = 6;
    Assert.That(IkarionMviContainer.MatchesSignature(file), Is.Not.EqualTo(true));
  }

  [TestCase(0x302)]
  [TestCase(0x310)]
  [Category("Unit")]
  public void TruncatedMvi1RetainsFirstCompleteRecord(int version) {
    var container = IkarionMviContainer.FromBytes(_Mvi1(version, [2, 4], [4, 42, 4]));
    using var packets = IkarionMviContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 4, 42 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void TruncatedMvi2RetainsFirstCompleteRecord() {
    var container = IkarionMviContainer.FromBytes(_Mvi2()[..^1]);
    using var packets = IkarionMviContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
    Assert.Throws<InvalidDataException>(() => IkarionMviContainer.FromBytes(_Mvi2()[..20]));
  }

  [TestCase(0x302)]
  [TestCase(0x310)]
  [Category("Unit")]
  public void InvalidSizeTablesAndUnsupportedAudioAreRefused(int version) {
    var broken = IkarionMviContainer.FromBytes(_Mvi1(version, [0x80], []));
    Assert.Throws<InvalidDataException>(() => IkarionMviContainer.ReadPackets(broken).ToArray());
    var audio = _Mvi1(version, [2, 2], [1, 2, 0, 3]);
    audio[10] = 1;
    Assert.Throws<NotSupportedException>(() => IkarionMviContainer.ReadPackets(IkarionMviContainer.FromBytes(audio)).ToArray());
  }

  private static byte[] _Mvi1(int version, byte[] table, byte[] frames) {
    var file = new byte[(version == 0x310 ? 16 : 14) + table.Length + frames.Length];
    "VR6MVI"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(6), (ushort)version);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 2);
    var at = version == 0x310 ? 14 : 12;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)table.Length);
    table.CopyTo(file, at + 2);
    frames.CopyTo(file, at + 2 + table.Length);
    return file;
  }

  private static byte[] _Mvi2() {
    byte[] file = [.. "MVI2"u8, 1, 1, 2, 0, 40, 0, 2, 1, 5, 5, 5, 12, 2, 2,
      2, 0, 0, 0, 3, 0, 0, 0, 0, 7, 1, 8, 9];
    return file;
  }
}
