using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.Nxv, streams, packets), Is.EqualTo(file));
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

  [TestCase("1.0.0", 8)]
  [TestCase("3.0.1", 2)]
  [Category("Unit")]
  public void GivenRgb565Pixels_WhenDecodedAndReencoded_ThenTheWordsMatch(string version, int size) {
    byte[] colors = [0x67, 0xAC, 0xF9, 0xDD, 0x05, 0x27, 0xAF, 0x82];
    var file = _Header(version).Concat(_Audio(0, size)).Concat(colors[..size]).ToArray();
    var container = NxvContainer.FromBytes(file);
    var stream = NxvContainer.Streams(container)[0];
    var packet = NxvContainer.ReadPackets(container, 0).Single();
    Assert.That(VideoFormatRegistry.CreateDecoder(stream).TryDecode(packet, out var frame), Is.True);
    Assert.That(VideoFormatRegistry.CreateEncoder(stream).TryEncode(frame, 42, out var encoded), Is.True);
    Assert.That(encoded.PresentationTimestamp, Is.EqualTo(42));
    Assert.That(encoded.Data.ToArray(), Is.EqualTo(colors[..size]));
  }

  [TestCase(1, 3, "4FA295FF3F6BF3BA2E8DA38DB7C47E12359FEE1BEDD4E7DC6C8929F28E4F9532")]
  [TestCase(2, 2, "F58EACE7ADAF4F9B7F4307F99B4C8ADDBBAEF5E4A36F47469ECFF4AEA6453F79")]
  [TestCase(4, 1, "6F7365B579B2BA2E3B1ACC8029CD1C9F18808DFDB02F8994ACB351A59242921F")]
  [Category("Unit")]
  public void GivenNativeMedia_WhenAnNxvIsAuthored_ThenItMatchesNxvBuilder(int interval, int pictureCount, string sha256) {
    ReadOnlyMemory<byte>[] frames = new ReadOnlyMemory<byte>[3];
    for (var frame = 0; frame < frames.Length; ++frame) {
      var pixels = new byte[32];
      for (var i = 0; i < 16; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), (ushort)((frame * 16 + i) * 1237 + 7));
      frames[frame] = pixels;
    }

    var audio = Enumerable.Range(0, 1507).Select(static i => (byte)(13 * i + 1)).ToArray();
    var bytes = NxvWriter.WriteRgb565(4, 4, interval, frames, audio);
    Assert.That(Convert.ToHexString(SHA256.HashData(bytes)), Is.EqualTo(sha256));
    var container = NxvContainer.FromBytes(bytes);
    var packets = NxvContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Count(p => p.StreamIndex == 0), Is.EqualTo(pictureCount));
    Assert.That(packets.Count(p => p.StreamIndex == 1), Is.EqualTo(pictureCount * interval));
    var remux = VideoFormatRegistry.Mux(VideoFormat.Nxv, NxvContainer.Streams(container), packets);
    Assert.That(remux, Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void GivenMarkedAudio_WhenThePictureIsMissingOrInvalid_ThenMuxingFails() {
    var container = NxvContainer.FromBytes(_Header("1.0.0").Concat(_Audio(0, 8)).Concat(new byte[8]).ToArray());
    var streams = NxvContainer.Streams(container);
    var packets = NxvContainer.ReadPackets(container).ToArray();
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.Mux(VideoFormat.Nxv, streams, [packets[0]]));
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.Mux(VideoFormat.Nxv, streams, [packets[1], packets[0]]));
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.Mux(VideoFormat.Nxv, streams, [packets[0], packets[1] with { Data = new byte[7] }]));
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
  public void RegistryAdvertisesDemuxAndMux() {
    var entry = VideoFormatRegistry.AllFormats.Single(f => f.Name == "Nxv");
    Assert.Multiple(() => {
      Assert.That(entry.AllExtensions, Is.EqualTo(new[] { ".nxv" }));
      Assert.That(entry.SupportsWrite, Is.True);
      Assert.That(entry.VerifiedBy, Is.Empty);
      Assert.That(NxvContainer.MatchesSignature(_Header("1.0.0")), Is.True);
      Assert.That(NxvContainer.MatchesSignature(new byte[512]), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void CorruptedFilesFailCleanly() {
    var file = _Header("1.0.0").Concat(_Audio(0, 8)).Concat(new byte[8]).Concat(_Audio(1, 8)).Concat(new byte[8]).ToArray();
    var random = new Random(1475);
    for (var trial = 0; trial < 600; ++trial) {
      var corrupt = (byte[])file.Clone();
      switch (trial % 4) {
        case 0:
          corrupt = corrupt[..random.Next(corrupt.Length)];
          break;
        case 1:
          for (var flips = random.Next(1, 6); flips > 0; --flips)
            corrupt[random.Next(corrupt.Length)] ^= (byte)(1 << random.Next(8));
          break;
        case 2:
          // Huge declared geometry.
          corrupt[20 + random.Next(4)] = (byte)random.Next(256);
          break;
        default:
          // Huge declared picture length after an audio block.
          BinaryPrimitives.WriteUInt16LittleEndian(corrupt.AsSpan(512 + 508), (ushort)random.Next(9, 65536));
          break;
      }
      try {
        var container = NxvContainer.FromBytes(corrupt);
        var streams = NxvContainer.Streams(container);
        foreach (var packet in NxvContainer.ReadPackets(container)) {
          Assert.That(packet.Data.Length, Is.LessThanOrEqualTo(corrupt.Length));
          if (packet.StreamIndex == 0 && NxvVideoDecoder.Accepts(streams[0]))
            NxvVideoDecoder.Create(streams[0]).TryDecode(packet, out _);
        }
      } catch (InvalidDataException) {
        // A clean refusal.
      } catch (NotSupportedException) {
        // An unknown version, or the undocumented 3.0.2 raster, refused by name.
      }
    }
  }

  /// <summary>
  /// The public Bear.nxv (samples.ffmpeg.org <c>internets/nxv/</c>, version 1.0.0, MD5
  /// 34887804ae111b1ea0a4967291d65900). No program decodes NXV to compare against, so the pictures
  /// were inspected by eye (a bear in a river with gulls, upright, natural colour) and the first
  /// one's hash pins that result. Concatenated, the 500-byte audio blocks are an MP3 stream FFmpeg
  /// reads as 16 kHz stereo.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void PublicBearSampleDecodesEveryPicture() {
    var directory = Environment.GetEnvironmentVariable("NXV_SAMPLES");
    var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "Bear.nxv");
    if (path == null || !File.Exists(path))
      Assert.Inconclusive("Set NXV_SAMPLES to a directory holding Bear.nxv.");

    var bytes = File.ReadAllBytes(path!);
    var container = NxvContainer.FromBytes(bytes);
    var streams = NxvContainer.Streams(container);
    var decoder = NxvVideoDecoder.Create(streams[0]);
    var encoder = VideoFormatRegistry.CreateEncoder(streams[0]);
    var pictures = 0;
    string? first = null;
    foreach (var packet in NxvContainer.ReadPackets(container, 0)) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True, $"picture {pictures}");
      Assert.That((picture.Width, picture.Height), Is.EqualTo((128, 128)));
      Assert.That(encoder.TryEncode(picture, null, out var encoded), Is.True);
      Assert.That(encoded.Data.Span.SequenceEqual(packet.Data.Span), Is.True, $"picture {pictures}");
      first ??= Convert.ToHexString(MD5.HashData(picture.PixelData));
      ++pictures;
    }
    var audio = NxvContainer.ReadPackets(container, 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(pictures, Is.EqualTo(201));
      Assert.That(first, Is.EqualTo("4912F2FC3EF4C511F4B3EB5BEE9AD06A"));
      Assert.That(audio, Has.Length.EqualTo(402));
      Assert.That(audio.All(static a => a.Data.Length == 500), Is.True);
    });
    var remux = VideoFormatRegistry.Mux(VideoFormat.Nxv, streams, NxvContainer.ReadPackets(container));
    Assert.That(remux.AsSpan().SequenceEqual(bytes), Is.True);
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
