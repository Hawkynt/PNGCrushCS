using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.R3d;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class RedcodeVideoDecoderTests {

  private static string _Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "R3d", name);

  private static readonly MediaStreamInfo _Stream = new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("REDV"), Width = 128, Height = 64,
  };

  [Test]
  [Category("Conformance")]
  public void ComponentPlanesMatchOpenJpegWithinTheIrreversibleTolerance() {
    var decoder = RedcodeVideoDecoder.Create(_Stream);
    Assert.That(decoder.TryDecodeComponents(new(0, File.ReadAllBytes(_Fixture("redcode-synthetic.jp2"))), out var components), Is.True);
    var expected = File.ReadAllBytes(_Fixture("redcode-synthetic.opj.rawl"));
    Assert.That((components.Width, components.Height, components.Planes.Length), Is.EqualTo((64, 32, 4)));
    var worst = 0;
    for (var c = 0; c < 4; ++c)
      for (var i = 0; i < 64 * 32; ++i)
        worst = Math.Max(worst, Math.Abs(components.Planes[c][i] - BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(2 * (c * 64 * 32 + i)))));
    // Irreversible 9/7 synthesis in floating point: one level, as OpenJPEG and FFmpeg disagree too.
    Assert.That(worst, Is.LessThanOrEqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void TheMosaicIsRebuiltFromTheGreensAndTheTwoDifferences() {
    var packet = File.ReadAllBytes(_Fixture("redcode-synthetic.jp2"));
    var decoder = RedcodeVideoDecoder.Create(_Stream);
    Assert.That(decoder.TryDecodeComponents(new(0, packet), out var components), Is.True);
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((128, 64, PixelFormat.Cfa16)));
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Grbg, 12)));
    int At(int x, int y) => BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(2 * (y * 128 + x)));
    foreach (var (x, y) in new[] { (0, 0), (5, 3), (63, 31), (20, 17) }) {
      var i = y * 64 + x;
      var green = (components.Planes[0][i] + components.Planes[3][i] + 1) >> 1;
      Assert.That(At(2 * x, 2 * y), Is.EqualTo(components.Planes[0][i]));
      Assert.That(At(2 * x + 1, 2 * y + 1), Is.EqualTo(components.Planes[3][i]));
      Assert.That(At(2 * x + 1, 2 * y), Is.EqualTo(Math.Clamp(green + 2 * (components.Planes[2][i] - 2048), 0, 4095)));
      Assert.That(At(2 * x, 2 * y + 1), Is.EqualTo(Math.Clamp(green + 2 * (components.Planes[1][i] - 2048), 0, 4095)));
    }
  }

  [Test]
  [Category("Unit")]
  public void AnR3dClipDecodesThroughTheRegistryWithItsAtomPadding() {
    byte[] packet = [.. File.ReadAllBytes(_Fixture("redcode-synthetic.jp2")), .. new byte[300]];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("REDV"), Width = 128, Height = 64,
      TimeBase = new(1, 24000), FrameRate = new(24000, 1001),
    };
    var clip = VideoIO.Mux<R3dWriter>([stream], [new CodedPacket(0, packet, 0, 0, 1001, true)]);
    var container = R3dContainer.FromBytes(clip);
    var described = R3dContainer.Streams(container)[0];
    var decoder = VideoFormatRegistry.CreateDecoder(described);
    Assert.That(decoder.TryDecode(R3dContainer.ReadPackets(container).Single(), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((described.Width, described.Height)));
  }

  [Test]
  [Category("Unit")]
  public void LaterGenerationsAndMalformedPacketsAreRefused() {
    var decoder = RedcodeVideoDecoder.Create(_Stream);
    Assert.Multiple(() => {
      Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
      // A RED2 frame payload: not a JP2 file.
      Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0, 0, 0, 0, 7, 0x54, 0x22 }), out _));
      var packet = File.ReadAllBytes(_Fixture("redcode-synthetic.jp2"));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet[..200]), out _));
      var three = (byte[])packet.Clone();
      BinaryPrimitives.WriteUInt16BigEndian(three.AsSpan(three.AsSpan().IndexOf("ihdr"u8) + 12), 3);
      Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, three), out _));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndBitFlippedPacketsEitherDecodeOrRefuseCleanly() {
    var original = File.ReadAllBytes(_Fixture("redcode-synthetic.jp2"));
    var decoder = RedcodeVideoDecoder.Create(_Stream);
    var random = new Random(1554);
    for (var trial = 0; trial < 300; ++trial) {
      var packet = (byte[])original.Clone();
      if (trial % 3 == 0)
        packet = packet[..random.Next(packet.Length)];
      else
        for (var flips = random.Next(1, 9); flips > 0; --flips)
          packet[random.Next(packet.Length)] ^= (byte)(1 << random.Next(8));
      try {
        _ = decoder.TryDecode(new(0, packet), out _);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  /// <summary>
  /// A RED ONE camera clip (samples.ffmpeg.org r3d/build#12_4k-ColorDots-T8-1-21-1.R3D measured)
  /// decoded to its planes here and by FFmpeg's r3d demuxer and jpeg2000 decoder.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void CameraPlanesMatchFFmpegsJpeg2000Decoder() {
    var sample = Environment.GetEnvironmentVariable("R3D_ORACLE_SAMPLE");
    if (string.IsNullOrEmpty(sample))
      Assert.Inconclusive("Set R3D_ORACLE_SAMPLE to a real RED1 R3D part.");
    FFmpegOracle.RequireAvailable();
    var container = R3dContainer.FromFile(new FileInfo(sample!));
    var decoder = RedcodeVideoDecoder.Create(R3dContainer.Streams(container)[0]);
    Assert.That(decoder.TryDecodeComponents(container.ReadVideoFrame(0), out var components), Is.True);
    var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(sample!, "rgba64le", maxFrames: 1);
    Assert.That(decoded, Is.True, output);
    var count = components.Width * components.Height;
    Assert.That(pictures.Length, Is.EqualTo(count * 8));
    var worst = 0;
    for (var i = 0; i < count; ++i)
      for (var c = 0; c < 4; ++c) {
        // FFmpeg widens twelve-bit samples to sixteen by shifting left four places.
        var reference = BinaryPrimitives.ReadUInt16LittleEndian(pictures.AsSpan(8 * i + 2 * c)) >> 4;
        worst = Math.Max(worst, Math.Abs(reference - components.Planes[c][i]));
      }
    Assert.That(worst, Is.LessThanOrEqualTo(1));
  }
}
