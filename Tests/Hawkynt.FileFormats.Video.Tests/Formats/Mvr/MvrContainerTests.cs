using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mvr;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mvr;

[TestFixture]
public sealed class MvrContainerTests {

  private const int _FIRST = 536;
  private static readonly byte[] _gop = [0, 0, 1, 0x67, 0x80, 0, 0, 1, 0x68, 0x80, 0, 0, 1, 0x65, 0x80, 0, 0, 1, 0x41, 0x80];
  private static int _Second => _FIRST + 16 + _gop.Length;

  private static void _Put(byte[] bytes, int at, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);

  private static byte[] _File() {
    var bytes = new byte[_Second + 16 + _gop.Length];
    _Put(bytes, 0, 4);
    _Put(bytes, 4, 320);
    _Put(bytes, 8, 240);
    BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0x28), 1700000000000);
    _Put(bytes, 0x30, 2000);
    _Put(bytes, 0x34, 24);
    _Put(bytes, 0x38, 3);
    _Put(bytes, 0x3c, 2);
    _Put(bytes, 512, 10);
    _Put(bytes, 516, _FIRST);
    _Put(bytes, 520, 1010);
    _Put(bytes, 524, (uint)_Second);
    _gop.CopyTo(bytes, _FIRST + 16);
    _gop.CopyTo(bytes, _Second + 16);
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void HeaderIndexAndOpaqueGopsAreReadWithoutInventingTiming() {
    var bytes = _File();
    var container = MvrContainer.FromBytes(bytes);
    var stream = MvrContainer.Streams(container).Single();
    var metadata = MvrContainer.Metadata(container);
    var chunks = MvrContainer.ReadChunks(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Mvr));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("avc1")));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(240));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(stream.FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.DeclaredFrameCount, Is.Null);
      Assert.That(metadata.CreationTime, Is.EqualTo(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000)));
      Assert.That(metadata.Duration, Is.EqualTo(TimeSpan.FromSeconds(2)));
      Assert.That(chunks.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _gop, _gop }));
      Assert.That(chunks.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 10, 1010 }));
      Assert.That(chunks.All(p => p.IsKeyFrame && p.DecodeTimestamp == null), Is.True);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Mvr)!.SupportsWrite, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void AccessUnitsAreSplitAndSeekingStartsAtAnIndexedGop() {
    var container = MvrContainer.FromBytes(_File());
    var packets = MvrContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets, Has.Length.EqualTo(4));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 10, null, 1010, null }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true, false }));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(_gop.Concat(_gop)));
      Assert.That(MvrContainer.ReadPacketsFrom(container, 1500).First().PresentationTimestamp, Is.EqualTo(1010));
      Assert.That(MvrContainer.ReadPacketsFrom(container, 0).First().PresentationTimestamp, Is.EqualTo(10));
      Assert.That(MvrContainer.ReadPackets(container, 1), Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void ZeroedGopDoesNotPreventReadingTheNextIndexedGop() {
    var bytes = _File();
    Array.Clear(bytes, _FIRST, _Second - _FIRST);
    var packets = MvrContainer.ReadPackets(MvrContainer.FromBytes(bytes)).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(1010));
  }

  [TestCase(0x34, 16u)]
  [TestCase(0x38, uint.MaxValue)]
  [TestCase(0x3c, 4u)]
  [TestCase(516, 512u)]
  [TestCase(524, 537u)]
  [TestCase(524, uint.MaxValue)]
  [TestCase(520, 0u)]
  [Category("Unit")]
  public void DamagedIndexIsRefused(int at, uint value) {
    var bytes = _File();
    _Put(bytes, at, value);
    Assert.Throws<InvalidDataException>(() => MvrContainer.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedIndexAndGenericHeaderAreRejected() {
    Assert.That(MvrContainer.MatchesSignature(new byte[64]), Is.False);
    Assert.That(VideoFormatRegistry.Detect(new byte[64]), Is.Not.EqualTo(VideoFormat.Mvr));
    Assert.Throws<InvalidDataException>(() => MvrContainer.FromBytes(_File()[..530]));
  }
}
