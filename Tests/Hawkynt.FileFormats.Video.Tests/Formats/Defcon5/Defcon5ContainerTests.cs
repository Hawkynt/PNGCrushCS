using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Defcon5;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Defcon5;

[TestFixture]
public sealed class Defcon5ContainerTests {

  // Two 8x8 frames, one fixed palette entry and one square size. These are constructed
  // framing records, not an independently validated game clip.
  private static byte[] _File() => [
    2, 0, 1, 0, 1, 0, 0, 0, 0x34, 0x12, 0x78, 0x56, 1, 0, 1, 0,
    63, 0, 0, 1, 2,
    3, 0, 4, 0,
    11, 12, 13, 21, 22, 23, 24,
  ];

  [Test]
  [Category("Unit")]
  public void GivenTwoRecords_WhenDemuxedAndRemuxed_ThenEveryByteIsPreserved() {
    var file = _File();
    var container = Defcon5Container.FromBytes(file);
    var stream = Defcon5Container.Streams(container).Single();
    var packets = Defcon5Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Data));
      Assert.That(stream.CodecId, Is.EqualTo("defcon5-frame"));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(8));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [11, 12, 13], [21, 22, 23, 24] }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null && !p.IsKeyFrame), Is.True);
      Assert.That(VideoIO.Mux<Defcon5Writer>([stream], packets), Is.EqualTo(file));
      Assert.That(VideoFormatRegistry.ByExtension(".vid"), Does.Contain(VideoFormat.Defcon5));
      Assert.That(Defcon5Container.MatchesSignature(file), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedFinalRecord_WhenWalking_ThenEarlierRecordSurvives() {
    var container = Defcon5Container.FromBytes(_File()[..^1]);
    using var packets = Defcon5Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 11, 12, 13 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(0)]
  [TestCase(15)]
  [TestCase(18)]
  [TestCase(20)]
  [TestCase(24)]
  [Category("Unit")]
  public void IncompleteHeaderOrTableIsRejected(int length)
    => Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(_File()[..length]));

  [Test]
  [Category("Unit")]
  public void InvalidPaletteRangeAndEmptyRecordAreRejected() {
    var file = _File();
    file[12] = 255;
    file[14] = 2;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(file));
    file = _File();
    file[21] = 0;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void ExtraStreamAndTrailingBytesAreRejected() {
    var file = _File();
    var stream = Defcon5Container.Streams(Defcon5Container.FromBytes(file)).Single();
    Assert.Throws<NotSupportedException>(() => Defcon5Writer.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    var extra = Defcon5Container.FromBytes([.. file, 0]);
    Assert.Throws<InvalidDataException>(() => Defcon5Container.ReadPackets(extra).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void WriterRebuildsTableAndRefusesUnrepresentablePackets() {
    var container = Defcon5Container.FromBytes(_File());
    var stream = Defcon5Container.Streams(container).Single();
    var packets = Defcon5Container.ReadPackets(container).ToArray();
    var output = VideoIO.Mux<Defcon5Writer>([stream], [packets[1]]);
    Assert.That(output[0], Is.EqualTo(1));
    Assert.That(output[21], Is.EqualTo(4));
    Assert.That(Defcon5Container.ReadPackets(Defcon5Container.FromBytes(output)).Single().Data.ToArray(),
      Is.EqualTo(packets[1].Data.ToArray()));

    var writer = Defcon5Writer.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[65536])));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(0, new byte[] { 1 }, PresentationTimestamp: 0)));
    Assert.Throws<InvalidDataException>(() => writer.Finish());
    Assert.Throws<NotSupportedException>(() => Defcon5Writer.Create([stream], new() { Title = "unrepresentable" }));
  }

  [Test]
  [Category("Unit")]
  public void AudioChunkLengthsCannotExceedTheCompoundRecord() {
    var file = _File();
    file[6] = 2;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenOverlappingSquaresAndLiterals_WhenDecoded_ThenLaterSquaresWin() {
    byte[] data = [1, 0, 0, 255, 0, 2, 0, 1, 255, 0, 0, 3, 4, 5, 6, 7];
    // A 3x3 square at offset 0 and a 2x2 square at offset 1 overlap.
    byte[] expected = [1, 2, 2, 0, 1, 2, 2, 3, 1, 1, 1, 4, 5, 6, 7, 8];
    data = [.. data, 8];
    Assert.That(Defcon5Picture.DecodeIndices(data, 4, 4, [3, 2]), Is.EqualTo(expected));
  }

  [TestCase(new byte[] { 1, 0, 3, 255, 0 })]
  [TestCase(new byte[] { 1, 0 })]
  [TestCase(new byte[] { 0, 1 })]
  [TestCase(new byte[] { 0, 1, 2, 3, 4, 5 })]
  [Category("Unit")]
  public void MalformedSquareCommandsOrLiteralDataAreRejected(byte[] data)
    => Assert.Throws<InvalidDataException>(() => Defcon5Picture.DecodeIndices(data, 2, 2, [2]));
}
