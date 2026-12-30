using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images.Tests;
using Library = Hawkynt.FileFormats.Images;

namespace Optimizer.Image.Tests;

/// <summary>
/// The optimizer names a file whose extension several formats share by its content, exactly as the
/// library's <see cref="Library.FormatRegistry.DetectFromFile"/> does.
/// </summary>
[TestFixture]
public sealed class SharedExtensionDetectionTests {

  private DirectoryInfo _scratch = null!;

  [OneTimeSetUp]
  public void CreateScratch() => this._scratch = Directory.CreateTempSubdirectory("optimizer-shared-extension-");

  [OneTimeTearDown]
  public void DeleteScratch() => this._scratch.Delete(recursive: true);

  private FileInfo _Named(string extension) => new(Path.Combine(this._scratch.FullName, Path.GetRandomFileName() + extension));

  private FileInfo _Write(byte[] bytes, string extension) {
    var file = this._Named(extension);
    File.WriteAllBytes(file.FullName, bytes);
    return file;
  }

  private static IEnumerable<TestCaseData> _WriterCases()
    => SharedExtensionCases.WriterCases().Select(c => new TestCaseData(c.Extension, c.Format.ToString()).SetName($"WriterOutputIsDetectedAsTheLibraryDetectsIt({c.Extension}, {c.Format})"));

  [TestCaseSource(nameof(_WriterCases))]
  public void WriterOutputIsDetectedAsTheLibraryDetectsIt(string extension, string format) {
    var file = this._Named(extension);
    var bytes = SharedExtensionCases.Written(Enum.Parse<Library.ImageFormat>(format), file);
    if (bytes == null)
      Assert.Inconclusive($"{format}'s writer takes none of the sizes it declares.");

    var expected = Library.FormatRegistry.DetectFromFile(file).ToString();
    Assert.That(ImageFormatDetector.Detect(file).ToString(), Is.EqualTo(expected));
    Assert.That(ImageFormatDetector.Detect(bytes!, file).ToString(), Is.EqualTo(expected));
  }

  [Test]
  public void ScientificFixturesAreDetectedAsTheLibraryDetectsThem() {
    var files = new DirectoryInfo(Path.Combine(AppContext.BaseDirectory, "ScientificFixtures")).GetFiles();
    Assert.That(files, Is.Not.Empty);
    foreach (var file in files) {
      var expected = Library.FormatRegistry.DetectFromFile(file).ToString();
      Assert.That(ImageFormatDetector.Detect(file).ToString(), Is.EqualTo(expected), file.Name);
      Assert.That(ImageFormatDetector.Detect(File.ReadAllBytes(file.FullName), file).ToString(), Is.EqualTo(expected), file.Name);
    }
  }

  [TestCase(".rm")]
  [TestCase(".dv")]
  [TestCase(".stk")]
  public void AnExtensionBetterKnownForOtherFilesDoesNotNameThem(string extension) {
    var bytes = new byte[4096];
    bytes[0] = 0x2E;
    bytes[1] = 0x52;
    var file = this._Write(bytes, extension);
    Assert.That(ImageFormatDetector.Detect(file), Is.EqualTo(ImageFormat.Unknown));
    Assert.That(ImageFormatDetector.Detect(bytes, file), Is.EqualTo(ImageFormat.Unknown));
  }

  [Test]
  public void PntIsNamedByContentNotByExtension() {
    foreach (var format in new[] { Library.ImageFormat.MacPaint, Library.ImageFormat.DeskMatePaint, Library.ImageFormat.PrismPaint }) {
      var bytes = SharedExtensionCases.Written(format)!;
      var file = this._Write(bytes, ".pnt");
      Assert.That(ImageFormatDetector.Detect(file).ToString(), Is.EqualTo(format.ToString()));
      Assert.That(ImageFormatDetector.Detect(bytes, file).ToString(), Is.EqualTo(format.ToString()));
    }
  }

  [Test]
  [Category("Conformance")]
  public void CorpusSamplesAreDetectedByContent() {
    var root = Environment.GetEnvironmentVariable(SharedExtensionCases.CorpusVariable);
    if (string.IsNullOrWhiteSpace(root))
      Assert.Ignore($"Set {SharedExtensionCases.CorpusVariable} to a folder holding the sembiance sample folders.");

    var checkedCount = 0;
    var failures = new List<string>();
    foreach (var (sample, format, extension) in SharedExtensionCases.CorpusSamples(root!)) {
      var bytes = File.ReadAllBytes(sample);
      if (!SharedExtensionCases.ReadableAs(format, bytes))
        continue;

      ++checkedCount;
      var detected = ImageFormatDetector.Detect(this._Write(bytes, extension)).ToString();
      if (detected != format)
        failures.Add($"{Path.GetFileName(sample)} as {extension}: {detected}, expected {format}");
    }

    Assert.That(checkedCount, Is.Positive);
    Assert.That(failures, Is.Empty);
  }
}
