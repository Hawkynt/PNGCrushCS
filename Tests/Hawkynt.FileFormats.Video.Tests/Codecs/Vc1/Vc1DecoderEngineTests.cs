using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;

namespace FileFormat.Codecs.Vc1.Tests;

/// <summary>
/// The VC-1 decoder converted from FFmpeg: start-code framing, the Advanced profile headers, the refusals, the
/// size limits, range mapping and a decode whose result was captured from FFmpeg.
/// </summary>
/// <remarks>
/// Bit-exactness against FFmpeg on real files (Simple, Main, Complex, Advanced progressive, interlaced frame and
/// field pictures) is measured with the samples outside the tree; these tests hold what can be stated with
/// synthetic data.
/// </remarks>
[TestFixture]
public sealed class Vc1DecoderEngineTests {

  private const int _WIDTH = 48;
  private const int _HEIGHT = 32;
  private const int _FRAMES = 6;

  // ------------------------------------------------------------------------------------------
  // Start codes and emulation prevention
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheNextStartCodeIsFoundAfterTheCurrentOne() {
    byte[] data = [0x00, 0x00, 0x01, 0x0F, 0xAA, 0x00, 0x00, 0x00, 0x01, 0x0E, 0x55];

    Assert.Multiple(() => {
      Assert.That(Vc1StartCodes.FindNextMarker(data, 4), Is.EqualTo(6));
      Assert.That(Vc1StartCodes.ReadMarker(data, 6), Is.EqualTo(Vc1DecoderContext.Vc1CodeEntryPoint));
      Assert.That(Vc1StartCodes.FindNextMarker(data, 10), Is.EqualTo(data.Length));
    });
  }

  [Test]
  [Category("Unit")]
  public void AMarkerIsNotReadPastTheEndOfAShortPacket()
    => Assert.That(Vc1StartCodes.IsMarker(Vc1StartCodes.ReadMarker([0x00, 0x00, 0x01], 0)), Is.False);

  [Test]
  [Category("Unit")]
  public void EmulationPreventionIsRemovedOnlyBeforeAByteBelowFour() {
    byte[] escaped = [0x11, 0x00, 0x00, 0x03, 0x01, 0x00, 0x00, 0x03, 0x04, 0x22];

    Assert.That(Vc1StartCodes.Unescape(escaped), Is.EqualTo(new byte[] { 0x11, 0x00, 0x00, 0x01, 0x00, 0x00, 0x03, 0x04, 0x22 }));
  }

  [Test]
  [Category("Unit")]
  public void EscapingRoundTripsAndLeavesNoStartCodeBehind() {
    var random = new Random(421);
    for (var trial = 0; trial < 200; ++trial) {
      var payload = new byte[random.Next(1, 64)];
      for (var i = 0; i < payload.Length; ++i)
        payload[i] = (byte)(random.Next(3) == 0 ? random.Next(4) : 0);
      payload[^1] = 0x80;

      var escaped = Vc1AdvancedSyntax.Escape(payload);

      for (var i = 0; i + 2 < escaped.Length; ++i)
        Assert.That(escaped[i] == 0 && escaped[i + 1] == 0 && escaped[i + 2] <= 2, Is.False, $"trial {trial} at {i}");
      Assert.That(Vc1StartCodes.Unescape(escaped), Is.EqualTo(payload), $"trial {trial}");
    }
  }

  // ------------------------------------------------------------------------------------------
  // Advanced profile headers
  // ------------------------------------------------------------------------------------------

