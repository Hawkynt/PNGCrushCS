using System;
using System.IO;
using System.Linq;
using FileFormat.Asf.Tests;
using FileFormat.Avi.Tests;
using FileFormat.Codecs.H263.Tests;
using FileFormat.Core;
using FileFormat.Mp4.Tests;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class LsvxVideoDecoderTests {

  [TestCase("LSVX", true)]
  [TestCase("lsvm", true)]
  [TestCase("LSVC", false)]
  [TestCase("H263", false)]
  [Category("Unit")]
  public void RecognizesOnlyTheDocumentedVideoTags(string tag, bool expected) {
    Assert.That(LsvxVideoDecoder.Accepts(_Stream(tag)), Is.EqualTo(expected));
    Assert.That(LsvxVideoDecoder.Accepts(new() {
      Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(tag),
    }), Is.False);
  }

  [TestCase(0x01, false)]
  [TestCase(0x01, true)]
  [TestCase(0x08, false)]
  [TestCase(0x09, false)]
  [Category("Unit")]
  public void ConventionalPictureMatchesTheSharedH263Decoder(int kind, bool extended) {
    var payload = _Intra();
    var reference = H263VideoDecoder.Create(_Stream("H263"));
    Assert.That(reference.TryDecode(new(0, payload), out var expected), Is.True);

    var decoder = LsvxVideoDecoder.Create(_Stream("LSVX"));
    Assert.That(decoder.TryDecode(new(0, _Packet((byte)kind, payload, extended)), out var actual), Is.True);
    Assert.Multiple(() => {
      Assert.That(actual.Width, Is.EqualTo(128));
      Assert.That(actual.Height, Is.EqualTo(96));
      Assert.That(actual.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(actual.PixelData, Is.EqualTo(expected.PixelData));
    });
  }

  [TestCase("LSVX")]
  [TestCase("LSVM")]
  [Category("Unit")]
  public void DeltaAndRepeatKeepTheReferenceAcrossEmptyPackets(string tag) {
    var decoder = LsvxVideoDecoder.Create(_Stream(tag));
    Assert.That(decoder.TryDecode(new(0, _Packet(1, _Intra())), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, _Packet(9, _Delta())), out var delta), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Packet(5, [])), out var repeat), Is.True);
    Assert.Multiple(() => {
      Assert.That(delta.PixelData, Is.EqualTo(first.PixelData));
      Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void NewDecoderRequiresAnIntraPicture() {
    var decoder = LsvxVideoDecoder.Create(_Stream("LSVX"));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(5, [])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(9, _Delta())), out _));
  }

  [TestCase(new byte[] { 0, 1 })]
  [TestCase(new byte[] { 0x78, 1, 0, 0, 0, 0 })]
  [TestCase(new byte[] { 0, 9, 0, 0, 0, 1, 2, 3 })]
  [TestCase(new byte[] { 0, 5, 0, 0, 0, 1 })]
  [Category("Unit")]
  public void InvalidEnvelopesAreRejected(byte[] packet) {
    var decoder = LsvxVideoDecoder.Create(_Stream("LSVX"));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet), out _));
  }

  [Test]
  [Category("Unit")]
  public void UnknownTypeAndStartingLineAreNamed() {
    var decoder = LsvxVideoDecoder.Create(_Stream("LSVX"));
    var unknown = Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Packet(0x77, [])), out _));
    Assert.That(unknown!.Message, Does.Contain("0x77"));

    var packet = _Packet(1, _Intra(), true);
    packet[2] = 4;
    var start = Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, packet), out _));
    Assert.That(start!.Message, Does.Contain("scanline"));
  }

  [TestCase(0)]
  [TestCase(1)]
  [Category("Unit")]
  public void WaveletPictureTypeIsRefusedAndClearsReference(int ufep) {
    var decoder = LsvxVideoDecoder.Create(_Stream("LSVX"));
    Assert.That(decoder.TryDecode(new(0, _Packet(1, _Intra())), out _), Is.True);
    var bits = new H263TestStream().Bits(32, 22).Bits(0, 8).Code("10000").Bits(7, 3).Bits(ufep, 3);
    if (ufep == 1)
      bits.Bits(1, 3).Bits(0, 11).Code("1000");
    var wavelet = bits.Bits(7, 3).ToArray();
    var error = Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Packet(8, wavelet)), out _));
    Assert.That(error!.Message, Does.Contain("wavelet"));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(5, [])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(9, _Delta())), out _));
    Assert.That(decoder.TryDecode(new(0, _Packet(1, _Intra())), out _), Is.True);
  }

  [TestCase("AVI", "LSVM")]
  [TestCase("AVI", "LSVX")]
  [TestCase("ASF", "LSVM")]
  [TestCase("ASF", "LSVX")]
  [TestCase("MOV", "LSVM")]
  [TestCase("MOV", "LSVX")]
  [Category("Unit")]
  public void ContainerKeepsTheTagAndPacketsAndTheRegistryDecodesThem(string container, string tag) {
    byte[][] packets = [_Packet(1, _Intra()), _Packet(5, [])];
    var file = container switch {
      "AVI" => AviTestContainer.Build(tag, 128, 96, 24, packets),
      "ASF" => AsfTestContainer.Build(
        [new AsfTestStream { FourCharacterCode = tag, Width = 128, Height = 96 }],
        [
          new AsfTestPacket { Payloads = [new AsfTestPayload { Data = packets[0], KeyFrame = true }] },
          new AsfTestPacket { Payloads = [new AsfTestPayload { Data = packets[1], MediaObjectNumber = 1, PresentationTime = 40 }] },
        ]),
      "MOV" => Mp4TestContainer.Build(
        [new Mp4TestTrack { Codec = tag, Width = 128, Height = 96, Samples = packets, SyncSamples = [1] }],
        brand: "qt  "),
      _ => throw new ArgumentOutOfRangeException(nameof(container)),
    };

    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
      Assert.That(stream.Width, Is.EqualTo(128));
      Assert.That(stream.Height, Is.EqualTo(96));
      Assert.That(stream.CodecPrivateData.Length, Is.GreaterThanOrEqualTo(40));
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.TypeOf<LsvxVideoDecoder>());
    });

    var demuxed = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(demuxed.Length, Is.EqualTo(packets.Length));
    for (var i = 0; i < packets.Length; ++i)
      Assert.That(demuxed[i].Data.ToArray(), Is.EqualTo(packets[i]));

    var decoded = VideoFormatRegistry.DecodeFrames(file).ToArray();
    Assert.That(decoded.Length, Is.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(decoded[0].Image.Width, Is.EqualTo(128));
      Assert.That(decoded[0].Image.Height, Is.EqualTo(96));
      Assert.That(decoded[0].Image.PixelData.Length, Is.EqualTo(128 * 96 * 3));
      Assert.That(decoded[1].Image.PixelData, Is.EqualTo(decoded[0].Image.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void RegistryDoesNotClaimTheOutOfScopeLsvcTag() {
    var file = AviTestContainer.Build("LSVC", 128, 96, 24, [_Packet(1, _Intra())]);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
  }

  private static MediaStreamInfo _Stream(string tag)
    => new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag) };

  private static byte[] _Intra()
    => new H263TestStream().PictureHeader(sourceFormat: 1).FlatIntraMacroblocks(48, 64).ToArray();

  private static byte[] _Delta()
    => new H263TestStream().PictureHeader(sourceFormat: 1, isIntra: false, temporalReference: 1)
      .NotCodedMacroblocks(48).ToArray();

  private static byte[] _Packet(byte kind, byte[] payload, bool extended = false) {
    byte[] prefix = extended ? [0x78, kind, 0, 0, 0, 108, 115, 118, 120, 118, 50, 46, 48] : [0, kind, 0, 0, 0];
    return [..prefix, ..payload];
  }
}
