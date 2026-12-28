using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Which files a folder offers, in what order, and where walking stops.</summary>
[TestFixture]
public sealed class FolderModelTests {

  [Test]
  public void Open_ListsOnlyWhatARegisteredReaderClaims() {
    using var scratch = new ScratchFolder("listing");
    ViewerTestPictures.WritePng(scratch.Directory, "picture.png", 2, 2, 0, 0, 0);
    File.WriteAllText(Path.Combine(scratch.Directory.FullName, "notes.txt"), "not a picture");
    File.WriteAllText(Path.Combine(scratch.Directory.FullName, "archive.zip"), "nor this");

    var model = new FolderModel();
    model.Open(scratch.Directory);

    Assert.That(model.Files.Select(f => f.Name), Is.EqualTo(new[] { "picture.png" }));
  }

  [Test]
  public void ListThenAssign_IsWhatOpenGives() {
    // The window lists off its own thread and takes the result in afterwards; the two halves must
    // add up to the one-step Open the rest of the model is tested through.
    using var scratch = new ScratchFolder("listing-split");
    ViewerTestPictures.WritePng(scratch.Directory, "b10.png", 2, 2, 0, 0, 0);
    ViewerTestPictures.WritePng(scratch.Directory, "b9.png", 2, 2, 0, 0, 0);
    var select = ViewerTestPictures.WritePng(scratch.Directory, "a.png", 2, 2, 0, 0, 0);

    var opened = new FolderModel();
    opened.Open(scratch.Directory, select);
    var assigned = new FolderModel();
    assigned.Assign(scratch.Directory, FolderModel.List(scratch.Directory), select);

    Assert.That(assigned.Files.Select(f => f.Name), Is.EqualTo(opened.Files.Select(f => f.Name)));
    Assert.That(assigned.Index, Is.EqualTo(opened.Index));
    Assert.That(assigned.Folder!.FullName, Is.EqualTo(scratch.Directory.FullName));
  }

  [Test]
  public void Clear_ForgetsTheFolder() {
    using var scratch = new ScratchFolder("listing-clear");
    var picture = ViewerTestPictures.WritePng(scratch.Directory, "a.png", 2, 2, 0, 0, 0);
    var model = new FolderModel();
    model.Open(scratch.Directory, picture);

    model.Clear();

    Assert.That((model.Folder, model.Files.Count, model.Index, model.Current), Is.EqualTo(((DirectoryInfo?)null, 0, -1, (FileInfo?)null)));
  }

  [Test]
  public void Open_ListsBasisAndKtx2Textures() {
    using var scratch = new ScratchFolder("textures");
    var picture = ViewerTestPictures.Flat(8, 8, 40, 80, 120);
    Assert.That(FormatRegistry.Write(picture, ImageFormat.Basis, new FileInfo(Path.Combine(scratch.Directory.FullName, "texture.basis"))), Is.True);
    var ktx2 = FileFormat.Ktx.KtxFile.CreateUastc([picture], FileFormat.Ktx.Ktx2SupercompressionScheme.Zstandard);
    File.WriteAllBytes(Path.Combine(scratch.Directory.FullName, "texture.ktx2"), FileFormat.Ktx.KtxWriter.ToBytes(ktx2));

    var model = new FolderModel();
    model.Open(scratch.Directory);

    Assert.That(model.Files.Select(f => f.Name), Is.EqualTo(new[] { "texture.basis", "texture.ktx2" }));
    foreach (var file in model.Files)
      Assert.That(FormatRegistry.Read(file)!.ToRgba32().Chunk(4).Select(static c => (c[0], c[1], c[2], c[3])).Distinct().Count(), Is.EqualTo(1), file.Name);
  }

  [Test]
  public void Open_ListsAnOpenTypeCffFont() {
    using var scratch = new ScratchFolder("listing-otf");
    File.Copy(Path.Combine(System.AppContext.BaseDirectory, "Fixtures", "hints-flex-seac.otf"), Path.Combine(scratch.Directory.FullName, "font.otf"));
    ViewerTestPictures.WritePng(scratch.Directory, "picture.png", 2, 2, 0, 0, 0);

    var model = new FolderModel();
    model.Open(scratch.Directory);

    Assert.That(model.Files.Select(f => f.Name), Is.EqualTo(new[] { "font.otf", "picture.png" }));
  }

  [Test]
  public void Open_ListsFontsInTheirContainers() {
    using var scratch = new ScratchFolder("listing-fonts");
    foreach (var name in new[] { "outlines.woff", "outlines.woff2", "plain.pfa", "plain.pfb", "shared.ttc" })
      File.Copy(Path.Combine(System.AppContext.BaseDirectory, "Fixtures", "Fonts", name), Path.Combine(scratch.Directory.FullName, name));

    var model = new FolderModel();
    model.Open(scratch.Directory);

    Assert.That(model.Files.Select(f => f.Name), Is.EqualTo(new[] { "outlines.woff", "outlines.woff2", "plain.pfa", "plain.pfb", "shared.ttc" }));
  }

  [Test]
  public void Open_ListsAnErdasImagineRaster() {
    using var scratch = new ScratchFolder("listing-hfa");
    var img = new FileInfo(Path.Combine(scratch.Directory.FullName, "terrain.img"));
    Assert.That(FormatRegistry.Write(ViewerTestPictures.Flat(5, 3, 10, 20, 30), ImageFormat.ErdasImagine, img), Is.True);

    var model = new FolderModel();
    model.Open(scratch.Directory);

    Assert.That(model.Files.Select(f => f.Name), Is.EqualTo(new[] { "terrain.img" }));
    Assert.That(FormatRegistry.Read(model.Files[0])!.ToRgb24(), Is.EqualTo(ViewerTestPictures.Flat(5, 3, 10, 20, 30).ToRgb24()));
  }

