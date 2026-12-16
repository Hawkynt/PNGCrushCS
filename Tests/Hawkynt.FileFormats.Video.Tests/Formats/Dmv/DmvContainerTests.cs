using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dmv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dmv;

[TestFixture]
public sealed class DmvContainerTests {

  private const int _BLOCK = 0xAB15;
  private const int _VIDEO = 0x9D4D;

  // Framing fixture only: these regions are deliberately opaque, not decodable pictures.
  private static byte[] _Fixture() {
    var data = new byte[2 * _BLOCK];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i % 251);
    return data;
  }

  [Test]
  [Category("Unit")]
  public void TwoBlocksKeepBothPicturesTogetherAndSeparateAudio() {
    var data = _Fixture();
    var container = DmvContainer.FromBytes(data);
    var streams = DmvContainer.Streams(container);
    var packets = DmvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio }));
      Assert.That(streams.Select(s => s.CodecId), Is.EqualTo(new[] { "dmv", "dmv-audio" }));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] {
        data[.._VIDEO], data[_VIDEO.._BLOCK], data[_BLOCK..(_BLOCK + _VIDEO)], data[(_BLOCK + _VIDEO)..],
      }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null), Is.True);
      Assert.That(DmvContainer.ReadPackets(container).ToArray(), Is.EqualTo(packets));
      Assert.That(VideoIO.Mux<DmvWriter>(streams, packets), Is.EqualTo(data));
      Assert.That(DmvContainer.MatchesSignature(data), Is.Null);
      Assert.That(VideoFormatRegistry.ByExtension(".dmv"), Does.Contain(VideoFormat.Dmv));
    });
  }

  [TestCase(1)]
  [TestCase(_VIDEO)]
  [TestCase(_BLOCK - 1)]
  [Category("Unit")]
  public void TruncatedBlockDoesNotConsumeCompletePrecedingBlock(int remainder) {
    var data = _Fixture()[..(_BLOCK + remainder)];
    using var packets = DmvContainer.ReadPackets(DmvContainer.FromBytes(data)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(data[.._VIDEO]));
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(data[_VIDEO.._BLOCK]));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesWrongOrderSizeUnknownStreamAndIncompletePair() {
    var container = DmvContainer.FromBytes(_Fixture());
    var streams = DmvContainer.Streams(container);
    var packets = DmvContainer.ReadPackets(container).ToArray();
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DmvWriter>(streams, [packets[1]]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DmvWriter>(streams, [packets[0]]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DmvWriter>(streams, []));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DmvWriter>(streams, [packets[0] with { Data = new byte[1] }]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DmvWriter>(streams, [packets[0], packets[1] with { StreamIndex = 2 }]));
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<DmvWriter>([streams[0]], packets));
    Assert.Throws<InvalidDataException>(() => DmvContainer.FromBytes([]));
  }
}