  [TestCase(48, 32, 0)]
  [TestCase(1920, 1080, 3)]
  [TestCase(8192, 8192, 4)]
  [Category("Unit")]
  public void TheWrittenSequenceAndEntryPointAreReadBack(int width, int height, int level) {
    var context = new Vc1DecoderContext();

    context.InitializeFromExtradata(Vc1AdvancedSyntax.SequenceAndEntryPoint(width, height));

    Assert.Multiple(() => {
      Assert.That(context.Profile, Is.EqualTo(Vc1DecoderContext.ProfileAdvanced));
      Assert.That(context.Level, Is.EqualTo(level));
      Assert.That(context.MaxCodedWidth, Is.EqualTo(width));
      Assert.That(context.MaxCodedHeight, Is.EqualTo(height));
      Assert.That(context.CodedWidth, Is.EqualTo(width));
      Assert.That(context.CodedHeight, Is.EqualTo(height));
      Assert.That(context.Interlace, Is.Zero);
      Assert.That(context.ClosedEntry, Is.EqualTo(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void CodecPrivateDataWithoutAnEntryPointIsRefused() {
    var headers = Vc1AdvancedSyntax.SequenceAndEntryPoint(_WIDTH, _HEIGHT);
    var sequenceOnly = headers[..Vc1StartCodes.FindNextMarker(headers, 4)];

    Assert.Throws<InvalidDataException>(() => new Vc1DecoderContext().InitializeFromExtradata(sequenceOnly));
  }

  [Test]
  [Category("Unit")]
  public void AnAdvancedStreamWhosePrivateDataIsForeignIsRefusedByName() {
    var stream = _Stream("WVC1", [0x00, 0x00, 0x01, 0x0F, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x01, 0x0E, 0xFF, 0xFF, 0xFF, 0xFF]);

    var refusal = Assert.Throws<NotSupportedException>(() => Vc1VideoDecoder.Create(stream));

    Assert.That(refusal!.Message, Does.Contain("Advanced"));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals and limits
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void APacketWithoutAFrameStartCodeIsRefused() {
    var decoder = Vc1VideoDecoder.Create(_Stream("WVC1", Vc1AdvancedSyntax.SequenceAndEntryPoint(_WIDTH, _HEIGHT)));

    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x00, 0x00, 0x01, 0x0B, 0x12, 0x34 }), out _));
  }

  [TestCase("WVC1")]
  [TestCase("WMV3")]
  [Category("Unit")]
  public void ATruncatedPictureIsRefusedRatherThanShownHalfDecoded(string code) {
    var (stream, packets) = _Encode(code);
    var decoder = Vc1VideoDecoder.Create(stream);
    var first = packets[0].Data.ToArray();

    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, first[..(first.Length / 2)]), out _));
  }

  [TestCase(8193, 16)]
  [TestCase(16, 8193)]
  [TestCase(int.MaxValue, int.MaxValue)]
  [Category("Unit")]
  public void AnAbsurdContainerSizeIsRefusedBeforeAnythingIsAllocated(int width, int height) {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("WMV3"),
      Width = width, Height = height, CodecPrivateData = new byte[] { 0x40, 0x01, 0x00, 0x1D },
    };

    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => Vc1VideoDecoder.Create(stream));
      Assert.Throws<NotSupportedException>(() => Vc1VideoEncoder.Create(stream));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnOddSizeIsRefusedForTheAdvancedProfile() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("WVC1"), Width = 17, Height = 16,
    };

    var refusal = Assert.Throws<NotSupportedException>(() => Vc1VideoEncoder.Create(stream));

    Assert.That(refusal!.Message, Does.Contain("even"));
  }

  // ------------------------------------------------------------------------------------------
  // Output
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void RangeMappingIsAppliedToTheOutputAsSmpte421Defines() {
    // RANGE_MAPY = 3 and RANGE_MAPUV = 5 (6.2.15, 6.2.16): Y' = clip(((Y - 128) * (R + 9) + 4) >> 3) + 128).
    var (stream, packets) = _Encode("WVC1");
    var frameUnit = _FrameUnit(packets[0].Data.ToArray());

    var plain = _DecodeFirst(Vc1AdvancedSyntax.SequenceAndEntryPoint(_WIDTH, _HEIGHT), frameUnit);
    var mapped = _DecodeFirst(_HeadersWithRangeMapping(3, 5), frameUnit);

    var lumaSize = _WIDTH * _HEIGHT;
    for (var i = 0; i < plain.Length; ++i) {
      var map = i < lumaSize ? 3 : 5;
      var expected = Math.Clamp(((((plain[i] - 128) * (map + 9)) + 4) >> 3) + 128, 0, 255);
      Assert.That(mapped[i], Is.EqualTo(expected), $"sample {i}");
    }
  }

  [TestCase("WVC1", "5bb4e7a75407429a05eef6c9c5cbcaa85797a1df0eb9954e3605df3f2802e42c")]
  [TestCase("WMV3", "b41110284b561f85fbdff016e3e5d336f5a17dbba673bdf049529b07c472bd16")]
  [Category("Unit")]
  public void AnEncodedClipDecodesToWhatFFmpegDecodedItTo(string code, string sha256) {
    // The expected hash is that of the yuv420p frames FFmpeg 9.1 decoded from the same packets
    // (ffmpeg -i clip -fps_mode passthrough -f rawvideo -pix_fmt yuv420p).
    var (stream, packets) = _Encode(code);
    var decoder = Vc1VideoDecoder.Create(stream);
    var pictures = new List<byte>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var frame))
        pictures.AddRange(frame.PixelData);
    foreach (var frame in decoder.Flush())
      pictures.AddRange(frame.PixelData);

    Assert.Multiple(() => {
      Assert.That(pictures, Has.Count.EqualTo(_FRAMES * _WIDTH * _HEIGHT * 3 / 2));
      Assert.That(Convert.ToHexString(SHA256.HashData(pictures.ToArray())).ToLowerInvariant(), Is.EqualTo(sha256));
    });
  }

  // ------------------------------------------------------------------------------------------
  // Helpers
  // ------------------------------------------------------------------------------------------

  private static MediaStreamInfo _Stream(string code, byte[] privateData) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(code),
    Width = _WIDTH, Height = _HEIGHT, CodecPrivateData = privateData,
  };

  /// <summary>Six pictures (I, P, B, P, B, P) of a moving pattern, through the encoder this decoder is paired with.</summary>
  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(string code) {
    var encoder = Vc1VideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(code),
      Width = _WIDTH, Height = _HEIGHT, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < _FRAMES; ++i) {
      var pixels = new byte[_WIDTH * _HEIGHT * 3];
      for (var y = 0; y < _HEIGHT; ++y)
        for (var x = 0; x < _WIDTH; ++x) {
          var at = ((y * _WIDTH) + x) * 3;
          pixels[at] = (byte)((x * 5) + (i * 9));
          pixels[at + 1] = (byte)((y * 7) - (i * 3));
          pixels[at + 2] = (byte)(((x ^ y) * 4) + (i * 17));
        }
      if (encoder.TryEncode(new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgb24, PixelData = pixels }, i, out var packet))
        packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    return (encoder.DescribeStream(), packets);
  }

  private static byte[] _FrameUnit(byte[] packet) {
    for (var at = 0; at < packet.Length; at = Vc1StartCodes.FindNextMarker(packet, at + 4))
      if (Vc1StartCodes.ReadMarker(packet, at) == Vc1DecoderContext.Vc1CodeFrame)
        return packet[at..Vc1StartCodes.FindNextMarker(packet, at + 4)];
    throw new InvalidDataException("The packet holds no frame unit.");
  }

  private static byte[] _DecodeFirst(byte[] headers, byte[] frameUnit) {
    var decoder = Vc1VideoDecoder.Create(_Stream("WVC1", headers));
    var shown = decoder.TryDecode(new(0, frameUnit), out var frame);
    var flushed = decoder.Flush().ToList();
    return (shown ? frame : flushed[0]).PixelData;
  }

  /// <summary>The headers <see cref="Vc1AdvancedSyntax"/> writes, with RANGE_MAPY and RANGE_MAPUV set in the entry point.</summary>
  private static byte[] _HeadersWithRangeMapping(int mapY, int mapUv) {
    var headers = Vc1AdvancedSyntax.SequenceAndEntryPoint(_WIDTH, _HEIGHT);
    var entryPointAt = Vc1StartCodes.FindNextMarker(headers, 4);
    var entryPoint = new FileFormat.Codecs.Vc1.Vc1BitWriter();
    entryPoint.WriteBits(0b0100000, 7); // BROKEN_LINK, CLOSED_ENTRY = 1, PANSCAN, REFDIST, LOOPFILTER, FASTUVMC, EXTENDED_MV
    entryPoint.WriteBits(0, 2); // DQUANT
    entryPoint.WriteBits(0, 2); // VSTRANSFORM, OVERLAP
    entryPoint.WriteBits(0, 2); // QUANTIZER
    entryPoint.WriteBit(false); // CODED_SIZE_FLAG
    entryPoint.WriteBit(true);
    entryPoint.WriteBits(mapY, 3);
    entryPoint.WriteBit(true);
    entryPoint.WriteBits(mapUv, 3);
    return [.. headers[..entryPointAt], .. Vc1AdvancedSyntax.Unit(Vc1DecoderContext.Vc1CodeEntryPoint, entryPoint)];
  }
}
