using System;
using System.IO;
using System.Linq;
using FileFormat.Avi.Tests;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Mjpeg;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// The source-generated registry: that containers and codecs are discovered, that they are two
/// separate tables, and that nothing in the path uses reflection to get at either.
/// </summary>
[TestFixture]
public sealed class VideoFormatRegistryTests {

  [Test]
  [Category("Unit")]
  public void EveryContainerIsRegistered() {
    var names = VideoFormatRegistry.AllFormats.Select(e => e.Format).ToList();

    Assert.That(names, Does.Contain(VideoFormat.Avi));
    Assert.That(names, Does.Contain(VideoFormat.Mjpeg));
  }

  [Test]
  [Category("Unit")]
  public void EveryCodecIsRegistered() {
    var names = VideoFormatRegistry.AllCodecs.Select(c => c.CodecName).ToList();

    Assert.That(names, Does.Contain("Motion JPEG"));
    Assert.That(names, Does.Contain("Uncompressed (BI_RGB)"));
    Assert.That(names, Does.Contain("Apple ProRes"));
    Assert.That(names, Does.Contain("Avid DNxHD / DNxHR (SMPTE VC-3)"));
  }

  [Test]
  [Category("Unit")]
  public void EveryEncoderIsRegisteredUnderItsDecodersOwnName() {
    var encoders = VideoFormatRegistry.AllEncoders.ToList();
    var decoders = VideoFormatRegistry.AllCodecs.Select(c => c.CodecName).ToHashSet(StringComparer.Ordinal);

    Assert.That(encoders, Is.Not.Empty);
    Assert.Multiple(() => {
      // The shared name is what joins the two tables; a codec that spelt itself differently in each
      // direction would be two codecs to anything reading the registry, this package's own README
      // check included.
      foreach (var encoder in encoders)
        Assert.That(decoders, Does.Contain(encoder.CodecName), $"'{encoder.CodecName}' encodes but no decoder answers to that name");

      // Only among the encoders that have a code. CodecTag.None is the absence of one, not a code
      // two encoders could both claim, and the registry routes a tagless stream by what each encoder
      // Accepts rather than by its tag; the test below holds that routing to naming one of them.
      Assert.That(
        encoders.Where(static e => e.Codec != CodecTag.None).Select(static e => e.Codec).ToList(),
        Is.Unique,
        "two encoders claim the same four-character code");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheTaglessEncodersAreToldApartByWhatTheStreamSaysItIs() {
    // Two encoders carry no four-character code: the uncompressed one and v210x. Nothing in the tag
    // separates them, so a stream that names v210x has to reach the v210x encoder and one that names
    // no codec at all has to reach the uncompressed one. Routed the other way round, a caller asking
    // for v210x silently gets uncompressed packets that decode as a picture and are not one.
    var tagless = VideoFormatRegistry.AllEncoders.Where(static e => e.Codec == CodecTag.None).ToList();
    Assert.That(tagless.Select(static e => e.CodecName), Is.Unique);

    var v210x = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.None,
      CodecId = "v210x",
      Width = 4,
      Height = 2,
    };
    var uncompressed = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.None,
      Width = 4,
      Height = 2,
      BitsPerPixel = 24,
    };

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateEncoder(v210x), Is.InstanceOf<V210XVideoEncoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(uncompressed), Is.InstanceOf<RawVideoEncoder>());
    });
  }

  [Test]
  [Category("Unit")]
  public void AnEncoderIsBuiltForACodeSomethingWrites() {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("v210"),
      Width = 12,
      Height = 4,
    };

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
      Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.InstanceOf<IVideoPacketEncoder>());
    });
  }

  /// <summary>
  /// A code this package decodes and does not write is refused by name, and the refusal says what is
  /// on offer instead.
  /// </summary>
  /// <remarks>
  /// The example is H.264 because it is a stated boundary rather than a gap waiting to be filled:
  /// the modern lossy codecs are read and not written back, and the README says so. This used to name
  /// ProRes, which stopped being an example of anything the day a ProRes encoder went in — a test
  /// whose subject can acquire the property it asserts the absence of will fail for a good reason one
  /// day, and that is the worst kind of red.
  /// </remarks>
  [Test]
  [Category("Unit")]
  public void ACodeNothingWritesIsRefusedByName() {
    // The code is one nothing claims, rather than a real codec that happens to have no encoder yet.
    // This test used to name avc1, which meant it went red the day H.264 gained a writer -- the day it
    // should have been celebrating. What it is actually about is the refusal: an unwritable code comes
    // back named, with the encoders that do exist listed beside it.
    var stream = new MediaStreamInfo {
      Index = 3,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("zzzz"),
      Width = 176,
      Height = 144,
    };

    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream));
    Assert.Multiple(() => {
      Assert.That(failure!.Message, Does.Contain("zzzz"));
      Assert.That(failure.Message, Does.Contain("Encoders present"));
    });
  }

  [Test]
  [Category("Unit")]
  public void ACodecIsFoundForAProResStream() {
    // The registry chooses a codec from the stream's tag alone, without building one, which is what
    // lets a caller ask whether a file can be decoded before committing to decoding it.
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("apcn"),
      Width = 176,
      Height = 144,
    };

    Assert.That(VideoFormatRegistry.AllCodecs.Any(c => c.Accepts(stream)), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void ACodecIsFoundForADnxHdStream() {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("AVdn"),
      Width = 1920,
      Height = 1080,
    };

    Assert.That(VideoFormatRegistry.AllCodecs.Any(c => c.Accepts(stream)), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void AnAviIsDetectedByItsBytes() {
    var container = AviTestContainer.Build("MJPG", 8, 4, 24, [AviReaderTests._Jpeg(0)]);

    Assert.That(VideoFormatRegistry.Detect(container), Is.EqualTo(VideoFormat.Avi));
  }

  [Test]
  [Category("Unit")]
  public void AWaveIsNotAnAvi() {
    // Both are RIFF. Only the form type at offset 8 tells them apart, which is why the container
    // gets an opinion of its own rather than a four-byte signature.
    var wave = AviTestContainer.Build("MJPG", 8, 4, 24, [AviReaderTests._Jpeg(0)]);
    wave[8] = (byte)'W';
    wave[9] = (byte)'A';
    wave[10] = (byte)'V';
    wave[11] = (byte)'E';

    Assert.That(VideoFormatRegistry.Detect(wave), Is.EqualTo(VideoFormat.Unknown));
  }

  [Test]
  [Category("Unit")]
  public void ARawMotionJpegStreamIsNotDetectedByItsBytes() {
    // Deliberately. A single-frame .mjpg is a valid JPEG byte for byte, so a signature here would
    // claim every photograph in existence.
    Assert.That(VideoFormatRegistry.Detect(AviReaderTests._Jpeg(0)), Is.EqualTo(VideoFormat.Unknown));
  }

  [Test]
  [Category("Unit")]
  public void AContainerWithoutASignatureIsStillReachedByItsName() {
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mjpg");
    try {
      File.WriteAllBytes(path, AviReaderTests._Jpeg(0));

      Assert.That(VideoFormatRegistry.DecodeFrames(new FileInfo(path)).Count(), Is.EqualTo(1));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Unit")]
  public void ExtensionsAndMediaTypesReachTheirContainers() {
    Assert.That(VideoFormatRegistry.ByExtension(".avi"), Does.Contain(VideoFormat.Avi));
    Assert.That(VideoFormatRegistry.ByExtension("mjpeg"), Does.Contain(VideoFormat.Mjpeg));
    Assert.That(VideoFormatRegistry.ByMimeType("video/x-msvideo"), Is.EqualTo(VideoFormat.Avi));
    Assert.That(VideoFormatRegistry.ByMimeType("video/x-motion-jpeg"), Is.EqualTo(VideoFormat.Mjpeg));
  }

  [Test]
  [Category("Unit")]
  public void ACodecIsChosenByTheStreamsTagAndNothingElse() {
    var motionJpeg = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG") };
    var uncompressed = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.None };

    Assert.That(VideoFormatRegistry.CanDecode(motionJpeg), Is.True);
    Assert.That(VideoFormatRegistry.CanDecode(uncompressed), Is.True);
    Assert.That(VideoFormatRegistry.CreateDecoder(motionJpeg), Is.InstanceOf<FileFormat.Codecs.MotionJpegDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void AnUnknownCodecIsRefusedByItsFourCharacterCode() {
    // EVC, which nothing here decodes. The codecs this test used to name were VP9, AV1 and VVC, and it had
    // to be given another one when each gained a decoder — a test that stands for "a code nothing reads"
    // has to keep being given a code nothing reads.
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("EVC1"),
      Handler = CodecTag.FromCharacters("evc1"),
    };

    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);

    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream));
    Assert.That(failure!.Message, Does.Contain("EVC1"));
    Assert.That(failure.Message, Does.Contain("evc1"));
  }

  [Test]
  [Category("Unit")]
  public void ADecoderIsBuiltFreshForEachWalk() {
    // Decoders carry state for the codecs that need it, so two walks of the same stream must not
    // share one — the second would begin holding whatever the first left behind.
    var container = MjpegReader.FromBytes(AviReaderTests._Jpeg(0));
    var stream = MjpegContainer.Streams(container)[0];

    var first = VideoIO.Decode(MjpegContainer.ReadPackets(container), stream, VideoFormatRegistry.CreateDecoder);

    Assert.That(first.Count(), Is.EqualTo(1));
    Assert.That(first.Count(), Is.EqualTo(1), "a second enumeration walks the same stream again");
  }

  [Test]
  [Category("Unit")]
  public void EveryContainerWithAMuxerCanBeWrittenByNameAtRunTime() {
    // Readers need not have writers: BRAW has no published writing contract. The generated writer
    // identities are independent of the runtime mux delegates, so compare those two views rather
    // than requiring every reader to be writable.
    var formats = VideoFormatRegistry.AllFormats.ToArray();
    var expected = formats.Where(static e => Enum.IsDefined(typeof(VideoFormat), e.Name + "Writer")).ToArray();
    Assert.That(expected, Is.Not.Empty);
    Assert.Multiple(() => {
      Assert.That(formats.Single(static e => e.Format == VideoFormat.Imd).SupportsWrite, Is.True, "IMD is writable (#1913).");
      Assert.That(formats.Where(static e => e.SupportsWrite).Select(static e => e.Format),
        Is.EquivalentTo(expected.Select(static e => e.Format)));
      Assert.That(VideoFormatRegistry.WritableFormats.Select(static e => e.Format),
        Is.EquivalentTo(expected.Select(static e => e.Format)));

      foreach (var entry in formats) {
        var hasWriter = Enum.IsDefined(typeof(VideoFormat), entry.Name + "Writer");
        Assert.That(entry.MuxFiles != null, Is.EqualTo(hasWriter), entry.Name);
        if (!hasWriter) {
          var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(entry.Format, [], []));
          Assert.That(failure!.Message, Does.Contain(entry.Name));
        }
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void VideoGramIsWrittenByTheRunTimeMuxer() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Data, TimeBase = new(1, 1000) };
    var file = VideoFormatRegistry.Mux(VideoFormat.Vgm, [stream], [new CodedPacket(0, new byte[] { 1, 2, 3 }, PresentationTimestamp: 5)]);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Vgm));
  }

  [Test]
  [Category("Unit")]
  public void TheReadOnlyTyContainerRefusesMuxingByName() {
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Ty), Is.Not.Null);
    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Ty, [], []));
    Assert.That(failure!.Message, Does.Contain("Ty"));
  }

  [Test]
  [Category("Unit")]
  public void ReadOnlyEmblazeMuxIsRefusedByName() {
    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Emblaze, [], []));
    Assert.That(failure!.Message, Does.Contain("Emblaze"));
  }

  [Test]
  [Category("Unit")]
  public void ArrirawMuxRefusesAStreamWithoutItsLegacyCodecIdentity() {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("AR12"),
      Width = 8,
      Height = 2,
    };

    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Arriraw, [stream], []));
    Assert.That(failure!.Message, Does.Contain("ARRIRAW"));
  }

  [Test]
  [Category("Unit")]
  public void NxvMuxRequiresAnOriginalHeader() {
    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Nxv, [], []));
    Assert.That(failure!.Message, Does.Contain("original 512-byte header"));
  }

  [Test]
  [Category("Unit")]
  public void ReadOnlyMvrRefusesRuntimeMuxing() {
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Mvr)!.SupportsWrite, Is.False);
    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Mvr, [], []));
    Assert.That(failure!.Message, Does.Contain("Mvr"));
  }

  [Test]
  [Category("Unit")]
  public void ARunTimeMuxProducesWhatTheTypedMuxDoes() {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("I420"),
      Width = 4,
      Height = 2,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };
    var packets = new[] { new CodedPacket(0, new byte[12], PresentationTimestamp: 0, IsKeyFrame: true) };

    var byName = VideoFormatRegistry.Mux(VideoFormat.Yuv4Mpeg, [stream], packets);
    var typed = VideoIO.Mux<FileFormat.Yuv4Mpeg.Yuv4MpegWriter>([stream], packets);
    Assert.That(byName, Is.EqualTo(typed));
  }
}
