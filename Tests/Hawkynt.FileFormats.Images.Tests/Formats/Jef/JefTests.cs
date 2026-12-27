using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Embroidery;
using FileFormat.Embroidery.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Jef.Tests;

[TestFixture]
public sealed class JefTests : EmbroideryFormatTests {

  protected override string Extension => "jef";
  protected override ImageFormat Format => ImageFormat.Jef;

  // Black, White, Yellow, Orange from the Janome chart.
  protected override IReadOnlyList<int> ExactColors => [0x000000, 0xFFFF17, 0xFF6600, 0x237336];

  protected override (IReadOnlyList<EmbroideryStitch> Stitches, IReadOnlyList<EmbroideryThread?> Threads) Read(byte[] bytes) {
    var file = JefReader.FromBytes(bytes);
    return (file.Stitches, file.Threads);
  }

  protected override RawImage Draw(byte[] bytes) => JefFile.ToRawImage(JefReader.FromBytes(bytes));
  protected override byte[] Write(RawImage picture) => JefWriter.ToBytes(JefFile.FromRawImage(picture));
  protected override byte[] Write(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread?> threads) => JefWriter.ToBytes(new JefFile { Stitches = stitches, Threads = threads });
  protected override byte[] Rewrite(byte[] bytes) => JefWriter.ToBytes(JefReader.FromBytes(bytes));
  protected override ImageInfo? Info(byte[] bytes) => JefFile.ReadImageInfo(bytes);

  [Test]
  [Category("Unit")]
  public void TheHeaderSurvivesWriteAndRead() {
    var file = JefReader.FromBytes(EmbroideryFixtures.Bytes("outline_fill.jef"));
    var again = JefReader.FromBytes(JefWriter.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(again.Date, Is.EqualTo("20261227120000"));
      Assert.That(again.HoopCode, Is.EqualTo(file.HoopCode));
      Assert.That(again.Extents, Is.EqualTo(file.Extents));
      Assert.That(again.HoopEdges, Is.EqualTo(file.HoopEdges));
      Assert.That(again.ColorIndices, Is.EqualTo(file.ColorIndices));
      Assert.That(again.ThreadTypes, Is.EqualTo(file.ThreadTypes));
      Assert.That(again.StatedPointCount, Is.EqualTo(file.StatedPointCount));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheWriterChoosesThePaletteAndHeaderPyEmbroideryChose() {
    // Written again with only stitches and threads, the header has to be computed the same way.
    var file = JefReader.FromBytes(EmbroideryFixtures.Bytes("stops.jef"));
    var again = JefReader.FromBytes(JefWriter.ToBytes(new JefFile { Stitches = file.Stitches, Threads = file.Threads, Date = file.Date }));
    Assert.Multiple(() => {
      Assert.That(again.ColorIndices, Is.EqualTo(file.ColorIndices), "palette, the stop as index 0");
      Assert.That(again.HoopCode, Is.EqualTo(file.HoopCode));
      Assert.That(again.Extents, Is.EqualTo(file.Extents));
      Assert.That(again.HoopEdges, Is.EqualTo(file.HoopEdges));
    });
  }

  [Test]
  [Category("Unit")]
  public void AStopIsReadThroughChartEntryZero() {
    var file = JefReader.FromBytes(EmbroideryFixtures.Bytes("stops.jef"));
    Assert.That(file.Stitches.Count(static s => s.Command == EmbroideryCommand.Stop), Is.EqualTo(1));
    Assert.That(file.ColorIndices, Does.Contain(0));
  }
}
