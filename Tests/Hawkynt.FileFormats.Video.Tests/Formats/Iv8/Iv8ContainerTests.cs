using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs;
using FileFormat.Iv8;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Iv8;

[TestFixture]
public sealed class Iv8ContainerTests {

  private static byte[] _Record(ushort type, ushort flags, int pts, byte[] payload) {
    var bytes = new byte[16 + payload.Length];
    BinaryPrimitives.WriteUInt16BigEndian(bytes, type);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)(12 + payload.Length));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), flags);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), pts);
    payload.CopyTo(bytes, 16);
    return bytes;
  }

  [Test]
  public void KnownSignatureDetectsIv8ButRenamingDoesNot() {
    byte[] header = [1, 1, 3, 0xB8, 0x80, 0x60];
    Assert.That(Iv8Container.MatchesSignature(header), Is.True);
    Assert.That(VideoFormatRegistry.Detect(header), Is.EqualTo(VideoFormat.Iv8));
    Assert.That(Iv8Container.MatchesSignature(new byte[64]), Is.Not.True);
    Assert.That(VideoFormatRegistry.ByExtension(".iv8"), Does.Contain(VideoFormat.Iv8));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Iv8)!.SupportsWrite, Is.False);
    Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.Iv8, [], []), Throws.TypeOf<NotSupportedException>());
  }

  [Test]
  public void FragmentsAndSkippedRecordsProduceOnePacketWithFirstPts() {
    byte[] first = [0, 0, 1];
    byte[] second = [0xB6, 0x10, 0xAB];
    byte[] predicted = [0, 0, 1, 0xB6, 0x50];
    byte[] bytes = [.. _Record(257, 0x8060, 12345, first),
      .. _Record(258, 0x80E0, 77, [0xAB]),
      .. _Record(257, 0x80E0, 999, second),
      .. _Record(257, 0x80E0, 15945, predicted)];
    var container = Iv8Container.FromBytes(bytes);
    var stream = Iv8Container.Streams(container).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("mp4v")));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 90000)));
    var packets = Iv8Container.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(first.Concat(second).ToArray()));
    Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(12345));
    Assert.That(packets[0].DecodeTimestamp, Is.Null);
    Assert.That(packets[0].Fragments, Is.EqualTo(new[] { 0, 3 }));
    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(predicted));
    Assert.That(packets[1].IsKeyFrame, Is.False);
    Assert.That(Iv8Container.ReadPackets(container, 1), Is.Empty);
    Assert.That(Iv8Container.ReadPackets(container).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 12345, 15945 }));
  }

  [Test]
  public void DamagedBoundaryDiscardsIncompleteFrameAndResynchronizes() {
    byte[] frame = [0, 0, 1, 0xB6, 0x10];
    byte[] bytes = [.. _Record(257, 0x8060, 5, [0, 0, 1]),
      .. new byte[4096], .. _Record(257, 0x80E0, 9000, frame)];
    var packet = Iv8Container.ReadPackets(Iv8Container.FromBytes(bytes)).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(frame));
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(9000));
  }

  [Test]
  public void InvalidSizeAndTruncationAreRefused() {
    Assert.That(() => Iv8Container.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
    var valid = _Record(257, 0x80E0, 0, [0, 0, 1, 0xB6, 0x10]);
    Assert.That(() => Iv8Container.FromBytes(valid[..^1]), Throws.TypeOf<InvalidDataException>());
    // A recording cut off mid-frame, or inside its last record, ends with the last whole frame.
    byte[] unfinished = [.. valid, .. _Record(257, 0x8060, 5, [0])];
    Assert.That(Iv8Container.ReadPackets(Iv8Container.FromBytes(unfinished)).Count(), Is.EqualTo(1));
    byte[] cutOff = [.. valid, .. _Record(257, 0x80E0, 5, [0, 0, 1, 0xB6, 0x50])[..^2]];
    Assert.That(Iv8Container.ReadPackets(Iv8Container.FromBytes(cutOff)).Count(), Is.EqualTo(1));
    var invalid = _Record(257, 0x80E0, 0, [1]);
    invalid[3] = 12;
    Assert.That(() => Iv8Container.FromBytes(invalid), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDecodesConstructedIv8Recording() {
    FFmpegOracle.RequireAvailable();
    const int size = 64;
    var rgb = new byte[size * size * 3];
    new Random(1443).NextBytes(rgb);
    var encoder = Mpeg4VideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mp4v"),
      Width = size, Height = size, FrameRate = new Rational(25, 1),
    });
    Assert.That(encoder.TryEncode(new RawImage {
      Width = size, Height = size, Format = PixelFormat.Rgb24, PixelData = rgb,
    }, 0, out var packet), Is.True);
    var payload = packet.Data.ToArray();
    var split = Math.Min(940, payload.Length - 1);
    byte[] bytes = [.. _Record(257, 0x8060, 0, payload[..split]),
      .. _Record(257, 0x80E0, 0, payload[split..])];
    var demuxed = Iv8Container.ReadPackets(Iv8Container.FromBytes(bytes)).Single();
    Assert.That(demuxed.Data.ToArray(), Is.EqualTo(payload));
    var stream = Iv8Container.Streams(Iv8Container.FromBytes(bytes)).Single();
    Assert.That(stream.Width, Is.EqualTo(size));
    Assert.That(stream.Height, Is.EqualTo(size));
    var directory = Directory.CreateTempSubdirectory("iv8-oracle");
    try {
      var file = Path.Combine(directory.FullName, "clip.iv8");
      File.WriteAllBytes(file, bytes);
      var (decoded, detail) = FFmpegOracle.TryDecodeFirstFrame(file, size, size, "iv8");
      Assert.That(decoded, Is.True, detail);
    } finally {
      directory.Delete(recursive: true);
    }
  }
  // The upstream FATE file deliberately ends in a damaged frame. The first 23 complete
  // packets have published independent checksums, and are sufficient to test framing
  // without assuming that a truncated final frame is safe to return.
  [Test]
  [Category("Regression")]
  public void RealFateRecordingMatchesPublishedPacketReference() {
    var path = Environment.GetEnvironmentVariable("IV8_FATE_SAMPLE");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Inconclusive("Set IV8_FATE_SAMPLE to https://fate-suite.ffmpeg.org/iv8/zzz-partial.mpg.");

    (long Pts, int Size, uint Adler32)[] expected = [
      (0, 20883, 0x347191e2u),
      (3600, 20882, 0xe1573905u),
      (7200, 20894, 0xd54f516au),
      (10800, 20891, 0x1b5c5039u),
      (14400, 20883, 0x8e785b4du),
      (18000, 20870, 0xd26ca1f6u),
      (21600, 21448, 0x946f5b2bu),
      (25200, 21433, 0xb18687c5u),
      (28800, 20865, 0xc0eb3fceu),
      (32399, 20842, 0x9d0728bau),
      (35999, 20878, 0xf60f5deeu),
      (39600, 20866, 0x3bde568fu),
      (43200, 20884, 0x22736993u),
      (46800, 20860, 0xf56f2fcau),
      (50400, 20872, 0xf39e3cb3u),
      (53999, 20835, 0xa3c4363bu),
      (57600, 20905, 0x552853d1u),
      (61200, 20874, 0xed0b91ecu),
      (64799, 20877, 0xe1623e01u),
      (68399, 20933, 0x19906564u),
      (72000, 20891, 0x3d064fd3u),
      (75600, 20834, 0xcb774dbcu),
      (79200, 20870, 0xbc536589u),
    ];
    var container = Iv8Container.FromBytes(File.ReadAllBytes(path!));
    var stream = Iv8Container.Streams(container).Single();
    Assert.That(stream.Width, Is.EqualTo(704));
    Assert.That(stream.Height, Is.EqualTo(576));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 90000)));
    var packets = Iv8Container.ReadPackets(container).Take(expected.Length).ToArray();
    Assert.That(packets, Has.Length.EqualTo(expected.Length));
    for (var i = 0; i < expected.Length; ++i) {
      var packet = packets[i];
      Assert.That(packet.Data.Length, Is.EqualTo(expected[i].Size), $"packet {i} length");
      Assert.That(_Adler32(packet.Data.Span), Is.EqualTo(expected[i].Adler32), $"packet {i} payload");
      Assert.That(packet.PresentationTimestamp - packets[0].PresentationTimestamp, Is.EqualTo(expected[i].Pts), $"packet {i} relative PTS");
      Assert.That(packet.IsKeyFrame, Is.True, $"packet {i} key flag");
    }
  }

  private static uint _Adler32(ReadOnlySpan<byte> bytes) {
    // FFmpeg framecrc seeds av_adler32_update with zero, not the zlib default of one.
    const uint modulus = 65521;
    uint a = 0, b = 0;
    foreach (var value in bytes) {
      a = (a + value) % modulus;
      b = (b + a) % modulus;
    }

    return (b << 16) | a;
  }

  [Test]
  [Category("Unit")]
  public void DamagedRecordingsAreReadOrRefusedCleanly() {
    byte[] bytes = [.. _Record(257, 0x8060, 0, [0, 0, 1, 0xB6, 0x10, 1, 2]), .. _Record(258, 0x0000, 0, [9, 9, 9]),
      .. _Record(257, 0x80E0, 0, [3, 4]), .. _Record(257, 0x80E0, 3600, [0, 0, 1, 0xB6, 0x50])];
    MalformedInputProbe.Run(bytes, static data => {
      foreach (var packet in Iv8Container.ReadPackets(Iv8Container.FromBytes(data)))
        _ = packet.Data.Length;
    });
  }

  [Test]
  [Category("Unit")]
  public void Iv8IsReadOnlyAndMuxingIsRefusedByName() {
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Iv8)!.SupportsWrite, Is.False);
    Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.Iv8, [], []),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("Iv8"));
  }
}