  [Test]
  public void Open_SortsDigitRunsAsNumbers() {
    using var scratch = new ScratchFolder("natural-order");
    foreach (var name in new[] { "shot10.png", "shot9.png", "shot1.png", "shot2.png" })
      ViewerTestPictures.WritePng(scratch.Directory, name, 2, 2, 0, 0, 0);

    var model = new FolderModel();
    model.Open(scratch.Directory);

    Assert.That(
      model.Files.Select(f => f.Name),
      Is.EqualTo(new[] { "shot1.png", "shot2.png", "shot9.png", "shot10.png" }));
  }

  [Test]
  public void Open_SelectsTheNamedFile() {
    using var scratch = new ScratchFolder("select");
    ViewerTestPictures.WritePng(scratch.Directory, "a.png", 2, 2, 0, 0, 0);
    var wanted = ViewerTestPictures.WritePng(scratch.Directory, "b.png", 2, 2, 0, 0, 0);

    var model = new FolderModel();
    model.Open(scratch.Directory, wanted);

    Assert.That(model.Index, Is.EqualTo(1));
    Assert.That(model.Current!.Name, Is.EqualTo("b.png"));
  }

  [Test]
  public void Refresh_KeepsTheSelectionWhenTheFileIsStillThere() {
    using var scratch = new ScratchFolder("refresh");
    ViewerTestPictures.WritePng(scratch.Directory, "b.png", 2, 2, 0, 0, 0);
    var model = new FolderModel();
    model.Open(scratch.Directory, new FileInfo(Path.Combine(scratch.Directory.FullName, "b.png")));

    // A file that sorts before the selected one appears, so keeping the index would be wrong.
    ViewerTestPictures.WritePng(scratch.Directory, "a.png", 2, 2, 0, 0, 0);
    model.Refresh();

    Assert.That(model.Files, Has.Exactly(2).Items);
    Assert.That(model.Current!.Name, Is.EqualTo("b.png"));
    Assert.That(model.Index, Is.EqualTo(1));
  }

  [Test]
  public void Step_StoppingAtTheEnds_RefusesToWalkPastThem() {
    var model = _Three(out var scratch);
    using (scratch) {
      model.WalkMode = WalkMode.Stop;

      model.SelectIndex(0);
      Assert.That(model.Step(-1), Is.EqualTo(-1));
      Assert.That(model.Step(1), Is.EqualTo(1));

      model.SelectIndex(2);
      Assert.That(model.Step(1), Is.EqualTo(-1));
      Assert.That(model.Step(-1), Is.EqualTo(1));
    }
  }

  [Test]
  public void Step_Wrapping_ContinuesFromTheOtherEnd() {
    var model = _Three(out var scratch);
    using (scratch) {
      model.WalkMode = WalkMode.Wrap;

      model.SelectIndex(0);
      Assert.That(model.Step(-1), Is.EqualTo(2));

      model.SelectIndex(2);
      Assert.That(model.Step(1), Is.EqualTo(0));
    }
  }

  [Test]
  public void Step_WithNothingSelected_StartsAtWhicheverEndTheWalkComesFrom() {
    var model = _Three(out var scratch);
    using (scratch) {
      model.Select(null);

      Assert.That(model.Step(1), Is.EqualTo(0));
      Assert.That(model.Step(-1), Is.EqualTo(2));
    }
  }

  [Test]
  public void Step_OnAnEmptyFolder_HasNowhereToGo() {
    using var scratch = new ScratchFolder("empty");
    var model = new FolderModel();
    model.Open(scratch.Directory);

    Assert.That(model.Step(1), Is.EqualTo(-1));
    Assert.That(model.Step(-1), Is.EqualTo(-1));
    Assert.That(model.Current, Is.Null);
  }

  [Test]
  public void Open_AFolderThatIsNotThere_ListsNothingRatherThanThrowing() {
    using var scratch = new ScratchFolder("missing");
    var model = new FolderModel();

    model.Open(new DirectoryInfo(Path.Combine(scratch.Directory.FullName, "gone")));

    Assert.That(model.Files, Is.Empty);
    Assert.That(model.Index, Is.EqualTo(-1));
  }

  [TestCase("a.png", "b.png", -1)]
  [TestCase("shot2.png", "shot10.png", -1)]
  [TestCase("shot10.png", "shot2.png", 1)]
  [TestCase("SHOT2.png", "shot2.png", 0)]
  [TestCase("shot.png", "shot.png", 0)]
  public void NaturalStringComparer_OrdersNamesTheWayAFileManagerDoes(string left, string right, int expected) {
    var comparison = NaturalStringComparer.Instance.Compare(left, right);

    Assert.That(System.Math.Sign(comparison), Is.EqualTo(expected));
  }

  private static FolderModel _Three(out ScratchFolder scratch) {
    scratch = new("three");
    foreach (var name in new[] { "1.png", "2.png", "3.png" })
      ViewerTestPictures.WritePng(scratch.Directory, name, 2, 2, 0, 0, 0);

    var model = new FolderModel();
    model.Open(scratch.Directory);
    return model;
  }
}
