using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Defcon5;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Defcon5;

[TestFixture]
public sealed class Defcon5ContainerTests {

  // One 8x8 square of colour 1 at offset zero, terminators for the colour and the size, no literals.
  private static byte[] _Picture() => [1, 0, 0, 255, 0];

  /// <summary>An 8x8 two-record file in the NihAV layout: each record replaces palette entry 1.</summary>
  internal static byte[] CreateFixture(bool audio = true) {
    byte[] first = [63, 0, 0, .. (audio ? new byte[] { 11, 12, 13, 14 } : []), .. _Picture()];
    byte[] second = [0, 63, 0, .. (audio ? new byte[] { 21, 22, 23, 24 } : []), .. _Picture()];
    return [
      2, 0, 1, 0, 1, 0, audio ? (byte)2 : (byte)0, 0, 0x34, 0x12, 0x78, 0x56, 1, 0, 1, 0,
      .. new byte[768],
      1, 8,
      (byte)_Picture().Length, 0, (byte)_Picture().Length, 0,
      .. first, .. second,
    ];
  }

  private const int _TABLE = 16 + 768 + 2;

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void GivenTwoRecords_WhenDemuxedAndRemuxed_ThenEveryByteIsPreserved(bool audio) {
    var file = CreateFixture(audio);
    var container = Defcon5Container.FromBytes(file);
    var streams = Defcon5Container.Streams(container);
    var video = streams[0];
    var packets = Defcon5Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(audio ? 2 : 1));
      Assert.That(video.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(video.CodecId, Is.EqualTo("defcon5"));
      Assert.That(video.Width, Is.EqualTo(8));
      Assert.That(video.Height, Is.EqualTo(8));
      Assert.That(video.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(video.TimeBase.IsKnown, Is.False);
      Assert.That(video.CodecPrivateData.ToArray(), Is.EqualTo(file[16.._TABLE]));
      Assert.That(packets.Length, Is.EqualTo(audio ? 4 : 2));
      Assert.That(packets.All(p => p.PresentationTimestamp == null), Is.True);
      Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
      Assert.That(VideoIO.Mux<Defcon5Writer>(streams, packets), Is.EqualTo(file));
      Assert.That(VideoFormatRegistry.Mux(VideoFormat.Defcon5, streams, packets), Is.EqualTo(file));
      Assert.That(VideoFormatRegistry.ByExtension(".vid"), Does.Contain(VideoFormat.Defcon5));
      Assert.That(Defcon5Container.MatchesSignature(file), Is.Null);
    });

