using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.LeicaLif.Tests;

/// <summary>Files made without this package against what liffile reads of them, projects, and what stays when a file is written again.</summary>
[TestFixture]
public sealed class LeicaLifFixtureTests {

  internal static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "LeicaLifFixtures");

  private static LeicaLifFile _Read(string name) => LeicaLifReader.FromFile(new(Path.Combine(Folder, name)));

  private static byte[] _LittleEndian(RawImage picture) {
    var result = picture.PixelData[..];
    if (picture.Format is PixelFormat.Gray16 or PixelFormat.Rgb48)
      for (var i = 0; i < result.Length; i += 2)
        (result[i], result[i + 1]) = (result[i + 1], result[i]);

    return result;
  }

  private static string _Digest(LeicaLifImage image)
    => Convert.ToHexStringLower(SHA256.HashData(Enumerable.Range(0, (int)image.Pages).SelectMany(p => _LittleEndian(LeicaLifFile.ToRawImage(image, p))).ToArray()));

  private static IEnumerable<string> _Expected() => File.ReadAllLines(Path.Combine(Folder, "expected.tsv")).Select(static l => l.Replace('\t', '|'));

  [TestCaseSource(nameof(_Expected))]
  public void EveryImage_IsWhatLiffileReads(string line) {
    var fields = line.Split('|');
    var image = _Read(fields[0]).Images[int.Parse(fields[1])];
    Assert.That((image.Width, image.Height), Is.EqualTo((int.Parse(fields[2]), int.Parse(fields[3]))));
    Assert.That(_Digest(image), Is.EqualTo(fields[4]));
  }

  [Test]
  public void VersionOne_LeavesOutARecordingWithoutSamples() {
    var file = _Read("version1.lif");
    Assert.That((file.Version, file.Images.Count, file.Blocks.Count), Is.EqualTo((1, 1, 3)));
    Assert.That(file.Images[0].Channels.Select(static c => (c.Resolution, c.LutName, c.DyeName)), Is.EqualTo(new[] { (12, "Green", "Leica/Green"), (12, "Red", "Leica/Red") }));
  }

  [Test]
  public void Mosaic_KnowsPlaceAndTimeOfItsTiles() {
    var file = _Read("mosaic.lif");
    var image = file.Images[0];
    Assert.That(image.Pages, Is.EqualTo(24));
    Assert.That(image.Tiles, Has.Count.EqualTo(4));
    Assert.That(image.Tiles[3], Is.EqualTo(new LeicaLifTile(1, 1, 0.001, 0.002, 0.5)));
    Assert.That(image.TimeStamps, Has.Count.EqualTo(24));
    Assert.That(image.TimeStamps[1] - image.TimeStamps[0], Is.EqualTo(TimeSpan.FromSeconds(1)));

    // Page 21 is the first channel of the last tile at the second time.
    var entries = LeicaLifFile.ToRawImage(file, 21).Metadata!.TextEntries.ToDictionary(static e => e.Keyword, static e => e.Text);
    Assert.That(entries["Leica.Tile"], Is.EqualTo("3 0.001 0.002 m"));
    Assert.That(entries["Leica.T"], Does.StartWith("1 "));
    Assert.That(entries["Leica.LUT"], Is.EqualTo("Blue"));
  }

  [Test]
  public void TwoChannelsOfColour_AreTwoColourPagesOfAPlane() {
    var image = _Read("kinds.lif").Images[1];
    Assert.That((image.IsRgb, image.Planes, image.Pages), Is.EqualTo((true, 2L, 4L)));
    Assert.That(LeicaLifFile.ToRawImage(image, 3).Format, Is.EqualTo(PixelFormat.Rgb24));
  }

  [TestCase("version1.lif")]
  [TestCase("mosaic.lif")]
  [TestCase("kinds.lif")]
  [TestCase("old.lof")]
  [TestCase("project/Whole.xlef")]
  [TestCase("project/Inner Folder.xlcf")]
  public void AFileThatWasRead_IsWrittenByteForByte(string name)
    => Assert.That(LeicaLifWriter.ToBytes(_Read(name)), Is.EqualTo(File.ReadAllBytes(Path.Combine(Folder, name))));

  [Test]
  public void Images_KeepTheirDescriptionInANewFile([Values] LeicaLifKind kind) {
    // Given an image with places and times, when it is put into a new file, then these are still there.
    var image = _Read("mosaic.lif").Images[0];
    var file = kind switch {
      LeicaLifKind.Folder => LeicaLifWriter.ToProject([image], "new.xlef"),
      LeicaLifKind.Description => LeicaLifWriter.ToProject([image], "new.xlif"),
      _ => new() { Kind = kind, Images = [image] },
    };
    var back = kind is LeicaLifKind.Folder or LeicaLifKind.Description
      ? LeicaLifReader.FromParts(LeicaLifWriter.ToBytes(file), file.Files)
      : LeicaLifReader.FromBytes(LeicaLifWriter.ToBytes(file));
    Assert.That(back.Kind, Is.EqualTo(kind));
    Assert.That(back.Images[0].Tiles, Is.EqualTo(image.Tiles));
    Assert.That(back.Images[0].TimeStamps, Is.EqualTo(image.TimeStamps));
    Assert.That(_Digest(back.Images[0]), Is.EqualTo(_Digest(image)));
  }

  // ------------------------------------------------------------------------------------------
  // Projects
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Project_HasTheImagesOfAllItsFiles() {
    var file = _Read("project/Whole.xlef");
    Assert.That((file.Kind, file.MissingFiles.Count), Is.EqualTo((LeicaLifKind.Folder, 0)));
    Assert.That(file.Images.Select(static i => i.Path), Is.EqualTo(new[] { "tif", "png", "bmp", "colour tif", "colour png", "colour bmp", "lof" }));
    Assert.That(file.Files.Keys, Does.Contain("Images/samples.lof").And.Contain("Metadata/colour tif.xlif"));
    Assert.That(_Digest(file.Images[6]), Is.EqualTo(_Digest(file.Images[0])), "the same samples as LOF and as TIFF");
  }

  [Test]
  public void AFileThatIsNotThere_IsNamed_AndTheOthersAreRead() {
    // The folder is also called by the wrong capitals, which Windows does not mind.
    var file = _Read("project/Rest.xlef");
    Assert.That(file.MissingFiles, Is.EqualTo(new[] { "Metadata/not there.xlif" }));
    Assert.That(file.Images.Select(static i => i.Path), Is.EqualTo(new[] { "Inner Folder.xlcf/pages" }));
  }

  [Test]
  public void ADescription_IsReadFromItsOwnFolder() {
    var file = _Read("project/Metadata/png.xlif");
    Assert.That((file.Kind, file.Images[0].Pages), Is.EqualTo((LeicaLifKind.Description, 6L)));
    Assert.That(file.Files.Keys, Does.Contain("../Images/png z0 c0.png"));

    // Its samples lie outside of the folder of a target, so they are not written there.
    Assert.That(() => LeicaLifWriter.WriteCompanions(file, new(Path.Combine(TestContext.CurrentContext.WorkDirectory, "a.xlif"))), Throws.InstanceOf<InvalidDataException>());
  }

  /// <summary>No tool here reads these; Bio-Formats multiplies by the same power of two where it does.</summary>
  [Test]
  public void Jpeg_GivesTheUpperBitsOfDeeperSamples() {
    var (eight, deep) = (_Read("project/Jpeg.xlef").Images[0], _Read("project/Deep Jpeg.xlef").Images[0]);
    Assert.That(LeicaLifFile.ToRawImage(deep, 0).Format, Is.EqualTo(PixelFormat.Gray16));
    for (var i = 0; i < eight.Memory.Length; ++i)
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(deep.Memory.AsSpan(i * 2)), Is.EqualTo(eight.Memory[i] << 4));
  }

  [Test]
  public void AProject_HasToBeOpenedByName()
    => Assert.That(() => LeicaLifReader.FromBytes(File.ReadAllBytes(Path.Combine(Folder, "project", "Whole.xlef"))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("tif.xlif"));

  private static byte[] _Folder(params string[] files)
    => Encoding.UTF8.GetBytes($"<LMSDataContainerHeader Version=\"2\"><Element Name=\"f\"><Children>{string.Concat(files.Select(static f => $"<Reference File=\"{f}\"/>"))}</Children></Element></LMSDataContainerHeader>");

  [Test]
  public void FilesThatNameEachOther_EndTheReading() {
    var project = LeicaLifWriter.ToProject([_Read("old.lof").Images[0]], "a.xlef");
    var files = new Dictionary<string, byte[]>(project.Files) { ["one.xlcf"] = _Folder("two.xlcf", "a.xlif"), ["two.xlcf"] = _Folder("one.xlcf") };
    Assert.That(LeicaLifReader.FromParts(_Folder("one.xlcf"), files).Images, Has.Count.EqualTo(1));

    var chain = Enumerable.Range(0, 60).ToDictionary(static i => $"{i}.xlcf", static i => _Folder($"{i + 1}.xlcf"));
    Assert.That(() => LeicaLifReader.FromParts(_Folder("0.xlcf"), chain), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("in a row"));
  }

  [TestCase("/etc/passwd")]
  [TestCase("\\\\server\\share\\a.xlif")]
  [TestCase("C:\\a.xlif")]
  [TestCase("a%00.xlif")]
  [TestCase("..")]
  public void PathsOfTheirOwn_AreNotFollowed(string path) {
    var asked = new List<string>();
    Assert.That(() => LeicaLifProject.Read(_Folder(path), name => { asked.Add(name); return null; }), Throws.InstanceOf<InvalidDataException>());
    Assert.That(asked, Has.None.Matches<string>(static n => n.IndexOfAny([':', '\0']) >= 0 || n.StartsWith('/') || n == ".."));
  }

  [Test]
  public void PicturesThatDoNotFit_AreRefused() {
    static byte[] Description(int width, params (int Offset, string File)[] files) => Encoding.UTF8.GetBytes(
      "<LMSDataContainerHeader Version=\"2\"><Element Name=\"i\"><Data><Image><ImageDescription><Channels><ChannelDescription DataType=\"0\" ChannelTag=\"0\" Resolution=\"8\" BytesInc=\"0\"/></Channels>"
      + $"<Dimensions><DimensionDescription DimID=\"1\" NumberOfElements=\"{width}\" BytesInc=\"1\"/><DimensionDescription DimID=\"2\" NumberOfElements=\"9\" BytesInc=\"{width}\"/><DimensionDescription DimID=\"3\" NumberOfElements=\"2\" BytesInc=\"{width * 9}\"/></Dimensions>"
      + $"</ImageDescription></Image></Data><Memory>{string.Concat(files.Select(static f => $"<Frame File=\"{f.File}\" Offset=\"{f.Offset}\"/>"))}</Memory></Element></LMSDataContainerHeader>");

    var files = new Dictionary<string, byte[]> {
      ["a.png"] = File.ReadAllBytes(Path.Combine(Folder, "project", "Images", "png z0 c0.png")),
      ["b.png"] = File.ReadAllBytes(Path.Combine(Folder, "project", "Images", "png z1 c0.png")),
      ["deep.tif"] = File.ReadAllBytes(Path.Combine(Folder, "project", "Images", "tif z0 c0.tif")),
      ["text.png"] = "nothing of the kind"u8.ToArray(),
    };
    LeicaLifFile Read(byte[] xml) => LeicaLifReader.FromParts(xml, files);
    Assert.That(Read(Description(16, (144, "b.png"), (0, "a.png"))).Images[0].Memory, Has.Length.EqualTo(288), "the order of the files does not matter");
    Assert.That(() => Read(Description(16, (0, "a.png"))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("2 plane(s)"));
    Assert.That(() => Read(Description(16, (0, "a.png"), (0, "b.png"))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("begins at byte 0"));
    Assert.That(() => Read(Description(8, (0, "a.png"), (72, "b.png"))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("16x9"));
    Assert.That(() => Read(Description(16, (0, "a.png"), (144, "deep.tif"))), Throws.InstanceOf<NotSupportedException>());
    Assert.That(() => Read(Description(16, (0, "a.png"), (144, "text.png"))), Throws.InstanceOf<NotSupportedException>());
    Assert.That(() => Read(Description(16, (0, "a.png"), (144, "gone.png"))), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("gone.png"));
  }

  [Test]
  public void AProjectOnDisk_IsWrittenWithAllItsFiles([Values(".xlef", ".xlif", ".xlcf")] string extension, [Values(PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayF32, PixelFormat.Rgb24, PixelFormat.Rgb48)] PixelFormat format) {
    var picture = new RawImage { Width = 7, Height = 5, Format = format, PixelData = Enumerable.Range(0, 35 * RawImage.BytesPerPixel(format)).Select(static i => (byte)(i % 4 == 3 ? 0x40 : i * 29)).ToArray() };
    var folder = Directory.CreateDirectory(Path.Combine(TestContext.CurrentContext.WorkDirectory, "leica-" + Guid.NewGuid().ToString("N")));
    try {
      var target = new FileInfo(Path.Combine(folder.FullName, "50 % & more" + extension));
      FormatIO.WriteToFile<LeicaLifFile>(picture, target);
      Assert.That(folder.GetFiles().Select(static f => f.Extension), Is.EquivalentTo(extension == ".xlif" ? new[] { ".xlif", ".lof" } : [extension, ".xlif", ".lof"]));
      var back = FormatIO.Decode<LeicaLifFile>(target);
      Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((7, 5, format)));
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  public void APicture_TakesNameSizeAndDepthAlong() {
    var picture = LeicaLifFile.ToRawImage(_Read("version1.lif"), 1);
    var image = LeicaLifReader.FromBytes(LeicaLifWriter.ToBytes(LeicaLifFile.FromRawImage(picture))).Images[0];
    Assert.That((image.Name, image.Channels[0].Resolution, image.Channels[0].LutName, image.Channels[0].DyeName), Is.EqualTo(("stack", 12, "Red", "Leica/Red")));
    Assert.That((image.Dimensions[0].Origin, image.Dimensions[0].Length, image.Dimensions[0].Unit), Is.EqualTo((1e-6, 30e-6, "m")));

    // Samples that need more bits than the text says get them.
    var edited = new RawImage { Width = picture.Width, Height = picture.Height, Format = picture.Format, PixelData = [0xFF, .. picture.PixelData[1..]], Metadata = picture.Metadata };
    Assert.That(LeicaLifFile.FromRawImage(edited).Images[0].Channels[0].Resolution, Is.EqualTo(16));
  }

  [Test]
  public void TextThatIsNoXml_IsLeftOut() {
    var picture = new RawImage { Width = 1, Height = 1, Format = PixelFormat.Gray8, PixelData = [1], Metadata = new() { TextEntries = [new("Leica.Name", "a\u0001b"), new("Leica.LUT", "<Red & \"Blue\">"), new("Leica.X", "NaN 1 m")] } };
    var image = LeicaLifReader.FromBytes(LeicaLifWriter.ToBytes(LeicaLifFile.FromRawImage(picture))).Images[0];
    Assert.That((image.Name, image.Channels[0].LutName, image.Dimensions[0].Length), Is.EqualTo(("Image", "<Red & \"Blue\">", 0d)));
  }

  [Test]
  public void ElementsInEachOther_HaveALimit() {
    var xml = "<LMSDataContainerHeader Version=\"2\">" + string.Concat(Enumerable.Repeat("<Element Name=\"e\"><Children>", 20000)) + string.Concat(Enumerable.Repeat("</Children></Element>", 20000)) + "</LMSDataContainerHeader>";
    var text = Encoding.Unicode.GetBytes(xml);
    var head = new byte[13];
    BinaryPrimitives.WriteUInt32LittleEndian(head, 0x70);
    BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)text.Length + 5);
    head[8] = 0x2A;
    BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(9), (uint)xml.Length);
    Assert.That(() => LeicaLifReader.FromBytes([.. head, .. text]), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("levels"));
  }
}
