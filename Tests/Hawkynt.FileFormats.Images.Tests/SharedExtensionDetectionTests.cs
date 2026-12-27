using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MacPaint;

namespace Hawkynt.FileFormats.Images.Tests;

/// <summary>
/// A file whose extension several formats share is named by its content, not by whichever of them
/// registered the extension first.
/// </summary>
[TestFixture]
public sealed class SharedExtensionDetectionTests {

  private DirectoryInfo _scratch = null!;

  [OneTimeSetUp]
  public void CreateScratch() => this._scratch = Directory.CreateTempSubdirectory("shared-extension-");

  [OneTimeTearDown]
  public void DeleteScratch() => this._scratch.Delete(recursive: true);

  private FileInfo _Named(string extension) => new(Path.Combine(this._scratch.FullName, Path.GetRandomFileName() + extension));

  private FileInfo _Write(byte[] bytes, string extension) {
    var file = this._Named(extension);
    File.WriteAllBytes(file.FullName, bytes);
    return file;
  }

  private static IEnumerable<TestCaseData> _WriterCases()
    => SharedExtensionCases.WriterCases().Select(c => new TestCaseData(c.Extension, c.Format).SetName($"WriterOutputIsDetectedByContent({c.Extension}, {c.Format})"));

  [Test]
  public void TheSharedExtensionsAreTheOnesKnown() {
    var shared = SharedExtensionCases.SharedExtensions().ToArray();
    Assert.That(shared, Does.Contain(".pnt").And.Contain(".shr").And.Contain(".rad").And.Contain(".scr")
      .And.Contain(".pix").And.Contain(".rle").And.Contain(".raw").And.Contain(".nii.gz"));
    Assert.That(FormatRegistry.DetectCandidatesFromExtension(".pnt"),
      Is.EquivalentTo(new[] { ImageFormat.DeskMatePaint, ImageFormat.MacPaint, ImageFormat.PrismPaint }));
  }

  [TestCaseSource(nameof(_WriterCases))]
  public void WriterOutputIsDetectedByContent(string extension, ImageFormat format) {
    var file = this._Named(extension);
    var bytes = SharedExtensionCases.Written(format, file);
    if (bytes == null)
      Assert.Inconclusive($"{format}'s writer takes none of the sizes it declares.");

    var detected = FormatRegistry.DetectFromFile(file);
    if (detected != format) {
      var sameLayout = SharedExtensionCases.SameLayout.Contains((extension, format.ToString(), detected.ToString()));
      Assert.That(sameLayout || SharedExtensionCases.DecodeAlike(format, detected, bytes!), Is.True,
        $"{format} written as {extension} was detected as {detected}, which reads it differently.");
    }

    // Whatever the format's own reader can open, opening the file by name opens too.
    if (FormatRegistry.GetEntry(format)!.LoadRawImage(file) is { HasEnoughPixelData: true })
      Assert.That(FormatRegistry.Read(file), Is.Not.Null);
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
      var detected = FormatRegistry.DetectFromFile(this._Write(bytes, extension));
      if (detected.ToString() != format)
        failures.Add($"{Path.GetFileName(sample)} as {extension}: {detected}, expected {format}");
    }

