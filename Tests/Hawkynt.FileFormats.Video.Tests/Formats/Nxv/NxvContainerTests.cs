using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Nxv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Nxv;

[TestFixture]
public sealed class NxvContainerTests {

  [TestCase("1.0.0", 8)]
  [TestCase("3.0.1", 2)]
  [TestCase("3.0.2", 3)]
  [Category("Unit")]
  public void SequenceMarkersSeparateAudioAndPictures(string version, int pictureSize) {
    var file = _Header(version).Concat(_Audio(uint.MaxValue, 65535))
      .Concat(_Audio(0, pictureSize)).Concat(new byte[pictureSize])
      .Concat(_Audio(uint.MaxValue, 1)).Concat(_Audio(1, pictureSize))
      .Concat(Enumerable.Repeat((byte)0x55, pictureSize)).ToArray();
    var container = NxvContainer.FromBytes(file);
    var streams = NxvContainer.Streams(container);
    var packets = NxvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[0].Width, Is.EqualTo(2));
      Assert.That(streams[0].Height, Is.EqualTo(2));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters(".mp3")));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 1, 0, 1, 1, 0 }));
      Assert.That(packets.Select(p => p.Data.Length), Is.EqualTo(new[] { 500, 500, pictureSize, 500, 500, pictureSize }));
      Assert.That(packets[0].Data.Span[0], Is.EqualTo(0x42));
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(_Audio(0, pictureSize)[500..]));
      Assert.That(packets[2].IsKeyFrame, Is.EqualTo(version != "3.0.2"));
      Assert.That(packets[5].Data.ToArray(), Is.EqualTo(Enumerable.Repeat((byte)0x55, pictureSize)));
      Assert.That(NxvContainer.ReadPackets(container, 0).Count(), Is.EqualTo(2));
      Assert.That(NxvContainer.ReadPackets(container, 1).Count(), Is.EqualTo(4));
      Assert.That(NxvContainer.ReadPackets(container, 2), Is.Empty);
      Assert.That(NxvContainer.Metadata(container).Streams.Count, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void FullAndHalfResolutionPicturesDecodeToRgb24() {
    var full = NxvContainer.FromBytes(_Header("1.0.0").Concat(_Audio(0, 8))
      .Concat(new byte[] { 0xF8, 0, 0x07, 0xE0, 0, 0x1F, 0xFF, 0xFF }).ToArray());
    var half = NxvContainer.FromBytes(_Header("3.0.1").Concat(_Audio(0, 2))
      .Concat(new byte[] { 0x07, 0xE0 }).ToArray());
    var decoder = NxvVideoDecoder.Create(NxvContainer.Streams(full)[0]);
    Assert.That(decoder.TryDecode(NxvContainer.ReadPackets(full, 0).Single(), out var picture), Is.True);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(picture.PixelData.ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255 }));
    decoder = NxvVideoDecoder.Create(NxvContainer.Streams(half)[0]);
    Assert.That(decoder.TryDecode(NxvContainer.ReadPackets(half, 0).Single(), out picture), Is.True);
    Assert.That(picture.Width, Is.EqualTo(2));
    Assert.That(picture.Height, Is.EqualTo(2));
    Assert.That(picture.PixelData.ToArray(), Is.EqualTo(new byte[] { 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void UnknownPictureLayoutIsNotInvented() {
    var container = NxvContainer.FromBytes(_Header("3.0.2"));
    var ex = Assert.Throws<NotSupportedException>(() => NxvVideoDecoder.Create(NxvContainer.Streams(container)[0]));
    Assert.That(ex!.Message, Does.Contain("3.0.2"));
    Assert.Throws<NotSupportedException>(() => NxvContainer.FromBytes(_Header("9.0.0")));
  }

  [Test]
  [Category("Unit")]
  public void NominalTimingComesFromWaveByteRateAndInterval() {
    var header = _Header("1.0.0");
    var audio = _Audio(0, 8);
    "RIFF"u8.CopyTo(audio);
    "WAVEfmt "u8.CopyTo(audio.AsSpan(8));
    BinaryPrimitives.WriteUInt32LittleEndian(audio.AsSpan(16), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(audio.AsSpan(20), 0x55);
    BinaryPrimitives.WriteUInt16LittleEndian(audio.AsSpan(22), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(audio.AsSpan(24), 44100);
    BinaryPrimitives.WriteUInt32LittleEndian(audio.AsSpan(28), 16000);
    var container = NxvContainer.FromBytes(header.Concat(audio).Concat(new byte[8]).ToArray());
    var streams = NxvContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams[0].FrameRate.ToDouble(), Is.EqualTo(16));
      Assert.That(streams[0].TimeBase.ToDouble(), Is.EqualTo(1d / 16));
      Assert.That(streams[1].TimeBase.ToDouble(), Is.EqualTo(1d / 16000));
      Assert.That(streams[1].SampleRate, Is.EqualTo(44100));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(NxvContainer.ReadPackets(container, 1).Single().Duration, Is.EqualTo(500));
      Assert.That(NxvContainer.Streams(NxvContainer.FromBytes(header))[0].FrameRate.IsKnown, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndInconsistentPacketsAreRefused() {
    var header = _Header("1.0.0");
    Assert.Throws<InvalidDataException>(() => NxvContainer.FromBytes(header[..511]));
    var partialAudio = NxvContainer.FromBytes(header.Concat(new byte[511]).ToArray());
    Assert.Throws<InvalidDataException>(() => NxvContainer.ReadPackets(partialAudio).ToArray());
    var partialPicture = NxvContainer.FromBytes(header.Concat(_Audio(0, 8)).Concat(new byte[7]).ToArray());
    Assert.Throws<InvalidDataException>(() => NxvContainer.ReadPackets(partialPicture).ToArray());
    var wrongSize = NxvContainer.FromBytes(header.Concat(_Audio(0, 2)).Concat(new byte[2]).ToArray());
    Assert.Throws<InvalidDataException>(() => NxvContainer.ReadPackets(wrongSize).ToArray());
    header[20] = 0;
    Assert.Throws<InvalidDataException>(() => NxvContainer.FromBytes(header));
  }

  [Test]
  [Category("Unit")]
  public void RegistryAdvertisesReaderOnly() {
    var entry = VideoFormatRegistry.AllFormats.Single(f => f.Name == "Nxv");
    Assert.Multiple(() => {
      Assert.That(entry.AllExtensions, Is.EqualTo(new[] { ".nxv" }));
      Assert.That(entry.SupportsWrite, Is.False);
      Assert.That(entry.VerifiedBy, Is.Empty);
      Assert.That(NxvContainer.MatchesSignature(_Header("1.0.0")), Is.True);
      Assert.That(NxvContainer.MatchesSignature(new byte[512]), Is.Null);
    });
  }

  private static byte[] _Header(string version) {
    var header = new byte[512];
    "NXV File"u8.CopyTo(header);
    System.Text.Encoding.ASCII.GetBytes(version).CopyTo(header, 12);
    header[20] = 2;
    header[21] = 2;
    header[23] = 0x87;
    header[0x87] = 2;
    return header;
  }

  private static byte[] _Audio(uint sequence, int pictureSize) {
    var packet = new byte[512];
    packet[0] = 0x42;
    packet[500] = 0xA5;
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(504), sequence);
    BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(508), (ushort)pictureSize);
    return packet;
  }
}
