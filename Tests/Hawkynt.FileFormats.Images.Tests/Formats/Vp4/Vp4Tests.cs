using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Embroidery;
using FileFormat.Embroidery.Tests;
using FileFormat.Vp3;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Vp4.Tests;

[TestFixture]
public sealed class Vp4Tests {

  /// <summary>Composes a VP4 as SPEC.md describes it, the way the real samples lay it out.</summary>
  private sealed class Builder {
    private static readonly byte[] _Prefix = Convert.FromHexString("01000000" + "4D73610ADF74293C876B442C842F003C" + "7CF7E7A0");

    public static byte[] Chunk(string tag, byte[] payload)
      => [.. Encoding.ASCII.GetBytes(tag), 0, 0, 0, 0, .. BitConverter.GetBytes(payload.Length), .. payload];

    public static byte[] String(string value) {
      var bytes = Encoding.UTF8.GetBytes(value);
      return [.. BitConverter.GetBytes((ushort)bytes.Length), .. bytes];
    }

    public static byte[] Int16(int value) => BitConverter.GetBytes((short)value);

    private static byte[] _Notes() => Chunk("nttn", [2, 0, .. "ntes"u8, 0, 0, .. "stgs"u8, 0, 0]);

    public static byte[] Thread(int rgb, string name, string catalog, string brand = "Robison-Anton Rayon 40")
      => Chunk("thrd", [.. String(brand), .. String(catalog), .. String(name), 0x08, 0x28, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 0, 0]);

    public static byte[] Block(int x, int y, byte[] thread, byte[] stitches)
      => [.. Int16(x), .. Int16(y), .. thread, .. BitConverter.GetBytes(stitches.Length), .. stitches];

    public static byte[] Design(byte[][] blocks, byte[]? group = null) {
      byte[] groups = group == null ? [0] : [1, .. Chunk("trns", group)];
      return Chunk("sbdn", [.. new byte[17], .. _Notes(), .. groups, .. BitConverter.GetBytes(blocks.Length), .. blocks.SelectMany(static b => b)]);
    }

    public static byte[] File(byte[] design, int stated, (int, int, int, int) extents, int blocks, byte[]? png = null) {
      var (minX, minY, maxX, maxY) = extents;
      byte[] info = [.. _Notes(), .. BitConverter.GetBytes(stated), .. BitConverter.GetBytes(blocks), 1, 0, .. Int16(minX), .. Int16(minY), .. Int16(maxX), .. Int16(maxY)];
      byte[] hoop = [.. String("UniSquare2"), .. String("Universal"), 0, .. BitConverter.GetBytes((ushort)1500), .. BitConverter.GetBytes((ushort)1300)];
      png ??= [0x89, (byte)'P', (byte)'N', (byte)'G'];
      byte[] background = [0, 1, .. BitConverter.GetBytes(png.Length), .. png, .. new byte[24]];
      return [.. "%Vp4%"u8, .. _Prefix, .. Chunk("info", info), 1, .. Chunk("hoop", hoop), 1, .. Chunk("bkgd", background),
        .. Chunk("sbds", [1, 0, .. design])];
    }
  }

  private static byte[] _Sample(byte[]? group = null) {
    byte[] first = [10, 0, 0, 10, 0x80, 0x01, .. Builder.Int16(-300), .. Builder.Int16(5), 0x80, 0x03];
    byte[] message = Builder.String("Put down the applique fabric");
    byte[] second = [0xFB, 0xFB, 0x80, 0x00, .. message, 0x80, 0x04, .. Builder.Chunk("aplq", new byte[20]), 3, 3, 0x80, 0x02, 0x80, 0x03];
    var design = Builder.Design([
      Builder.Block(100, -50, Builder.Thread(0x000515, "Navy", "2215"), first),
      Builder.Block(-150, 20, Builder.Thread(0xFF6400, "Pumpkin", "2328"), second),
    ], group);
    return Builder.File(design, 5, (-200, -50, 110, 25), 2);
  }

  private static readonly string[] _SampleLines = [
    "100,-50,JUMP", "110,-50,STITCH", "110,-40,STITCH", "-190,-35,STITCH", "-190,-35,TRIM", "-190,-35,COLOR_CHANGE",
    "-150,20,JUMP", "-155,15,STITCH", "-155,15,STOP", "-152,18,STITCH", "-152,18,TRIM", "-152,18,END",
  ];

