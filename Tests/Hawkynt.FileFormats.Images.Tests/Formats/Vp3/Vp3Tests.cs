using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Embroidery;
using FileFormat.Embroidery.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Vp3.Tests;

[TestFixture]
public sealed class Vp3Tests : EmbroideryFormatTests {

  protected override string Extension => "vp3";
  protected override ImageFormat Format => ImageFormat.Vp3;
  protected override IReadOnlyList<int> ExactColors => [0x123456, 0xABCDEF, 0x777777, 0xFF0080, 0x00FF7F];

  protected override (IReadOnlyList<EmbroideryStitch> Stitches, IReadOnlyList<EmbroideryThread?> Threads) Read(byte[] bytes) {
    var file = Vp3Reader.FromBytes(bytes);
    return (file.Stitches, file.Threads);
  }

  protected override RawImage Draw(byte[] bytes) => Vp3File.ToRawImage(Vp3Reader.FromBytes(bytes));
  protected override byte[] Write(RawImage picture) => Vp3Writer.ToBytes(Vp3File.FromRawImage(picture));

  protected override byte[] Write(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread?> threads)
    => Vp3Writer.ToBytes(new Vp3File { Stitches = stitches, Threads = threads.Select(static t => t ?? new EmbroideryThread(0)).ToList() });

  protected override byte[] Rewrite(byte[] bytes) => Vp3Writer.ToBytes(Vp3Reader.FromBytes(bytes));
  protected override ImageInfo? Info(byte[] bytes) => Vp3File.ReadImageInfo(bytes);

  [Test]
  [Category("Unit")]
  public void ThreadNamesNotesAndDetailsSurviveWriteAndRead() {
    var file = Vp3Reader.FromBytes(EmbroideryFixtures.Bytes("outline_fill.vp3")) with {
      FileNotes = "Setting: hoop 1",
      DesignNotes = "design notes",
      Producer = "Producer äöü",
    };
    var again = Vp3Reader.FromBytes(Vp3Writer.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(again.Threads, Is.EqualTo(file.Threads));
      Assert.That(again.Threads[0], Is.EqualTo(new EmbroideryThread(0xED171F, "thread 1", "0001", "Test")));
      Assert.That(again.FileNotes, Is.EqualTo(file.FileNotes));
      Assert.That(again.DesignNotes, Is.EqualTo(file.DesignNotes));
      Assert.That(again.Producer, Is.EqualTo(file.Producer));
      Assert.That(again.ThreadDetails.Select(static d => (d.Type, d.Weight, d.Colors.Count)), Is.EqualTo(file.ThreadDetails.Select(static d => (d.Type, d.Weight, d.Colors.Count))));
    });
  }

  [Test]
  [Category("Unit")]
  public void AMultiColourThreadKeepsEveryColour() {
    var file = Vp3Reader.FromBytes(EmbroideryFixtures.Bytes("plain.vp3"));
    var details = file.ThreadDetails.Select(static d => d with { Transition = 1, Colors = [new(0x112233, 1, 10), new(d.Colors[^1].Color, 2, 20)] }).ToList();
    var again = Vp3Reader.FromBytes(Vp3Writer.ToBytes(file with { ThreadDetails = details }));
    Assert.That(again.ThreadDetails[0].Colors, Is.EqualTo(details[0].Colors));
    Assert.That(again.Threads[0].Color, Is.EqualTo(file.Threads[0].Color));
  }
}
