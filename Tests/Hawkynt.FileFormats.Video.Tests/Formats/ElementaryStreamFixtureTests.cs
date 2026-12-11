using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.H261Video;
using FileFormat.Mpeg4Video;
using FileFormat.VvcVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>
/// Small cuts of real elementary streams, checked against what ffprobe n9.1 reports for them.
/// </summary>
/// <remarks>
/// Where the fixtures come from is stated in the test project file. Each case is one a hand-built
/// stream had not exercised and a real file broke: H.261 start codes off byte boundaries, a VVC
/// sequence parameter set with general constraints present, and an MPEG-4 Studio profile VOL.
/// </remarks>
[TestFixture]
public sealed class ElementaryStreamFixtureTests {

  private static byte[] _Fixture(string name)
    => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Elementary", name));

  [Test]
  [Category("Unit")]
  public void H261StartCodesOffByteBoundaries_SplitAsFFmpegAndDecode() {
    var raw = _Fixture("qcifhall28-six.h261");
    var container = H261VideoContainer.FromBytes(raw);
    var packets = H261VideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(packets.Select(static p => p.Data.Length), Is.EqualTo(new[] { 1459, 575, 184, 367, 726, 1343 }));
      Assert.That(H261VideoContainer.Streams(container)[0].Width, Is.EqualTo(176));
      Assert.That(H261VideoContainer.Streams(container)[0].Height, Is.EqualTo(144));
      Assert.That(packets[0].IsKeyFrame, Is.True);
    });

    // Packets cut partway into a start code still go back out, and still decode.
    Assert.That(VideoIO.Mux<H261VideoWriter>(H261VideoContainer.Streams(container), packets), Is.EqualTo(raw));
    var pictures = VideoFormatRegistry.DecodeFrames(raw).ToList();
    Assert.That(pictures, Has.Count.EqualTo(6));
    Assert.That(pictures.All(static p => (p.Image.Width, p.Image.Height) == (176, 144)), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void VvcSpsWithGeneralConstraints_ReadsDimensionsAndBitDepth() {
    var raw = _Fixture("vvc-16bit-lmcs.vvc");
    var container = VvcVideoContainer.FromBytes(raw);
    var stream = VvcVideoContainer.Streams(container)[0];
    var packets = VvcVideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That((stream.Width, stream.Height), Is.EqualTo((256, 144)));
      Assert.That(VvcVideoContainer.Metadata(container).TextEntries.First(static e => e.Keyword == "bit_depth").Text, Is.EqualTo("16"));
      Assert.That(packets.Select(static p => p.Data.Length), Is.EqualTo(new[] { 1555, 18, 17 }));
      Assert.That(packets.Select(static p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Mpeg4StudioProfileVol_ReadsRectangleAndIntraVop() {
    var raw = _Fixture("studio-sstp-head.m4v");
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.Mpeg4Video));
    var container = Mpeg4VideoContainer.FromBytes(raw);
    var stream = Mpeg4VideoContainer.Streams(container)[0];
    var packets = Mpeg4VideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That((stream.Width, stream.Height), Is.EqualTo((720, 480)));
      Assert.That(packets, Has.Count.EqualTo(1));
      Assert.That(packets[0].IsKeyFrame, Is.True);
    });
  }
}
