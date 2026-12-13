using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Mp4.Tests;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Braw.Tests;

[TestFixture]
public sealed class BrawContainerTests {

  [TestCase("braw")]
  [TestCase("brxq")]
  [TestCase("brhq")]
  [TestCase("brst")]
  [TestCase("brlt")]
  [TestCase("brvl")]
  [TestCase("brvm")]
  [TestCase("brvn")]
  [TestCase("brs2")]
  [TestCase("brxh")]
  [TestCase("brp")]
  [Category("Unit")]
  public void KnownSampleEntryIdentifiesClipAndPreservesTag(string tag) {
    // ISO sample entries are four bytes; the issue's three-letter spelling is space padded.
    var fourCC = tag.PadRight(4);
    var file = Mp4TestContainer.Build(fourCC, 1920, 1080, [[1, 2, 3]]);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Braw));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo(fourCC));
      Assert.That(stream.Width, Is.EqualTo(1920));
      Assert.That(stream.Height, Is.EqualTo(1080));
      Assert.That(stream.CodecPrivateData.IsEmpty, Is.False);
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void IndexedTracksAndPacketsArePreserved(bool movieFirst) {
    byte[] frame = new byte[8192];
    "bmdf"u8.CopyTo(frame.AsSpan(4));
    var data = Mp4TestContainer.Build([
      new Mp4TestTrack { Codec = "brxq", Samples = [frame, [7, 8]], Timescale = 24 },
      new Mp4TestTrack { Handler = "soun", Codec = "sowt", Samples = [[9, 0, 10, 0]], Timescale = 48000 },
      new Mp4TestTrack { Handler = "meta", Codec = "mett", Samples = [[11, 12]] },
    ], movieFirst: movieFirst, brand: "qt  ");
    var clip = BrawContainer.FromBytes(data);
    var streams = BrawContainer.Streams(clip);
    Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Data }));
    Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(24, 1)));
    var packets = BrawContainer.ReadPackets(clip, 0).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { frame, new byte[] { 7, 8 } }));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long[] { 0, 1 }));
    Assert.That(BrawContainer.ReadPackets(clip, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 9, 0, 10, 0 }));
    Assert.That(BrawContainer.ReadPackets(clip, 2).Single().Data.ToArray(), Is.EqualTo(new byte[] { 11, 12 }));
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Braw));

    var path = Path.GetTempFileName();
    try {
      File.WriteAllBytes(path, data);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.Braw));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Unit")]
  public void PayloadMarkerAndNonVideoTagAreNotSignatures() {
    var data = Mp4TestContainer.Build([
      new Mp4TestTrack { Samples = [Encoding.ASCII.GetBytes("brxq")] },
      new Mp4TestTrack { Handler = "meta", Codec = "brxq", Samples = [[1]] },
    ]);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Mp4));
    Assert.Throws<InvalidDataException>(() => BrawContainer.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedMovieCannotIdentifyBraw() {
    var data = Mp4TestContainer.Build("brxq", 8, 4, [[1]]);
    Assert.That(BrawContainer.MatchesSignature(data.AsSpan(0, 20)), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => BrawContainer.FromSpan(data.AsSpan(0, 20)));
  }

  [Test]
  [Category("Unit")]
  public void SidecarIsSeparateJsonAndWritingIsNotAdvertised() {
    using var sidecar = new MemoryStream(Encoding.UTF8.GetBytes("""{"iso":800,"unknown":[1,2]}"""));
    using var parsed = BrawContainer.ReadSidecar(sidecar);
    Assert.That(parsed.RootElement.GetProperty("iso").GetInt32(), Is.EqualTo(800));
    Assert.That(parsed.RootElement.GetProperty("unknown").GetArrayLength(), Is.EqualTo(2));
    Assert.That(VideoFormatRegistry.ByExtension(".braw"), Does.Contain(VideoFormat.Braw));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Braw)!.SupportsWrite, Is.False);
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Braw, [], []));
  }
}
