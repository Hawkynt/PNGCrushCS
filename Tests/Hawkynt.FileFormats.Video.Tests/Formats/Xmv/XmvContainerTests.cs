using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Xmv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Xmv;

/// <summary>
/// Microsoft Xbox XMV: detection, the header, packets of several frames with their audio slices, the
/// word swap and coding-tool rewrite that turn the pictures into plain WMV2, damage, the writer, and
/// the opt-in comparison with FFmpeg on real films.
/// </summary>
[TestFixture]
public sealed class XmvContainerTests {

  private const int _WIDTH = 64;
  private const int _HEIGHT = 48;

  // ============================================================================================
  // A test-side XMV builder, written from the wire layout and independent of XmvWriter
  // ============================================================================================

  private sealed record Track(ushort Compression, ushort Channels, int SampleRate, ushort Bits, ushort Flags = 0);

  private sealed record Frame(byte[] Wmv2, uint Delta);

  /// <summary>One packet: its frames, the audio bytes of each track, and the coding-tool word if any.</summary>
  private sealed record Packet(Frame[] Frames, byte[][] Audio, uint? Tools = null, int StatedFrames = -1);

  private static byte[] _Stored(byte[] wmv2) {
    var stored = new byte[Math.Max(4, (wmv2.Length + 3) / 4 * 4)];
    wmv2.CopyTo(stored, 0);
    for (var at = 0; at < stored.Length; at += 4)
      Array.Reverse(stored, at, 4);
    return stored;
  }

  private static byte[] _PacketBytes(Packet packet, int tracks) {
    using var video = new MemoryStream();
    if (packet.Tools is { } tools)
      video.Write(BitConverter.GetBytes(tools));
    foreach (var frame in packet.Frames) {
      var stored = _Stored(frame.Wmv2);
      video.Write(BitConverter.GetBytes((uint)(stored.Length / 4 - 1) | frame.Delta << 17));
      video.Write(stored);
    }

    using var output = new MemoryStream();
    output.Write(new byte[4]); // next packet size, patched by the caller
    var count = packet.StatedFrames >= 0 ? packet.StatedFrames : packet.Frames.Length;
    output.Write(BitConverter.GetBytes((uint)(video.Length + 4 * tracks) | (uint)count << 23 | (packet.Tools != null ? 0x80000000u : 0)));
    output.Write(new byte[4]);
    for (var t = 0; t < tracks; ++t)
      output.Write(BitConverter.GetBytes((uint)packet.Audio[t].Length));
    output.Write(video.ToArray());
    for (var t = 0; t < tracks; ++t)
      output.Write(packet.Audio[t]);
    return output.ToArray();
  }