    Assert.That(checkedCount, Is.Positive);
    Assert.That(failures, Is.Empty);
  }

  [Test]
  public void MacPaintIsToldFromTheOtherPntFormats() {
    var macPaint = SharedExtensionCases.Written(ImageFormat.MacPaint)!;
    var deskMate = SharedExtensionCases.Written(ImageFormat.DeskMatePaint)!;
    var prism = SharedExtensionCases.Written(ImageFormat.PrismPaint)!;

    Assert.That(FormatRegistry.DetectFromFile(this._Write(macPaint, ".pnt")), Is.EqualTo(ImageFormat.MacPaint));
    Assert.That(FormatRegistry.DetectFromFile(this._Write(deskMate, ".pnt")), Is.EqualTo(ImageFormat.DeskMatePaint));
    Assert.That(FormatRegistry.DetectFromFile(this._Write(prism, ".pnt")), Is.EqualTo(ImageFormat.PrismPaint));
    Assert.That(FormatRegistry.Read(this._Write(macPaint, ".pnt"))!.Width, Is.EqualTo(576));
  }

  [Test]
  public void MacPaintStructureCheckFollowsThePackBits() {
    var written = SharedExtensionCases.Written(ImageFormat.MacPaint)!;
    Assert.That(MacPaintReader.HasPaintStructure(written), Is.True);

    // Behind a MacBinary header, whose data fork length bounds the document.
    var wrapped = new byte[128 + written.Length + 300];
    wrapped[1] = 5;
    "Paint"u8.CopyTo(wrapped.AsSpan(2));
    wrapped[83] = (byte)(written.Length >> 24);
    wrapped[84] = (byte)(written.Length >> 16);
    wrapped[85] = (byte)(written.Length >> 8);
    wrapped[86] = (byte)written.Length;
    written.CopyTo(wrapped, 128);
    Assert.That(MacPaintReader.HasPaintStructure(wrapped), Is.True);

    // A stream that stops short of 720 rows, or leaves far more than padding after them.
    Assert.That(MacPaintReader.HasPaintStructure(written.AsSpan(0, written.Length / 2)), Is.False);
    Assert.That(MacPaintReader.HasPaintStructure([.. written, .. new byte[10000]]), Is.False);
    Assert.That(MacPaintReader.HasPaintStructure(SharedExtensionCases.Written(ImageFormat.PrismPaint)), Is.False);
  }

  [Test]
  public void CompoundExtensionIsHonoured() {
    var bytes = SharedExtensionCases.Written(ImageFormat.NiftiGzip)!;
    Assert.That(FormatRegistry.DetectFromFile(this._Write(bytes, ".nii.gz")), Is.EqualTo(ImageFormat.NiftiGzip));
  }

  [Test]
  public void UnsharedExtensionIsDetectedAsBefore() {
    var png = SharedExtensionCases.Written(ImageFormat.Png)!;
    Assert.That(FormatRegistry.DetectFromFile(this._Write(png, ".png")), Is.EqualTo(ImageFormat.Png));
  }

  // ------------------------------------------------------------------------------------------
  // The resolution order itself, on candidates whose answers are fixed.
  // ------------------------------------------------------------------------------------------

  private static SharedExtensionCandidate<string> _Candidate(
    string name,
    int priority = 100,
    bool magic = false,
    bool? signature = null,
    bool? content = null,
    bool parses = false,
    Action? onParse = null)
    => new(name, priority, magic ? _ => true : null, _ => signature, _ => content, _ => {
      onParse?.Invoke();
      return parses;
    });

  private static SharedExtensionDetection.MagicMatch<string> _NoMagic => new(string.Empty, 0, false);

  [Test]
  public void SignatureOutranksStructureAndTrialParse() {
    var winner = SharedExtensionDetection.Resolve(
      [_Candidate("Structural", content: true, parses: true), _Candidate("Signed", signature: true)],
      new byte[16], true, _NoMagic, string.Empty);
    Assert.That(winner, Is.EqualTo("Signed"));
  }

  [Test]
  public void ForeignMagicThatReadsTheFileKeepsIt() {
    var winner = SharedExtensionDetection.Resolve(
      [_Candidate("Structural", content: true)],
      new byte[16], true, new("Foreign", 100, true, _ => true), string.Empty);
    Assert.That(winner, Is.EqualTo("Foreign"));
  }

  [Test]
  public void ForeignMagicThatCannotReadTheFileIsACoincidence() {
    var winner = SharedExtensionDetection.Resolve(
      [_Candidate("First"), _Candidate("Structural", content: true)],
      new byte[16], true, new("Foreign", 100, true, _ => false), string.Empty);
    Assert.That(winner, Is.EqualTo("Structural"));
  }

  [Test]
  public void BetterPrioritisedCandidateSignatureOutranksTheHeaderMatch() {
    // NIfTI's magic sits past the 64 bytes the magic table is shown, so Analyze wins the header.
    var winner = SharedExtensionDetection.Resolve(
      [_Candidate("Analyze", signature: true), _Candidate("NiftiPair", priority: 90, signature: true)],
      new byte[400], true, new("Analyze", 100, false), string.Empty);
    Assert.That(winner, Is.EqualTo("NiftiPair"));
  }

  [Test]
  public void RejectedCandidatesAreNeverTrialParsed() {
    var parsed = new List<string>();
    var winner = SharedExtensionDetection.Resolve(
      [
        _Candidate("SaysNo", signature: false, parses: true, onParse: () => parsed.Add("SaysNo")),
        _Candidate("StructureSaysNo", content: false, parses: true, onParse: () => parsed.Add("StructureSaysNo")),
        _Candidate("Lenient", parses: true, onParse: () => parsed.Add("Lenient")),
      ],
      new byte[16], true, _NoMagic, string.Empty);
    Assert.That(winner, Is.EqualTo("Lenient"));
    Assert.That(parsed, Is.EqualTo(new[] { "Lenient" }));
  }

  [Test]
  public void NoTrialParseOfATruncatedPrefix() {
    var winner = SharedExtensionDetection.Resolve(
      [_Candidate("Default"), _Candidate("Lenient", parses: true)],
      new byte[16], false, _NoMagic, string.Empty);
    Assert.That(winner, Is.EqualTo("Default"));
  }

  [Test]
  public void NothingDecidingFallsBackToTheExtensionDefault() {
    var winner = SharedExtensionDetection.Resolve(
      [_Candidate("Default"), _Candidate("Other")],
      new byte[16], true, _NoMagic, string.Empty);
    Assert.That(winner, Is.EqualTo("Default"));
  }

  [Test]
  public void AnUnrivalledHeaderMatchReadsNothingMore() {
    using var stream = new CountingStream(new byte[100_000]);
    var winner = SharedExtensionDetection.Detect(
      stream,
      [_Candidate("Signed"), _Candidate("Other", priority: 200)],
      64,
      _ => new("Signed", 100, true),
      string.Empty);
    Assert.That(winner, Is.EqualTo("Signed"));
    Assert.That(stream.BytesRead, Is.EqualTo(64));
  }

  [Test]
  public void AnUndecidedHeaderReadsAtMostTheContentLimit() {
    using var stream = new CountingStream(new byte[SharedExtensionDetection.ContentLimit + 1000]);
    SharedExtensionDetection.Detect(stream, [_Candidate("A"), _Candidate("B", parses: true)], 64, _ => _NoMagic, string.Empty);
    Assert.That(stream.BytesRead, Is.LessThanOrEqualTo(64 + SharedExtensionDetection.ContentLimit));
  }

  private sealed class CountingStream(byte[] data) : MemoryStream(data, false) {
    public long BytesRead { get; private set; }

    public override int Read(byte[] buffer, int offset, int count) {
      var read = base.Read(buffer, offset, count);
      this.BytesRead += read;
      return read;
    }

    public override int Read(Span<byte> buffer) {
      var read = base.Read(buffer);
      this.BytesRead += read;
      return read;
    }
  }

  [Test]
  [Category("Performance")]
  public void SharedExtensionDetectionStaysCheap() {
    var files = SharedExtensionCases.WriterCases()
      .Select(c => (c.Extension, Bytes: SharedExtensionCases.Written(c.Format)))
      .Where(c => c.Bytes != null)
      .Select(c => this._Write(c.Bytes!, c.Extension))
      .ToArray();
    foreach (var file in files)
      FormatRegistry.DetectFromFile(file);

    var watch = Stopwatch.StartNew();
    foreach (var file in files)
      FormatRegistry.DetectFromFile(file);

    var perFile = watch.Elapsed.TotalMilliseconds / files.Length;
    TestContext.Out.WriteLine($"{files.Length} files under shared extensions: {perFile:F2} ms each.");
    Assert.That(perFile, Is.LessThan(25));
  }
}
