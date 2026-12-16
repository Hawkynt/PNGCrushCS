using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Mpeg.Tests;

[TestFixture]
public sealed class XmpgVideoDecoderTests {

  internal static MediaStreamInfo Stream(string tag = "XMPG", int width = 16, int height = 16) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(tag),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  [TestCase("XMPG", true)]
  [TestCase("xmpg", true)]
  [TestCase("MPG1", false)]
  [TestCase("XMPX", false)]
  [Category("Unit")]
  public void OnlyTheXingTagIsClaimed(string tag, bool accepted)
    => Assert.That(XmpgVideoDecoder.Accepts(Stream(tag)), Is.EqualTo(accepted));

  [Test]
  [Category("Unit")]
  public void AnIntraPictureIsReturnedImmediatelyAndAnEmptyPacketRepeatsIt() {
    var decoder = XmpgVideoDecoder.Create(Stream());
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, _FlatPicture(true)), out var first), Is.True);
    Assert.That(first.Width, Is.EqualTo(16));
    Assert.That(first.Height, Is.EqualTo(16));
    Assert.That(first.Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(first.PixelData.Length, Is.EqualTo(16 * 16 * 3));
    Assert.That(first.PixelData.ToArray().All(value => Math.Abs(value - 130) <= 2), Is.True);
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeated), Is.True);
    Assert.That(repeated.PixelData.ToArray(), Is.EqualTo(first.PixelData.ToArray()));
    Assert.That(decoder.TryDecode(new(0, _FlatPicture(false)), out var second), Is.True);
    Assert.That(second.PixelData.ToArray(), Is.EqualTo(first.PixelData.ToArray()));
    Assert.That(decoder.Flush(), Is.Empty);
  }

  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [Category("Unit")]
  public void NonIntraPicturesAreRefusedByName(int type) {
    var decoder = XmpgVideoDecoder.Create(Stream());
    var data = new MpegTestStream().SequenceHeader(16, 16).PictureHeader(type).End();
    var error = Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data), out _));
    Assert.That(error!.Message, Does.Contain("XMPG").And.Contain("picture_coding_type"));
  }

  [Test]
  [Category("Unit")]
  public void MissingOrTruncatedPicturesAndExtensionsAreRefused() {
    var decoder = XmpgVideoDecoder.Create(Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0, 1, 0 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new MpegTestStream().SequenceHeader(16, 16).End()), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new MpegTestStream().SequenceHeader(16, 16).PictureHeader(1).End()), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new MpegTestStream().SequenceHeader(16, 16).SequenceExtension().PictureHeader(1).End()), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _FlatPicture(true).Concat(_FlatPicture(true)).ToArray()), out _));
  }

  [Test]
  [Category("Unit")]
  public void TheSequenceHeaderMayComeFromTheAviStreamDataChunk() {
    // Xing's own files carry the sequence header once, in the stream's strd chunk, and none in
    // the packets; the AVI reader hands strd over as the stream's container data.
    var header = new MpegTestStream().SequenceHeader(16, 16).End();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("XMPG"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
      ContainerPrivateData = header,
    };
    var file = VideoIO.Mux<AviWriter>([stream], [new CodedPacket(0, _FlatPicture(false), IsKeyFrame: true)]);

    var read = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That(read.ContainerPrivateData.ToArray(), Is.EqualTo(header));
    var decoder = XmpgVideoDecoder.Create(read);
    Assert.That(decoder.TryDecode(VideoFormatRegistry.ReadPackets(file, 0).Single(), out var picture), Is.True);
    Assert.That(picture.PixelData.ToArray().All(value => Math.Abs(value - 130) <= 2), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void TheAviStreamDataChunkStaysWithTheCodecThatOwnsIt() {
    var header = new MpegTestStream().SequenceHeader(16, 16).End();
    var foreign = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ZMBV"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
      ContainerPrivateData = header,
    };
    // Another codec's stream-level bytes are not written out as driver data.
    var written = VideoIO.Mux<AviWriter>([foreign], [new CodedPacket(0, new byte[] { 1 }, IsKeyFrame: true)]);
    Assert.That(_IndexOf(written, "strd"u8), Is.LessThan(0));

    // A strd chunk on a stream of another codec is not handed over as its container data.
    var owner = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("XMPG"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
      ContainerPrivateData = header,
    };
    var xing = VideoIO.Mux<AviWriter>([owner],
      [new CodedPacket(0, _FlatPicture(false), IsKeyFrame: true)]);
    Assert.That(_IndexOf(xing, "strd"u8), Is.GreaterThan(0));
    var relabelled = (byte[])xing.Clone();
    for (var at = _IndexOf(relabelled, "XMPG"u8); at >= 0; at = _IndexOf(relabelled, "XMPG"u8))
      "ZMBV"u8.CopyTo(relabelled.AsSpan(at));

    var read = VideoFormatRegistry.ReadStreams(relabelled).Single();
    Assert.Multiple(() => {
      Assert.That(read.Codec, Is.EqualTo(CodecTag.FromCharacters("ZMBV")));
      Assert.That(read.ContainerPrivateData.IsEmpty, Is.True);
    });
  }

  private static int _IndexOf(byte[] data, ReadOnlySpan<byte> needle) => data.AsSpan().IndexOf(needle);

  [Test]
  [Category("Unit")]
  public void APictureWithNoSequenceHeaderAnywhereIsRefused() {
    var decoder = XmpgVideoDecoder.Create(Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _FlatPicture(false)), out _));
  }

  [Test]
  [Category("Unit")]
  public void CorruptedPacketsFailCleanly() {
    var random = new Random(1508);
    var original = _FlatPicture(true);
    for (var round = 0; round < 500; ++round) {
      var data = (byte[])original.Clone();
      if (round % 2 == 0)
        data = data[..random.Next(data.Length)];
      else
        for (var i = 0; i < 3; ++i)
          data[random.Next(data.Length)] ^= (byte)(1 << random.Next(8));
      var decoder = XmpgVideoDecoder.Create(Stream());
      try {
        decoder.TryDecode(new(0, data), out _);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  private static byte[] _FlatPicture(bool sequence) {
    var stream = new MpegTestStream();
    if (sequence)
      stream.SequenceHeader(16, 16);
    stream.PictureHeader(1).SliceHeader(0, 1).Code("1").Code("1");
    for (var i = 0; i < 6; ++i)
      stream.IntraBlock(i < 4, 0);
    return stream.End();
  }
}
