using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.GngAni;

namespace Hawkynt.FileFormats.Video.Tests.Formats.GngAni;

[TestFixture]
public sealed class GngAniContainerTests {

  [Test]
  [Category("Unit")]
  public void SpriteSetsExposeIndependentStreamsAndIndexedPackets() {
    var file = _Fixture();
    var container = GngAniContainer.FromBytes(file);
    var streams = GngAniContainer.Streams(container);
    var packets = GngAniContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.CodecId), Is.EqualTo(new[] { "gg-ani", "gg-ani" }));
      Assert.That(streams.Select(s => s.DeclaredFrameCount), Is.EqualTo(new long?[] { 2, 1 }));
      Assert.That(streams.All(s => !s.TimeBase.IsKnown && s.Width == 0 && s.Height == 0), Is.True);
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 1 }));
      Assert.That(packets.Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file.AsSpan(28, 524).ToArray()));
      Assert.That(GngAniContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(packets[2].Data.ToArray()));
      Assert.That(GngAniContainer.ReadPacket(container, 0, 1).Data.ToArray(), Is.EqualTo(packets[1].Data.ToArray()));
      Assert.That(packets.All(p => p.IsKeyFrame && p.PresentationTimestamp == null), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastFrameDoesNotHideEarlierCompleteFrames() {
    var file = _Fixture()[..^3];
    using var packets = GngAniContainer.ReadPackets(GngAniContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(0, uint.MaxValue)]
  [TestCase(4, 0u)]
  [TestCase(8, 2u)]
  [TestCase(12, 2u)]
  [TestCase(16, uint.MaxValue)]
  [TestCase(24, 4u)]
  [Category("Unit")]
  public void InvalidIndexIsRejected(int position, uint value) {
    var file = _Fixture();
    _Write(file, position, value);
    Assert.Throws<InvalidDataException>(() => GngAniContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void SkipWithoutTerminatorIsRejected() {
    var file = _Fixture();
    file[549] = 0xFE;
    Assert.Throws<InvalidDataException>(() => GngAniContainer.ReadPacket(GngAniContainer.FromBytes(file), 0, 0));
  }

  [Test]
  [Category("Unit")]
  public void RegistryUsesExtensionButDoesNotClaimMagic() {
    Assert.That(GngAniContainer.MatchesSignature(_Fixture()), Is.Null);
    Assert.That(VideoFormatRegistry.ByExtension(".ani"), Does.Contain(VideoFormat.GngAni));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.GngAni)!.SupportsWrite, Is.False);
  }

  private static byte[] _Fixture() {
    var data = new byte[1612];
    _Write(data, 0, 2);
    _Write(data, 4, 2);
    _Write(data, 8, 268);
    _Write(data, 12, 1);
    _Write(data, 16, 2);
    _Write(data, 20, 4);
    _Write(data, 24, 135);
    _Write(data, 1076, 1);
    _Write(data, 1080, 1);
    _Write(data, 1084, 3);
    _Frame(data, 28, 1);
    _Frame(data, 552, 2);
    _Frame(data, 1088, 3);
    return data;
  }

  private static void _Frame(byte[] data, int start, byte palette) {
    data[start] = palette;
    data[start + 516] = 0xFE;
    data[start + 518] = 3;
    data[start + 519] = 0xFE;
    data[start + 520] = 2;
    data[start + 521] = 0xFF;
  }

  private static void _Write(byte[] data, int at, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
}
