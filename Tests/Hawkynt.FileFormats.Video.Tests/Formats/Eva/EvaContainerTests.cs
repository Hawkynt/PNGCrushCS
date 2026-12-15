using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Eva;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Eva;

[TestFixture]
public sealed class EvaContainerTests {

  [TestCase(3)]
  [TestCase(4)]
  [TestCase(5)]
  [Category("Unit")]
  public void GivenVersionAndComment_WhenOpened_ThenStreamsAndPacketsMatch(int version) {
    var header = _Header(version);
    byte[] first = version == 3 ? new byte[2208] : [0x81, 0x1B];
    byte[] second = version == 3 ? new byte[2208] : [0x41, 0x81, 0xFF];
    var file = header.Concat(_Record(version, first)).Concat(_Record(version, second)).ToArray();
    var container = EvaContainer.FromBytes(file);
    var stream = EvaContainer.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Eva));
      Assert.That(VideoFormatRegistry.ByExtension(".eva"), Does.Contain(VideoFormat.Eva));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Eva)!.SupportsWrite, Is.False);
      Assert.That(container.Comment.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x80 }));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters($"EVA{version}")));
      Assert.That(stream.Width, Is.EqualTo(96));
      Assert.That(stream.Height, Is.EqualTo(92));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(2));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(10, 1)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 10)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(EvaContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromMilliseconds(200)));
    });
    var packets = EvaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { first, second }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 1, 1 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, version == 3 }));
      Assert.That(EvaContainer.ReadPackets(container).ToArray(), Is.EqualTo(packets));
    });
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Eva, [stream], packets));
    Array.Clear(file, 0, 16);
    Assert.That(EvaContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Unknown));
  }

  [TestCase(0, 8)]
  [TestCase(1, 4)]
  [Category("Unit")]
  public void GivenEva5Sound_WhenDemuxed_ThenAudioBlocksArePreserved(int selector, int bits) {
    byte[] header = _Header(5);
    header[15] = (byte)selector;
    header[16] = 0x40;
    header[17] = 0x1F; // 8000 Hz
    header[18] = 2;
    byte[] file = [..header, 0x12, 0x34, 1, 0, 0x41, 0x56, 0x78, 1, 0, 0x42];
    var container = EvaContainer.FromBytes(file);
    var streams = EvaContainer.Streams(container);
    var packets = EvaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(bits));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 0x56, 0x78 }));
    });
  }

  [TestCase(3)]
  [TestCase(4)]
  [TestCase(5)]
  [Category("Unit")]
  public void GivenTwoBitFrames_WhenDecoded_ThenPixelsAndPriorStateArePreserved(int version) {
    byte[] first = version == 3 ? new byte[2208] : [0x81, 0x1B, 0xC2, 0xFF];
    byte[] second = version == 3 ? new byte[2208] : [0x41, 0x09, 0x55];
    if (version == 3) {
      first[0] = 0x1B;
      second[0] = 0xFF;
    }
    byte[] file = [.._Header(version), .._Record(version, first), .._Record(version, second)];
    var frames = VideoFormatRegistry.DecodeFrames(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(frames.Length, Is.EqualTo(2));
      Assert.That(frames[0].Image.Width, Is.EqualTo(96));
      Assert.That(frames[0].Image.Height, Is.EqualTo(92));
      Assert.That(frames[0].Image.ToRgb24().Take(12), Is.EqualTo(new byte[] { 0, 0, 0, 85, 85, 85, 170, 170, 170, 255, 255, 255 }));
      Assert.That(frames[1].Image.ToRgb24().Take(12), Is.EqualTo(version == 3
        ? Enumerable.Repeat((byte)255, 12).ToArray()
        : frames[0].Image.ToRgb24().Take(12).ToArray()));
      if (version != 3)
        Assert.That(frames[1].Image.ToRgb24().Skip(24).Take(12), Is.EqualTo(Enumerable.Repeat((byte)85, 12)));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenMalformedInput_WhenRead_ThenRefuseWithoutReturningPartialPacket() {
    Assert.Throws<InvalidDataException>(() => EvaContainer.FromBytes("EVA4missing terminator"u8.ToArray()));
    Assert.Throws<InvalidDataException>(() => EvaContainer.FromBytes("EVA5\u001A"u8.ToArray()));
    byte[] file = [.._Header(4), 5, 0, 0x81];
    var container = EvaContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => EvaContainer.ReadPackets(container).ToArray());

    var stream = EvaContainer.Streams(container)[0];
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x81, 0xFF }), out _), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x81, 0, 0x82, 0 }), out _));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x41 }), out var image), Is.True);
    Assert.That(image.ToRgb24().Take(12), Is.EqualTo(Enumerable.Repeat((byte)255, 12)));
  }

  private static byte[] _Header(int version) => version == 5
    ? [(byte)'E', (byte)'V', (byte)'A', (byte)'5', 0x41, 0x80, 0x1A, 2, 0, 96, 0, 92, 0, 2, 10, 0, 0, 0, 0, 0, 0]
    : [(byte)'E', (byte)'V', (byte)'A', (byte)('0' + version), 0x41, 0x80, 0x1A, 2, 0, 10, 0];

  private static byte[] _Record(int version, byte[] payload) => version == 3
    ? payload
    : [(byte)payload.Length, (byte)(payload.Length >> 8), ..payload];
}