  private static byte[] _Build(Track[] tracks, params Packet[] packets) {
    var bodies = packets.Select(p => _PacketBytes(p, tracks.Length)).ToArray();
    for (var i = 0; i + 1 < bodies.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(bodies[i], (uint)bodies[i + 1].Length);

    var headerSize = 36 + 12 * tracks.Length;
    using var output = new MemoryStream();
    output.Write(BitConverter.GetBytes(bodies.Length > 1 ? (uint)bodies[1].Length : 0));
    output.Write(BitConverter.GetBytes((uint)(headerSize + (bodies.Length > 0 ? bodies[0].Length : 0))));
    output.Write(BitConverter.GetBytes(0x10000u));
    output.Write("xobX"u8);
    output.Write(BitConverter.GetBytes(2u));
    output.Write(BitConverter.GetBytes((uint)_WIDTH));
    output.Write(BitConverter.GetBytes((uint)_HEIGHT));
    output.Write(BitConverter.GetBytes(1234u));
    output.Write(BitConverter.GetBytes((ushort)tracks.Length));
    output.Write(new byte[2]);
    foreach (var track in tracks) {
      output.Write(BitConverter.GetBytes(track.Compression));
      output.Write(BitConverter.GetBytes(track.Channels));
      output.Write(BitConverter.GetBytes(track.SampleRate));
      output.Write(BitConverter.GetBytes(track.Bits));
      output.Write(BitConverter.GetBytes(track.Flags));
    }

    foreach (var body in bodies)
      output.Write(body);
    return output.ToArray();
  }

  private static MediaStreamInfo _Wmv2Stream(int width = _WIDTH, int height = _HEIGHT) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("WMV2"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _Moving(int width, int height, int step) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      var inside = x >= 4 + step * 3 && x < 30 + step * 3 && y >= 6 + step && y < 30 + step;
      pixels[at] = inside ? (byte)220 : (byte)(40 + x);
      pixels[at + 1] = inside ? (byte)200 : (byte)(90 + y);
      pixels[at + 2] = inside ? (byte)30 : (byte)(160 - x);
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  /// <summary>WMV2 pictures from this package's encoder, with the stream that describes them.</summary>
  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(int count, int width = _WIDTH, int height = _HEIGHT) {
    var encoder = Wmv2VideoEncoder.Create(_Wmv2Stream(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      Assert.That(encoder.TryEncode(_Moving(width, height, i), i, out var packet), Is.True);
      packets.Add(packet);
    }
    return (encoder.DescribeStream(), packets);
  }

  private static byte[] _Audio(int length, byte seed) {
    var bytes = new byte[length];
    for (var i = 0; i < bytes.Length; ++i)
      bytes[i] = (byte)(seed + i * 7);
    return bytes;
  }

  // ============================================================================================
  // Detection and header
  // ============================================================================================

  [TestCase(".xmv")]
  [TestCase(".fmv")]
  [TestCase(".pss")]
  [Category("Unit")]
  public void TheSignatureDecidesWhateverTheFileIsCalled(string extension) {
    var (_, packets) = _Encode(1);
    var bytes = _Build([], new Packet([new(packets[0].Data.ToArray(), 0)], [], 0x40));
    Assert.Multiple(() => {
      Assert.That(XmvContainer.MatchesSignature(bytes), Is.True);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Xmv));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Xmv)!.AllExtensions, Does.Contain(extension));
    });
  }

  [TestCase(0u)]
  [TestCase(5u)]
  [Category("Unit")]
  public void AVersionOutsideOneToFourIsNoXmv(uint version) {
    var (_, packets) = _Encode(1);
    var bytes = _Build([], new Packet([new(packets[0].Data.ToArray(), 0)], [], 0x40));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), version);
    Assert.Multiple(() => {
      Assert.That(XmvContainer.MatchesSignature(bytes), Is.Null);
      Assert.Throws<InvalidDataException>(() => XmvContainer.FromBytes(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderDescribesAWmv2StreamAndItsAudioTracks() {
    var (encoded, packets) = _Encode(1);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var bytes = _Build(
      [new(0x0069, 2, 48000, 4, 1), new(0x0001, 1, 22050, 16)],
      new Packet([new(packets[0].Data.ToArray(), 0)], [_Audio(72, 1), _Audio(100, 2)], tools));
    var container = XmvContainer.FromBytes(bytes);
    var streams = XmvContainer.Streams(container);

    Assert.That(streams, Has.Count.EqualTo(3));
    var video = streams[0];
    var adpcm = streams[1];
    var pcm = streams[2];
    Assert.Multiple(() => {
      Assert.That(video.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(video.Codec, Is.EqualTo(CodecTag.FromCharacters("WMV2")));
      Assert.That((video.Width, video.Height), Is.EqualTo((_WIDTH, _HEIGHT)));
      Assert.That(video.TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(VideoFormatRegistry.CreateDecoder(video), Is.InstanceOf<Wmv2VideoDecoder>());
      Assert.That(Wmv2VideoDecoder.ExtensionOf(video).ToArray(), Is.EqualTo(XmvContainer.ToWmv2Extension(tools)));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(video.CodecPrivateData.Span), Is.EqualTo(44u), "a BITMAPINFOHEADER counting the extension");

      Assert.That(adpcm.Codec.Value, Is.EqualTo(0x0069u));
      Assert.That(adpcm.CodecId, Is.EqualTo("adpcm_ima_xbox"));
      Assert.That((adpcm.Channels, adpcm.SampleRate, adpcm.BitsPerSample), Is.EqualTo((2, 48000, 4)));
      Assert.That(adpcm.Name, Is.EqualTo("5.1 front left/right"));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(adpcm.CodecPrivateData.Span[12..]), Is.EqualTo(72), "block align");

      Assert.That(pcm.Codec.Value, Is.EqualTo(0x0001u));
      Assert.That((pcm.Channels, pcm.SampleRate, pcm.BitsPerSample), Is.EqualTo((1, 22050, 16)));
      Assert.That(XmvContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromMilliseconds(1234)));
    });
  }

  // ============================================================================================
  // The coding-tool word
  // ============================================================================================

  /// <summary>XMV bit 0 (quarter-sample motion) to 5 (per-macroblock tables) become WMV2 bits 15 to 10.</summary>
  [TestCase(0, 15)]
  [TestCase(1, 14)]
  [TestCase(2, 13)]
  [TestCase(3, 12)]
  [TestCase(4, 11)]
  [TestCase(5, 10)]
  [Category("Unit")]
  public void EachToolFlagMovesToItsWmv2Bit(int xmvBit, int wmv2Bit) {
    var extension = XmvContainer.ToWmv2Extension(1u << xmvBit | 1u << 6);
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32BigEndian(extension), Is.EqualTo(1u << wmv2Bit | 1u << 7));
      Assert.That(XmvContainer.FromWmv2Extension(extension), Is.EqualTo(1u << xmvBit | 1u << 6));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheSliceCountMovesToBitsNineToSeven() {
    var extension = XmvContainer.ToWmv2Extension(5u << 6 | 0x15);
    var word = BinaryPrimitives.ReadUInt32BigEndian(extension);
    Assert.Multiple(() => {
      Assert.That(word >> 7 & 7, Is.EqualTo(5u));
      Assert.That(word >> 16, Is.Zero, "XMV states no frame rate or bit rate");
      Assert.That(XmvContainer.FromWmv2Extension(extension), Is.EqualTo(5u << 6 | 0x15));
    });
  }

  // ============================================================================================
  // Packets
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void PicturesComeOutAsPlainWmv2AndDecodeLikeTheEncodersOwn() {
    var (encoded, packets) = _Encode(7);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var frames = packets.Select((p, i) => new Frame(p.Data.ToArray(), i == 0 ? 0u : 40u)).ToArray();
    var bytes = _Build([], new Packet(frames[..3], [], tools), new Packet(frames[3..], []));

    var container = XmvContainer.FromBytes(bytes);
    var video = XmvContainer.Streams(container)[0];
    var demuxed = XmvContainer.ReadPackets(container).ToArray();
    Assert.That(demuxed, Has.Length.EqualTo(7));

    var reference = Wmv2VideoDecoder.Create(encoded);
    var decoder = VideoFormatRegistry.CreateDecoder(video);
    for (var i = 0; i < 7; ++i) {
      var original = packets[i].Data.ToArray();
      var data = demuxed[i].Data.ToArray();
      Assert.Multiple(() => {
        Assert.That(demuxed[i].StreamIndex, Is.Zero);
        Assert.That(data[..original.Length], Is.EqualTo(original), $"picture {i} bytes");
        Assert.That(data[original.Length..], Is.All.Zero, $"picture {i} padding");
        Assert.That(demuxed[i].PresentationTimestamp, Is.EqualTo(40L * i));
        Assert.That(demuxed[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame), $"picture {i} key flag");
      });
      Assert.That(reference.TryDecode(packets[i], out var expected), Is.True);
      Assert.That(decoder.TryDecode(demuxed[i], out var actual), Is.True);
      Assert.That(actual.PixelData, Is.EqualTo(expected.PixelData), $"picture {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void AudioIsSlicedEvenlyAcrossThePacketsFramesInWholeBlocks() {
    var (encoded, packets) = _Encode(3);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var frames = packets.Select(p => new Frame(p.Data.ToArray(), 33)).ToArray();
    // Five stereo blocks over three frames: a third is 120 bytes, cut down to one 72-byte block,
    // and the last frame takes the rest.
    var audio = _Audio(5 * 72, 9);
    var bytes = _Build([new(0x0069, 2, 44100, 4)], new Packet(frames, [audio], tools));

    var demuxed = XmvContainer.ReadPackets(XmvContainer.FromBytes(bytes)).ToArray();
    Assert.That(demuxed.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1, 0, 1 }));
    var sound = demuxed.Where(static p => p.StreamIndex == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(sound.Select(static p => p.Data.Length), Is.EqualTo(new[] { 72, 72, 216 }));
      Assert.That(sound.SelectMany(static p => p.Data.ToArray()), Is.EqualTo(audio));
      Assert.That(sound.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 64, 128 }));
      Assert.That(sound.Select(static p => p.Duration), Is.EqualTo(new long?[] { 64, 64, 192 }));
      Assert.That(demuxed.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 33, 66, 99 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void APacketOfNoughtFramesHoldsOnlyAudio() {
    var (encoded, packets) = _Encode(1);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var bytes = _Build(
      [new(0x0001, 1, 8000, 16)],
      new Packet([], [_Audio(40, 3)]),
      new Packet([new(packets[0].Data.ToArray(), 0)], [_Audio(20, 4)], tools));

    var container = XmvContainer.FromBytes(bytes);
    var demuxed = XmvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(demuxed.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1 }));
      Assert.That(demuxed.Select(static p => p.Data.Length), Is.EqualTo(new[] { 40, packets[0].Data.Length + 3 & ~3, 20 }));
      Assert.That(demuxed[2].PresentationTimestamp, Is.EqualTo(20), "PCM counts samples");
      Assert.That(Wmv2VideoDecoder.ExtensionOf(XmvContainer.Streams(container)[0]).ToArray(),
        Is.EqualTo(XmvContainer.ToWmv2Extension(tools)), "the coding tools of a later packet describe the stream");
    });
  }

  [Test]
  [Category("Unit")]
  public void ALaterTrackStatedEmptyTakesThePreviousTracksSize() {
    var (encoded, packets) = _Encode(1);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var first = _Audio(72, 1);
    var second = _Audio(72, 2);
    var packet = _PacketBytes(new Packet([new(packets[0].Data.ToArray(), 0)], [first, second], tools), 2);
    // State the second track empty; FFmpeg reads it as long as the first.
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), 0);
    var bytes = _Build([new(0x0069, 2, 48000, 4), new(0x0069, 2, 48000, 4)]);
    bytes = [.. bytes, .. packet];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)bytes.Length);

    var demuxed = XmvContainer.ReadPackets(XmvContainer.FromBytes(bytes)).ToArray();
    Assert.Multiple(() => {
      Assert.That(demuxed.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 2 }));
      Assert.That(demuxed[2].Data.ToArray(), Is.EqualTo(second));
    });
  }

  [Test]
  [Category("Unit")]
  public void OneStreamCanBeReadOnItsOwn() {
    var (encoded, packets) = _Encode(2);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var bytes = _Build(
      [new(0x0069, 1, 22050, 4)],
      new Packet(packets.Select(p => new Frame(p.Data.ToArray(), 50)).ToArray(), [_Audio(72, 5)], tools));
    var container = XmvContainer.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(XmvContainer.ReadPackets(container, 0).Select(static p => p.StreamIndex), Is.EqualTo(new[] { 0, 0 }));
      Assert.That(XmvContainer.ReadPackets(container, 1).Select(static p => p.Data.Length), Is.EqualTo(new[] { 36, 36 }));
      Assert.That(XmvContainer.ReadPackets(container, 2), Is.Empty);
    });
  }

  // ============================================================================================
  // Damage
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void AShortHeaderIsRefused()
    => Assert.Throws<InvalidDataException>(() => XmvContainer.FromBytes(new byte[35]));

  [Test]
  [Category("Unit")]
  public void ATrackWithoutChannelsIsRefused() {
    var bytes = _Build([new(0x0069, 0, 48000, 4)]);
    Assert.Throws<InvalidDataException>(() => XmvContainer.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void TrackDescriptorsPastTheEndAreRefused() {
    var bytes = _Build([]);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 4);
    Assert.Throws<InvalidDataException>(() => XmvContainer.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AFirstPacketEndingInsideTheHeaderIsRefused() {
    var bytes = _Build([new(0x0069, 2, 48000, 4)]);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 40);
    Assert.Throws<InvalidDataException>(() => XmvContainer.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AFrameOverrunningItsPacketAbandonsTheRestOfThatPacketOnly() {
    var (encoded, packets) = _Encode(4);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var bytes = _Build(
      [new(0x0069, 1, 22050, 4)],
      new Packet([new(packets[0].Data.ToArray(), 40), new(packets[1].Data.ToArray(), 40)], [_Audio(72, 1)], tools),
      new Packet([new(packets[2].Data.ToArray(), 40), new(packets[3].Data.ToArray(), 40)], [_Audio(72, 2)]));
    // The second frame header of the first packet: header, 16-byte packet header, tool word, first frame.
    var second = 48 + 16 + 4 + 4 + ((packets[0].Data.Length + 3) & ~3);
    var words = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(second)) & 0x1FFFF;
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(second), (words + 64) | 40u << 17);

    var demuxed = XmvContainer.ReadPackets(XmvContainer.FromBytes(bytes)).ToArray();
    Assert.Multiple(() => {
      // The first frame and its audio slice, then nothing more of that packet; the next is whole.
      Assert.That(demuxed.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1, 0, 1 }));
      Assert.That(demuxed.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 40, 80, 120 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideAFrameEndsWithTheFramesBeforeTheCut() {
    var (encoded, packets) = _Encode(3);
    var tools = XmvContainer.FromWmv2Extension(Wmv2VideoDecoder.ExtensionOf(encoded));
    var bytes = _Build([], new Packet(packets.Select(p => new Frame(p.Data.ToArray(), 40)).ToArray(), [], tools));
    var demuxed = XmvContainer.ReadPackets(XmvContainer.FromBytes(bytes[..^8])).ToArray();
    Assert.That(demuxed, Has.Length.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void APacketSmallerThanItsHeaderIsRefused() {
    var bytes = _Build([new(0x0069, 2, 48000, 4)]);
    bytes = [.. bytes, .. new byte[16]];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 4));
    var container = XmvContainer.FromBytes(bytes);
    Assert.Throws<InvalidDataException>(() => XmvContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void VideoTooShortForItsTracksOverheadIsRefused() {
    var bytes = _Build([new(0x0069, 2, 48000, 4)], new Packet([], [_Audio(72, 1)], StatedFrames: 1));
    // The packet states no video at all, four bytes less than its one track's overhead.
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48 + 4), 1u << 23);
    var container = XmvContainer.FromBytes(bytes);
    Assert.Throws<InvalidDataException>(() => XmvContainer.ReadPackets(container).ToArray());
  }

  // ============================================================================================
  // Writer
  // ============================================================================================

  private static MediaStreamInfo _AdpcmStream(int index) => new() {
    Index = index,
    Kind = MediaStreamKind.Audio,
    Codec = new CodecTag(0x0069),
    Channels = 2,
    SampleRate = 48000,
    BitsPerSample = 4,
    TimeBase = new Rational(1, 48000),
  };

  [Test]
  [Category("Unit")]
  public void WhatTheWriterWritesComesBackPacketForPacket() {
    var (encoded, packets) = _Encode(6);
    var audio = _AdpcmStream(1);
    var written = new List<CodedPacket>();
    foreach (var (packet, i) in packets.Select((p, i) => (p, i))) {
      written.Add(packet);
      written.Add(new(1, _Audio(72 * (i + 1), (byte)i)));
    }

    var bytes = VideoIO.Mux<XmvWriter>([encoded, audio], written);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Xmv));
    var container = XmvContainer.FromBytes(bytes);
    var streams = XmvContainer.Streams(container);
    var read = XmvContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That((streams[0].Width, streams[0].Height), Is.EqualTo((_WIDTH, _HEIGHT)));
      Assert.That(Wmv2VideoDecoder.ExtensionOf(streams[0]).ToArray()[2..],
        Is.EqualTo(Wmv2VideoDecoder.ExtensionOf(encoded).ToArray()[2..]), "the coding tools survive; frame and bit rate are not XMV's");
      Assert.That((streams[1].Codec.Value, streams[1].Channels, streams[1].SampleRate), Is.EqualTo((0x69u, 2, 48000)));
      Assert.That(read.Select(static p => p.StreamIndex), Is.EqualTo(written.Select(static p => p.StreamIndex)));
      for (var i = 0; i < read.Length; ++i) {
        var expected = written[i].Data.ToArray();
        Assert.That(read[i].Data.ToArray()[..expected.Length], Is.EqualTo(expected), $"packet {i}");
      }
      Assert.That(read.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 40, 80, 120, 160, 200 }), "25 frames a second in milliseconds");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheWriterRefusesWhatXmvCannotHold() {
    var (encoded, _) = _Encode(1);
    var mpeg = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MP42"), Width = 64, Height = 48 };
    var bare = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("WMV2"), Width = 64, Height = 48 };
    var mp3 = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = new CodecTag(0x0055), Channels = 2, SampleRate = 44100 };
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => XmvWriter.Create([mpeg], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => XmvWriter.Create([bare], VideoMetadata.Empty), "no extension header");
      Assert.Throws<NotSupportedException>(() => XmvWriter.Create([encoded, mp3], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => XmvWriter.Create([encoded, _AdpcmStream(1), _AdpcmStream(2)], VideoMetadata.Empty));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheWriterRefusesPicturesFurtherApartThanXmvCanState() {
    var (encoded, packets) = _Encode(2);
    var writer = XmvWriter.Create([encoded], VideoMetadata.Empty);
    writer.WritePacket(packets[0] with { PresentationTimestamp = 0 });
    // 1000 frames at 25 a second is 40 seconds, beyond the 32767 ms a frame header can state.
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packets[1] with { PresentationTimestamp = 1000 }));
  }

  [TestCase(176, 144)]
  [TestCase(100, 60)]
  [Category("Conformance")]
  public void FFmpegDecodesWhatTheWriterWritesToTheSamePicturesAsThisDecoder(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var (encoded, packets) = _Encode(20, width, height);
    var bytes = VideoIO.Mux<XmvWriter>([encoded], packets);

    var stream = VideoFormatRegistry.ReadStreams(bytes)[0];
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var ours = new List<byte>();
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, 0))
      if (decoder.TryDecode(packet, out var picture))
        ours.AddRange(picture.PixelData);

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".xmv");
    try {
      File.WriteAllBytes(path, bytes);
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Has.Length.EqualTo(20 * (width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2))));
      Assert.That(ours.ToArray(), Is.EqualTo(samples));
    } finally {
      File.Delete(path);
    }
  }

  // ============================================================================================
  // Real films
  // ============================================================================================

  /// <summary>Opt-in: point <c>XMV_SAMPLES</c> at films from <c>samples.ffmpeg.org/game-formats/xmv</c>.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs real XMV films; point XMV_SAMPLES at them.")]
  public void EveryPictureOfARealXmvFilmMatchesFFmpeg()
    => RealSampleComparison.Run("XMV_SAMPLES", Wmv2VideoDecoder.Accepts, "yuv420p");

  /// <summary>Opt-in: every packet of every stream against ffprobe's, by size, SHA-256, timestamp and key flag.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs real XMV films; point XMV_SAMPLES at them.")]
  public void EveryPacketOfARealXmvFilmMatchesFFprobe() {
    var directory = Environment.GetEnvironmentVariable("XMV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set XMV_SAMPLES to a directory holding real XMV films.");
    FFmpegOracle.RequireAvailable();
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");

    var total = 0;
    foreach (var path in Directory.GetFiles(directory!).OrderBy(static p => p, StringComparer.Ordinal)) {
      var bytes = File.ReadAllBytes(path);
      if (XmvContainer.MatchesSignature(bytes) != true)
        continue;

      var info = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
      foreach (var argument in new[] {
        "-v", "error", "-f", "xmv", "-fflags", "+noparse+nofillin", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path,
      })
        info.ArgumentList.Add(argument);
      using var process = Process.Start(info)!;
      var errors = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, errors.Result);

      using var json = JsonDocument.Parse(output);
      var expected = json.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      var ours = XmvContainer.ReadPackets(XmvContainer.FromBytes(bytes)).ToArray();
      var name = Path.GetFileName(path);
      Assert.That(ours, Has.Length.EqualTo(expected.Length), name);
      for (var i = 0; i < ours.Length; ++i) {
        var theirs = expected[i];
        var context = $"{name} packet {i}";
        Assert.Multiple(() => {
          Assert.That(ours[i].StreamIndex, Is.EqualTo(theirs.GetProperty("stream_index").GetInt32()), context);
          Assert.That(ours[i].Data.Length, Is.EqualTo(int.Parse(theirs.GetProperty("size").GetString()!)), context);
          Assert.That("SHA256:" + Convert.ToHexStringLower(SHA256.HashData(ours[i].Data.Span)), Is.EqualTo(theirs.GetProperty("data_hash").GetString()), context);
          if (ours[i].StreamIndex == 0) {
            Assert.That(ours[i].PresentationTimestamp, Is.EqualTo(theirs.GetProperty("pts").GetInt64()), context);
            Assert.That(ours[i].IsKeyFrame, Is.EqualTo(theirs.GetProperty("flags").GetString()!.Contains('K')), context);
          }
        });
      }

      TestContext.Out.WriteLine($"{name}: {ours.Length} packets identical to ffprobe's");
      total += ours.Length;
    }

    TestContext.Out.WriteLine($"{total} packets identical");
  }
}
