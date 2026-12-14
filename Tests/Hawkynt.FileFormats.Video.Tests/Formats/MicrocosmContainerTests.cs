using System;
using System.Buffers.Binary;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Matroska.Tests;
using FileFormat.Mp4;
using FileFormat.Mp4.Tests;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>Container-level Microcosm identity and opaque packet preservation, not pixel conformance.</summary>
[TestFixture]
public sealed class MicrocosmContainerTests {

  private static byte[][] _Packets() => [[0xCA, 0xFE, 0x01], [0x12, 0x34, 0x56, 0x78]];

  private static byte[] _Movie() => Mp4TestContainer.Build([
    new Mp4TestTrack { Codec = "Mczm", Width = 7, Height = 5, Depth = 64, Samples = _Packets(), SyncSamples = [1] },
  ]);

  [Test]
  [Category("Unit")]
  public void GivenAMczmMovie_WhenRemuxedAsQuickTime_ThenDescriptionAndPacketsArePreserved() {
    var movie = _Movie();
    var stream = VideoFormatRegistry.ReadStreams(movie).Single();
    var packets = VideoFormatRegistry.ReadPackets(movie).ToArray();
    var remuxed = VideoIO.Mux<Mp4Writer>([stream], packets);
    var back = VideoFormatRegistry.ReadStreams(remuxed).Single();

    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo("Mczm"));
      Assert.That((stream.Width, stream.Height, stream.BitsPerPixel), Is.EqualTo((7, 5, 64)));
      Assert.That(back.Codec, Is.EqualTo(stream.Codec));
      Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(_Packets()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenAQuickTimeDescription_WhenRemuxedThroughMatroska_ThenTheDescriptionSurvives() {
    var movie = _Movie();
    var original = VideoFormatRegistry.ReadStreams(movie).Single();
    var privateData = original.CodecPrivateData.ToArray();
    // An opaque extension atom, not a purported Microcosm configuration.
    var extended = new byte[privateData.Length + 12];
    privateData.CopyTo(extended, 0);
    BinaryPrimitives.WriteUInt32BigEndian(extended, (uint)extended.Length);
    BinaryPrimitives.WriteUInt32BigEndian(extended.AsSpan(privateData.Length), 12);
    "test"u8.CopyTo(extended.AsSpan(privateData.Length + 4));
    extended[^1] = 0xA5;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = original.Codec,
      Width = original.Width, Height = original.Height, BitsPerPixel = original.BitsPerPixel,
      FrameRate = original.FrameRate, TimeBase = original.TimeBase, CodecPrivateData = extended,
    };

    var mkv = VideoIO.Mux<MatroskaWriter>([stream], VideoFormatRegistry.ReadPackets(movie));
    var back = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.Multiple(() => {
      Assert.That(back.CodecId, Is.EqualTo("V_QUICKTIME"));
      Assert.That(back.Codec, Is.EqualTo(original.Codec));
      Assert.That(back.BitsPerPixel, Is.EqualTo(64));
      Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(extended));
    });

    var remuxed = VideoIO.Mux<Mp4Writer>([back], VideoFormatRegistry.ReadPackets(mkv));
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.ReadStreams(remuxed).Single().CodecPrivateData.ToArray(), Is.EqualTo(extended));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(_Packets()));
      Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
    });
  }

  [TestCase(8, 8)]
  [TestCase(85, 85)]
  [TestCase(86, 87)]
  [TestCase(86, 85)]
  [Category("Unit")]
  public void GivenAnIncompleteQuickTimeDescription_WhenRead_ThenNoTagOrDepthIsInvented(int length, int declared) {
    var entry = new byte[length];
    BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)declared);
    "Mczm"u8.CopyTo(entry.AsSpan(4));
    var mkv = MatroskaTestContainer.Build([new MatroskaTestTrack { CodecId = "V_QUICKTIME", CodecPrivate = entry }]);
    var stream = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.None));
      Assert.That(stream.BitsPerPixel, Is.Zero);
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(entry));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenAnyCompleteQuickTimeDescription_WhenRead_ThenItsOwnFourCcAndDepthAreReported() {
    var entry = new byte[86];
    BinaryPrimitives.WriteUInt32BigEndian(entry, 86);
    "abcd"u8.CopyTo(entry.AsSpan(4));
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(82), 24);
    var mkv = MatroskaTestContainer.Build([new MatroskaTestTrack { CodecId = "V_QUICKTIME", CodecPrivate = entry }]);
    var stream = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("abcd")));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
    });
  }

  [TestCase("Mczm")]
  [TestCase("MCZM")]
  [Category("Unit")]
  public void GivenAnAviHeader_WhenRemuxedAsVfwMatroska_ThenTheHeaderAndPacketsArePreserved(string tag) {
    var avi = AviTestContainer.Build(tag, 7, 5, 64, _Packets());
    var source = VideoFormatRegistry.ReadStreams(avi).Single();
    var mkv = VideoIO.Mux<MatroskaWriter>([source], VideoFormatRegistry.ReadPackets(avi));
    var back = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.Multiple(() => {
      Assert.That(back.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(back.Codec.ToString(), Is.EqualTo(tag));
      Assert.That(back.CodecPrivateData.ToArray(), Is.EqualTo(source.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(mkv).Select(p => p.Data.ToArray()), Is.EqualTo(_Packets()));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenNoBitstreamSpecification_WhenPixelsAreRequested_ThenTheCodecIsRefusedByName() {
    var stream = VideoFormatRegistry.ReadStreams(_Movie()).Single();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain("Mczm"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message, Does.Contain("Mczm"));
    });
  }
}
