using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.LuoDat;

namespace Hawkynt.FileFormats.Video.Tests.Formats.LuoDat;

[TestFixture]
public sealed class LuoDatContainerTests {

  [Test]
  [Category("Unit")]
  public void InterleavedCamerasPreservePacketsAndMetadata() {
    var bytes = _Recording(_Record(17, 25, 0x100000002L, true, [1, 2, 3]), _Record(3, 30, -2, false, [4, 5]), _Record(17, 25, 0x100000003L, false, [6]));
    var container = LuoDatContainer.FromBytes(bytes);
    var streams = LuoDatContainer.Streams(container);
    var packets = LuoDatContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.LuoDat));
      Assert.That(streams.Select(s => s.Index), Is.EqualTo(new[] { 0, 1 }));
      Assert.That(streams.Select(s => s.Codec), Is.All.EqualTo(CodecTag.FromCharacters("avc1")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(streams[1].FrameRate, Is.EqualTo(new Rational(30, 1)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0x100000002L, -2, 0x100000003L }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.All.Null);
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
      Assert.That(LuoDatContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
      Assert.That(LuoDatContainer.ReadPackets(container, 2), Is.Empty);
      Assert.That(VideoFormatRegistry.WritableFormats.Any(e => e.Format == VideoFormat.LuoDat), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void DetectRequiresFullSignatureEvenForDatExtension() {
    var bytes = _Recording(_Record(17, 25, 0, true, [1]));
    Assert.That(LuoDatContainer.MatchesSignature(bytes.AsSpan(0, 4096)), Is.Not.True);
    var dir = Directory.CreateTempSubdirectory("luodat");
    try {
      var path = Path.Combine(dir.FullName, "recording.dat");
      File.WriteAllBytes(path, bytes);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.LuoDat));
      bytes[0x207c] = 0;
      File.WriteAllBytes(path, bytes);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.Not.EqualTo(VideoFormat.LuoDat));
      Assert.That(() => LuoDatContainer.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
      File.WriteAllBytes(path, new byte[9000]);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.Not.EqualTo(VideoFormat.LuoDat));
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void DamagedHeaderResyncsAndTruncatedTailIsDropped() {
    var first = _Record(1, 25, 1, true, [1]);
    var corrupt = _Record(2, 25, 2, true, [2]);
    BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(60), uint.MaxValue);
    var last = _Record(3, 25, 3, true, [3]);
    var truncated = _Record(4, 25, 4, true, [4, 5])[..^1];
    var container = LuoDatContainer.FromBytes(_Recording(first, corrupt, new byte[4096], last, truncated));
    Assert.That(LuoDatContainer.Streams(container), Has.Count.EqualTo(2));
    Assert.That(LuoDatContainer.ReadPackets(container).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 1, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void ZeroSizedRecordEndsWalk() {
    var container = LuoDatContainer.FromBytes(_Recording(_Record(1, 25, 1, true, [1]), _Record(1, 25, 2, false, []), _Record(2, 25, 3, true, [2])));
    Assert.That(LuoDatContainer.ReadPackets(container).Count(), Is.EqualTo(1));
  }

  private static byte[] _Recording(params byte[][] records) {
    var header = new byte[0x2000];
    "luo "u8.CopyTo(header);
    " oul"u8.CopyTo(header.AsSpan(0x1ffc));
    return header.Concat(records.SelectMany(r => r)).ToArray();
  }

  private static byte[] _Record(int channel, int fps, long pts, bool key, byte[] payload) {
    var record = new byte[128 + payload.Length];
    "liu "u8.CopyTo(record);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), channel);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(8), 320);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(12), 240);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(16), fps);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(36), key ? 1 : 0);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(44), 999);
    BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(52), pts);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(60), payload.Length);
    " uil"u8.CopyTo(record.AsSpan(124));
    payload.CopyTo(record, 128);
    return record;
  }
}