  [Test]
  [Category("Unit")]
  public void ReadsStitchesThreadsAndRecords() {
    var file = Vp4Reader.FromBytes(_Sample());
    Assert.Multiple(() => {
      Assert.That(EmbroideryOracle.StitchLines(EmbroideryOracle.Lines(file.Stitches, file.Threads)), Is.EqualTo(_SampleLines));
      Assert.That(file.Threads, Is.EqualTo(new[] {
        new EmbroideryThread(0x000515, "Navy", "2215", "Robison-Anton Rayon 40"),
        new EmbroideryThread(0xFF6400, "Pumpkin", "2328", "Robison-Anton Rayon 40"),
      }));
      Assert.That(file.StopMessages, Is.EqualTo(new[] { "Put down the applique fabric" }));
      Assert.That(file.Hoop, Is.EqualTo(new Vp4Hoop("UniSquare2", "Universal", 1500, 1300)));
      Assert.That(file.Background, Is.EqualTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }));
      Assert.That(file.StatedStitchCount, Is.EqualTo(5));
      Assert.That(file.StatedExtents, Is.EqualTo((-200, -50, 110, 25)));
    });
  }

  [Test]
  [Category("Unit")]
  public void ATransformedGroupIsSkippedForTheBlocksAfterIt() {
    var group = Builder.Design([Builder.Block(0, 0, Builder.Thread(0xFF0000, "Red", "1"), [50, 50, 50, 50])]);
    var file = Vp4Reader.FromBytes(_Sample([.. group, .. new byte[25]]));
    Assert.That(EmbroideryOracle.StitchLines(EmbroideryOracle.Lines(file.Stitches, file.Threads)), Is.EqualTo(_SampleLines));
  }

  [Test]
  [Category("Unit")]
  public void IsDetectedAndDrawn() {
    var bytes = _Sample();
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Vp4));
    var image = Vp4File.ToRawImage(Vp4Reader.FromBytes(bytes));
    var info = Vp4File.ReadImageInfo(bytes);
    Assert.That(info, Is.Not.Null);
    Assert.That((image.Width, image.Height), Is.EqualTo((info!.Value.Width, info.Value.Height)));
    Assert.That(image.Width, Is.EqualTo(301));
  }

  [Test]
  [Category("Unit")]
  public void ACutFileIsRefusedAtEveryLength() {
    var bytes = _Sample();
    for (var length = 0; length < bytes.Length; ++length)
      Assert.That(() => Vp4Reader.FromBytes(bytes[..length]), Throws.InstanceOf<InvalidDataException>(), $"cut at {length}");
  }

  [Test]
  [Category("Unit")]
  public void AnUnknownEscapeIsRefused() {
    var design = Builder.Design([Builder.Block(0, 0, Builder.Thread(0, "Black", "1"), [5, 5, 0x80, 0x07, 5, 5])]);
    var bytes = Builder.File(design, 2, (0, 0, 10, 10), 1);
    Assert.That(() => Vp4Reader.FromBytes(bytes), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("80 07"));
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesAreRefused() {
    Assert.That(() => Vp4Reader.FromBytes("%vsm%\0rest of a VP3"u8.ToArray()), Throws.InstanceOf<InvalidDataException>());
    Assert.That(Vp4File.ReadImageInfo("%Vp4%"u8), Is.Null);
  }

  /// <summary>Every VP4 of <c>EMBROIDERY_CORPUS</c> against the VP3 published beside it.</summary>
  [Test]
  [Category("Integration")]
  public void TheSampleCorpusAgreesWithItsVp3Siblings() {
    var files = EmbroideryOracle.Corpus().GetFiles("*.vp4", SearchOption.AllDirectories);
    if (files.Length == 0)
      Assert.Ignore("no .vp4 files in EMBROIDERY_CORPUS");

    var compared = 0;
    foreach (var path in files) {
      var file = Vp4Reader.FromFile(path);
      var sews = file.Stitches.Where(static s => s.Command == EmbroideryCommand.Stitch).ToList();
      Assert.Multiple(() => {
        Assert.That(sews, Has.Count.EqualTo(file.StatedStitchCount), path.Name + " stitch count");
        Assert.That((sews.Min(static s => s.X), sews.Min(static s => s.Y), sews.Max(static s => s.X), sews.Max(static s => s.Y)),
          Is.EqualTo(((double)file.StatedExtents.MinX, (double)file.StatedExtents.MinY, (double)file.StatedExtents.MaxX, (double)file.StatedExtents.MaxY)),
          path.Name + " extents");
        Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path.FullName)), Is.EqualTo(ImageFormat.Vp4), path.Name);
      });

      var sibling = new FileInfo(Path.ChangeExtension(path.FullName, ".vp3"));
      if (!sibling.Exists)
        continue;

      var vp3 = Vp3Reader.FromFile(sibling);
      Assert.That(file.Threads.Select(static t => t.Color), Is.EqualTo(vp3.Threads.Select(static t => t.Color)), path.Name + " threads");
      Assert.That(_Blocks(file.Stitches), Is.EqualTo(_Blocks(vp3.Stitches)), path.Name + " stitches");
      ++compared;
    }

    TestContext.Out.WriteLine($"{files.Length} VP4 read, {compared} compared with their VP3");
  }

  /// <summary>
  /// Each colour block's stitches, trims and colour change relative to its first entry, jumps and
  /// stops left out: pyembroidery's VP3 rule skips a block's start where a coordinate is zero, which
  /// shifts that block as a whole, and it ignores VP3's stops.
  /// </summary>
  private static List<List<string>> _Blocks(IReadOnlyList<EmbroideryStitch> stitches) {
    var blocks = new List<List<string>> { new() };
    double? x0 = null, y0 = null;
    foreach (var s in stitches) {
      if (s.Command is EmbroideryCommand.Jump or EmbroideryCommand.Stop)
        continue;
      x0 ??= s.X;
      y0 ??= s.Y;
      blocks[^1].Add($"{Math.Round(s.X - x0.Value, 2)},{Math.Round(s.Y - y0.Value, 2)},{s.Command}");
      if (s.Command == EmbroideryCommand.ColorChange) {
        blocks.Add([]);
        x0 = y0 = null;
      }
    }

    return blocks;
  }
}
