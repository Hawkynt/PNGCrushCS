using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace FileFormat.Basis.Tests;

[TestFixture]
public sealed class BasisEtc1sCodecTests {

  private static BasisEtc1sCodec _CodecOf(Etc1sBasisTestFile file)
    => BasisEtc1sCodec.Decode(file.EndpointCodebook, file.EndpointCount, file.SelectorCodebook, file.SelectorCount, file.Tables);

  [Test]
  [Category("Unit")]
  [TestCase("etc1s_rgb.basis", 1)]
  [TestCase("etc1s_alpha.basis", 1)]
  [TestCase("etc1s_mip.basis", 3)]
  [TestCase("etc1s_video.basis", 4)]
  public void Decode_MatchesBasisuRgba32ByteExact(string fixture, int expectedPictures) {
    var file = Etc1sBasisTestFile.Load(fixture);
    var decoded = file.DecodeAll(_CodecOf(file));

    Assert.That(decoded, Has.Count.EqualTo(expectedPictures));
    var stem = Path.GetFileNameWithoutExtension(fixture);
    foreach (var ((image, level), rgba) in decoded) {
      var expected = File.ReadAllBytes(Etc1sBasisTestFile.FixturePath($"{stem}.i{image}.l{level}.rgba"));
      Assert.That(rgba, Is.EqualTo(expected), $"image {image} level {level}");
    }
  }

  [Test]
  [Category("Unit")]
  public void AlphaFixture_HasAlphaSlicesWithNonOpaquePixels() {
    var file = Etc1sBasisTestFile.Load("etc1s_alpha.basis");
    Assert.That(file.Slices.Select(s => s.IsAlpha), Is.EqualTo(new[] { false, true }));

    var rgba = file.DecodeAll(_CodecOf(file))[(0, 0)];
    Assert.That(Enumerable.Range(0, rgba.Length / 4).Any(i => rgba[i * 4 + 3] < 128), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void VideoFixture_PFramesUseConditionalReplenishment() {
    var file = Etc1sBasisTestFile.Load("etc1s_video.basis");
    Assert.That(file.IsVideo, Is.True);

    // basisu codes the P-frames in about a third of the I-frame: most blocks are replenished.
    var iFrame = file.Slices[0];
    Assert.That(iFrame.Flags & Etc1sBasisTestFile.SliceFlagIsIFrame, Is.Not.Zero);
    foreach (var pFrame in file.Slices.Skip(1)) {
      Assert.That(pFrame.Flags & Etc1sBasisTestFile.SliceFlagIsIFrame, Is.Zero);
      Assert.That(pFrame.Data.Length, Is.LessThan(iFrame.Data.Length / 2));
    }
  }

  [Test]
  [Category("Unit")]
  public void Video_PFrameWithoutPreviousFrame_Throws() {
    var file = Etc1sBasisTestFile.Load("etc1s_video.basis");
    var codec = _CodecOf(file);
    var slice = file.Slices[1];
    var rgba = new byte[slice.BlocksX * slice.BlocksY * 64];

    Assert.Throws<InvalidDataException>(() => codec.DecodeSlice(slice.Data, slice.BlocksX, slice.BlocksY, rgba, false, new BasisEtc1sFrameState()));
  }

  [Test]
  [Category("Unit")]
  public void Video_PFrameAfterOtherSizedFrame_Throws() {
    var file = Etc1sBasisTestFile.Load("etc1s_video.basis");
    var codec = _CodecOf(file);
    var state = new BasisEtc1sFrameState();
    var i = file.Slices[0];
    codec.DecodeSlice(i.Data, i.BlocksX, i.BlocksY, new byte[i.BlocksX * i.BlocksY * 64], false, state);
    Assert.That(state.HasFrame, Is.True);

    // The same P-frame read as a slice one block narrower cannot use the stored frame.
    var p = file.Slices[1];
    Assert.Throws<InvalidDataException>(() => codec.DecodeSlice(p.Data, p.BlocksX - 1, p.BlocksY, new byte[p.BlocksX * p.BlocksY * 64], false, state));
  }

  [Test]
  [Category("Unit")]
  public void GetBlockColors5_UsesUpstreamIntensityTableAndClamps() {
    Span<byte> colors = stackalloc byte[16];
    BasisEtc1sCodec.GetBlockColors5(31, 0, 16, 7, colors);
    // 31 -> 255, 0 -> 0, 16 -> 132; table 7 is { -183, -47, 47, 183 }.
    Assert.That(colors.ToArray(), Is.EqualTo(new byte[] {
      72, 0, 0, 255,
      208, 0, 85, 255,
      255, 47, 179, 255,
      255, 183, 255, 255
    }));
  }

  [Test]
  [Category("Unit")]
  public void DecodeSlice_DestinationTooSmall_Throws() {
    var file = Etc1sBasisTestFile.Load("etc1s_rgb.basis");
    var codec = _CodecOf(file);
    var slice = file.Slices[0];
    Assert.Throws<ArgumentException>(() => codec.DecodeSlice(slice.Data, slice.BlocksX, slice.BlocksY, new byte[16], false, null));
  }
}
