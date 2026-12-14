using System;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Mp4;
using FileFormat.Mp4.Tests;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>Container-level coverage only: these arbitrary payloads are not VDOWave pictures.</summary>
[TestFixture]
public sealed class VdoWaveTransportTests {

  [TestCase("VDOM")]
  [TestCase("VDOW")]
  [Category("Unit")]
  public void AviThroughMatroskaPreservesTagBitmapHeaderAndPackets(string fourCC) {
    byte[][] samples = [[0x12, 0x34, 0x56], [0xAB, 0xCD]];
    var avi = AviTestContainer.Build(fourCC, 64, 48, 24, samples, palette: [0xDE, 0xAD, 0xBE, 0xEF]);
    var source = VideoFormatRegistry.ReadStreams(avi).Single();
    Assert.That(source.Codec, Is.EqualTo(CodecTag.FromCharacters(fourCC)));
    Assert.That(source.CodecPrivateData.Length, Is.EqualTo(44));
    var mkv = VideoIO.Mux<MatroskaWriter>([source], VideoFormatRegistry.ReadPackets(avi));
    var track = VideoFormatRegistry.ReadStreams(mkv).Single();

    Assert.Multiple(() => {
      Assert.That(track.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(track.Codec, Is.EqualTo(source.Codec));
      Assert.That(track.CodecPrivateData.ToArray(), Is.EqualTo(source.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(mkv).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
    });

    var back = VideoIO.Mux<AviWriter>([track], VideoFormatRegistry.ReadPackets(mkv));
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.ReadStreams(back).Single().CodecPrivateData.ToArray(),
        Is.EqualTo(source.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(back).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
    });
    _AssertUnsupported(source, fourCC);
    _AssertUnsupported(track, fourCC);
  }

  [TestCase("VDOM")]
  [TestCase("VDOW")]
  [Category("Unit")]
  public void VisualSampleEntryAndPacketsSurviveIsoMediaRemux(string fourCC) {
    byte[][] samples = [[1, 2, 3], [4, 5]];
    var file = Mp4TestContainer.Build([new Mp4TestTrack {
      Codec = fourCC,
      Samples = samples,
      SyncSamples = [1],
    }]);
    var source = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That(source.Codec, Is.EqualTo(CodecTag.FromCharacters(fourCC)));
    var copy = VideoIO.Mux<Mp4Writer>([source], VideoFormatRegistry.ReadPackets(file));
    var track = VideoFormatRegistry.ReadStreams(copy).Single();
    Assert.Multiple(() => {
      Assert.That(track.Codec, Is.EqualTo(source.Codec));
      Assert.That(track.CodecPrivateData.ToArray(), Is.EqualTo(source.CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.ReadPackets(copy).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
    });
    _AssertUnsupported(track, fourCC);
  }

  [TestCase("VDOM")]
  [TestCase("VDOW")]
  [Category("Unit")]
  public void AviBitmapHeaderIsNotAQuickTimeSampleEntry(string fourCC) {
    var avi = AviTestContainer.Build(fourCC, 64, 48, 24, [[1, 2, 3]]);
    var source = VideoFormatRegistry.ReadStreams(avi).Single();
    Assert.Throws<NotSupportedException>(() =>
      VideoIO.Mux<Mp4Writer>([source], VideoFormatRegistry.ReadPackets(avi)));
  }

  private static void _AssertUnsupported(MediaStreamInfo stream, string fourCC) {
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message,
      Does.Contain(fourCC));
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message,
      Does.Contain(fourCC));
  }
}