    if (audio) {
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.Zero);
      Assert.That(packets[0].StreamIndex, Is.EqualTo(1));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 11, 12, 13, 14 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 21, 22, 23, 24 }));
    }

    // The packet names the header's update range in front of the record's colours.
    Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] {
      [1, 0, 1, 0, 63, 0, 0, .. _Picture()], [1, 0, 1, 0, 0, 63, 0, .. _Picture()],
    }));
  }

  [Test]
  [Category("Unit")]
  public void GivenPaletteChange_WhenDecoded_ThenOnlyTheNextFrameChanges() {
    var container = Defcon5Container.FromBytes(CreateFixture());
    var stream = Defcon5Container.Streams(container)[0];
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var packets = Defcon5Container.ReadPackets(container).Where(p => p.StreamIndex == 0).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out var first), Is.True);
    Assert.That(decoder.TryDecode(packets[1], out var second), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(Enumerable.Repeat((byte)1, 64).ToArray()));
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(first.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 192).Select(i => i % 3 == 0 ? (byte)255 : (byte)0).ToArray()));
    Assert.That(second.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 192).Select(i => i % 3 == 1 ? (byte)255 : (byte)0).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedFinalRecord_WhenWalking_ThenEarlierRecordSurvives() {
    var container = Defcon5Container.FromBytes(CreateFixture()[..^1]);
    using var packets = Defcon5Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 11, 12, 13, 14 }));
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.StreamIndex, Is.Zero);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(0)]
  [TestCase(15)]
  [TestCase(400)]
  [TestCase(784)]
  [TestCase(785)]
  [TestCase(_TABLE)]
  [TestCase(_TABLE + 3)]
  [Category("Unit")]
  public void IncompleteHeaderOrTableIsRejected(int length)
    => Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(CreateFixture()[..length]));

  [Test]
  [Category("Unit")]
  public void InvalidPaletteRangeOrComponentAndEmptyRecordAreRejected() {
    var file = CreateFixture();
    file[12] = 255;
    file[14] = 2;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(file));
    file = CreateFixture();
    file[20] = 64;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(file));
    file = CreateFixture();
    file[_TABLE] = 0;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(file));
    file = CreateFixture();
    file[_TABLE - 1] = 0;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void ExtraStreamAndTrailingBytesAreRejected() {
    var file = CreateFixture();
    var streams = Defcon5Container.Streams(Defcon5Container.FromBytes(file));
    Assert.Throws<NotSupportedException>(() => Defcon5Writer.Create([.. streams, new() { Index = 2, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    var extra = Defcon5Container.FromBytes([.. file, 0]);
    Assert.Throws<InvalidDataException>(() => Defcon5Container.ReadPackets(extra).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void WriterRebuildsTableAndRefusesUnrepresentablePackets() {
    var container = Defcon5Container.FromBytes(CreateFixture(false));
    var streams = Defcon5Container.Streams(container);
    var packets = Defcon5Container.ReadPackets(container).ToArray();
    var output = VideoIO.Mux<Defcon5Writer>(streams, [packets[0]]);
    Assert.That(output[0], Is.EqualTo(1));
    Assert.That(output[_TABLE], Is.EqualTo(_Picture().Length));
    Assert.That(Defcon5Container.ReadPackets(Defcon5Container.FromBytes(output)).Single().Data.ToArray(),
      Is.EqualTo(packets[0].Data.ToArray()));

    var writer = Defcon5Writer.Create(streams, VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[4 + 65536])));
    // Entry 0 lies outside the header's update range (entry 1 only).
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, (byte[])[0, 0, 1, 0, 1, 2, 3, .. _Picture()])));
    Assert.Throws<InvalidDataException>(() => writer.Finish());
    Assert.Throws<NotSupportedException>(() => Defcon5Writer.Create(streams, new() { Title = "unrepresentable" }));
  }

  [Test]
  [Category("Unit")]
  public void WriterFillsTheUpdateRangeFromTheRunningPalette() {
    var container = Defcon5Container.FromBytes(CreateFixture(false));
    var streams = Defcon5Container.Streams(container);
    var output = VideoIO.Mux<Defcon5Writer>(streams, [
      new(0, (byte[])[1, 0, 1, 0, 5, 6, 7, .. _Picture()]),
      new(0, (byte[])[0, 0, 0, 0, .. _Picture()]),
    ]);
    var packets = Defcon5Container.ReadPackets(Defcon5Container.FromBytes(output)).ToArray();
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo((byte[])[1, 0, 1, 0, 5, 6, 7, .. _Picture()]));
  }

  [Test]
  [Category("Unit")]
  public void AudioChunkLengthsMustMatchTheHeader() {
    var file = CreateFixture();
    file[6] = 255;
    Assert.Throws<InvalidDataException>(() => Defcon5Container.ReadPackets(Defcon5Container.FromBytes(file)).ToArray());
    var container = Defcon5Container.FromBytes(CreateFixture());
    var writer = Defcon5Writer.Create(Defcon5Container.Streams(container), VideoMetadata.Empty);
    var packets = Defcon5Container.ReadPackets(container).ToArray();
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packets[1]));
    writer.WritePacket(packets[0]);
    Assert.Throws<InvalidDataException>(() => writer.Finish());
  }

  [Test]
  [Category("Unit")]
  public void GivenOverlappingSquaresAndLiterals_WhenDecoded_ThenLaterSquaresWin() {
    // Offsets count pixel pairs: 0 is pixel 0, 1 is pixel 2 (the top row of a 4x4 raster).
    // The first literal is a zero, which is legal and does not cause a second read.
    byte[] data = [1, 0, 0, 255, 0, 2, 0, 1, 255, 0, 0, 3, 4, 5, 6];
    byte[] expected = [1, 1, 2, 2, 1, 1, 2, 2, 1, 1, 1, 0, 3, 4, 5, 6];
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
