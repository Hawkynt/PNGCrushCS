using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Embroidery.Tests;

/// <summary>
/// What every stitch format here is held to: pyembroidery's reading of the fixtures and of what the
/// writer wrote, the PES drawing, round trips, detection and refusal.
/// </summary>
public abstract class EmbroideryFormatTests {

  protected static readonly string[] Designs = EmbroideryFixtures.Designs;

  /// <summary>The extension, without the dot.</summary>
  protected abstract string Extension { get; }

  protected abstract ImageFormat Format { get; }

  /// <summary>Colours the format keeps exactly, for the lossless round trip; empty where it keeps none.</summary>
  protected abstract IReadOnlyList<int> ExactColors { get; }

  protected abstract (IReadOnlyList<EmbroideryStitch> Stitches, IReadOnlyList<EmbroideryThread?> Threads) Read(byte[] bytes);

  protected abstract RawImage Draw(byte[] bytes);

  protected abstract byte[] Write(RawImage picture);

  /// <summary>Writes a stitch list and its threads with no other metadata.</summary>
  protected abstract byte[] Write(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread?> threads);

  /// <summary>Reads a fixture and writes it back with all the metadata it read.</summary>
  protected abstract byte[] Rewrite(byte[] bytes);

  protected abstract ImageInfo? Info(byte[] bytes);

  /// <summary>Whether the format marks its end, so that a file cut at a record boundary is detectably cut.</summary>
  /// <summary>Whether the format starts with bytes of its own; a headerless one may be claimed by
  /// another format's signature first.</summary>
  protected virtual bool HasSignature => true;

  protected virtual bool HasEndMarker => true;

  private List<string> _Lines(byte[] bytes) {
    var (stitches, threads) = this.Read(bytes);
    return EmbroideryOracle.Lines(stitches, threads);
  }

  private byte[] _Fixture(string design) => EmbroideryFixtures.Bytes($"{design}.{this.Extension}");

  private IEnumerable<RawImage> _Pictures() {
    var colors = this.ExactColors.Count != 0 ? this.ExactColors : [0xED171F, 0x0A55A3, 0xFFFF00];
    yield return EmbroideryFixtures.Picture(1, 1, colors.Take(1).ToList());
    yield return EmbroideryFixtures.Picture(37, 11, colors);
    yield return EmbroideryFixtures.Framed(colors[^1]);
    yield return EmbroideryFixtures.Picture(300, 7, [0x123456, 0xABCDEF, 0x777777]);
  }

  // ============================================================================================
  // Against pyembroidery's reading, captured
  // ============================================================================================

  [TestCaseSource(nameof(Designs))]
  [Category("Unit")]
  public void TheStitchListAndThreadsAreThePyEmbroideryRead(string design)
    => Assert.That(this._Lines(this._Fixture(design)), Is.EqualTo(EmbroideryFixtures.Expected($"{design}.{this.Extension}")));

  [TestCaseSource(nameof(Designs))]
  [Category("Unit")]
  public void TheDrawnDesignIsTheOneThePyEmbroideryConvertedPesDraws(string design) {
    var bytes = this._Fixture(design);
    EmbroideryFixtures.AssertDrawsLikePes(this.Read(bytes).Stitches, this.Draw(bytes), EmbroideryFixtures.Bytes($"{design}.{this.Extension}.pes"));
  }

  [TestCaseSource(nameof(Designs))]
  [Category("Unit")]
  public void AFixtureWrittenAgainReadsTheSame(string design) {
    var bytes = this._Fixture(design);
    Assert.That(this._Lines(this.Rewrite(bytes)), Is.EqualTo(this._Lines(bytes)));
  }

  // ============================================================================================
  // Against pyembroidery, live
  // ============================================================================================

  [TestCaseSource(nameof(Designs))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheFixturesAsTheReaderDoes(string design)
    => Assert.That(this._Lines(this._Fixture(design)), Is.EqualTo(EmbroideryOracle.Read(EmbroideryFixtures.PathOf($"{design}.{this.Extension}"))));

  [Test]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWriterWroteAsTheReaderDoes() {
    foreach (var picture in this._Pictures()) {
      var bytes = this.Write(picture);
      var theirs = EmbroideryFixtures.WithFile("written." + this.Extension, bytes, EmbroideryOracle.Read);
      Assert.That(this._Lines(bytes), Is.EqualTo(theirs), $"{picture.Width}x{picture.Height}");
    }
  }

  [TestCaseSource(nameof(Designs))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsARewrittenFixtureAsTheReaderDoes(string design) {
    var (stitches, threads) = this.Read(this._Fixture(design));
    var bytes = this.Write(stitches, threads);
    var theirs = EmbroideryFixtures.WithFile("rewritten." + this.Extension, bytes, EmbroideryOracle.Read);
    Assert.That(this._Lines(bytes), Is.EqualTo(theirs));
  }

  // ============================================================================================
  // Round trips
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void RoundTrip_APictureKeepsItsStitchesAndTheColoursTheFormatKeeps() {
    foreach (var picture in this._Pictures().Take(3)) {
      var back = this.Draw(this.Write(picture));
      Assert.That((back.Width, back.Height), Is.EqualTo((picture.Width, picture.Height)));

      var source = picture.ToRgba32();
      for (var i = 0; i < picture.Width * picture.Height; ++i) {
        var bare = source[i * 4 + 3] == 0;
        var drawn = back.PixelData.AsSpan(i * 3, 3).ToArray();
        if (bare)
          Assert.That(drawn, Is.EqualTo(new byte[] { 255, 255, 255 }), $"pixel {i} of {picture.Width}x{picture.Height} is bare cloth");
        else if (this.ExactColors.Count != 0)
          Assert.That(drawn, Is.EqualTo(source.AsSpan(i * 4, 3).ToArray()), $"pixel {i} of {picture.Width}x{picture.Height}");
        else
          Assert.That(drawn, Is.Not.EqualTo(new byte[] { 255, 255, 255 }), $"pixel {i} of {picture.Width}x{picture.Height} is sewn");
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_ThroughTheRegistry() {
    var picture = EmbroideryFixtures.Picture(23, 9, this.ExactColors.Count != 0 ? this.ExactColors : [0xED171F, 0x0A55A3]);
    var bytes = FormatRegistry.GetEntry(this.Format)!.ConvertFromRawImage!(picture);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(this.Format));
      Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Contain(this.Format));
      var back = FormatRegistry.GetEntry(this.Format)!.LoadRawImageFromBytes(bytes)!;
      Assert.That((back.Width, back.Height), Is.EqualTo((23, 9)));
    });
  }

  [Test]
  [Category("Unit")]
  public void AMoveLongerThanOneRecordIsSplitAndComesBackWhole() {
    var stitches = new List<EmbroideryStitch> {
      new(0, 0, EmbroideryCommand.Stitch), new(3000, -2000, EmbroideryCommand.Jump),
      new(3010, -2000, EmbroideryCommand.Stitch), new(3610, -2000, EmbroideryCommand.Stitch), new(3610, -2000, EmbroideryCommand.End),
    };
    var (back, _) = this.Read(this.Write(stitches, [new EmbroideryThread(0xED171F)]));
    var sewn = back.Where(static s => s.Command == EmbroideryCommand.Stitch).Select(static s => (EmbroideryCanvas.Round(s.X), EmbroideryCanvas.Round(s.Y))).ToList();
    Assert.That(sewn[0], Is.EqualTo((0, 0)));
    Assert.That(sewn[^1], Is.EqualTo((3610, -2000)));
    Assert.That(sewn, Does.Contain((3010, -2000)));
  }

  [TestCaseSource(nameof(Designs))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string design) {
    var bytes = this._Fixture(design);
    var picture = this.Draw(bytes);
    var info = this.Info(bytes);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((picture.Width, picture.Height)));
  }

  // ============================================================================================
  // Detection and refusal
  // ============================================================================================

  [TestCaseSource(nameof(Designs))]
  [Category("Unit")]
  public void AFileIsDetected(string design) {
    var bytes = this._Fixture(design);
    if (this.HasSignature)
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(this.Format));
    else
      // Headerless: what the bytes cannot tell, the extension does.
      Assert.That(EmbroideryFixtures.WithFile(design + "." + this.Extension, bytes, static p => FormatRegistry.DetectFromFile(new FileInfo(p))), Is.EqualTo(this.Format));
  }

  [TestCaseSource(typeof(EmbroideryFixtures), nameof(EmbroideryFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => this.Read(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(this.Format));
      Assert.That(this.Info(foreign), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void ACutFileIsRefused() {
    var bytes = this._Fixture("outline_fill");
    // Without an end marker only a cut inside a record shows.
    var lengths = this.HasEndMarker ? new[] { 1, 7, 100, bytes.Length - 1 } : [1, 7, bytes.Length - 1];
    foreach (var length in lengths)
      Assert.Throws<InvalidDataException>(() => this.Read(bytes.AsSpan(0, length).ToArray()), $"cut to {length} bytes");
  }

  [Test]
  [Category("Unit")]
  public void AFullyTransparentPictureIsRefused()
    => Assert.Throws<ArgumentException>(() => this.Write(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = new byte[16] }));

  // ============================================================================================
  // Real files
  // ============================================================================================

  [Test]
  [Category("Integration")]
  public void TheSampleCorpus() {
    var files = EmbroideryOracle.Corpus().GetFiles("*." + this.Extension, SearchOption.AllDirectories);
    if (files.Length == 0)
      Assert.Ignore($"no .{this.Extension} files in EMBROIDERY_CORPUS");

    foreach (var path in files) {
      var bytes = File.ReadAllBytes(path.FullName);
      Assert.That(this._Lines(bytes), Is.EqualTo(EmbroideryOracle.Read(path.FullName)), path.Name);
      var detected = FormatRegistry.DetectFromBytes(bytes);
      if (this.HasSignature)
        Assert.That(detected, Is.EqualTo(this.Format), path.Name);
      else if (detected != this.Format)
        TestContext.Out.WriteLine($"{path.Name} is detected as {detected}: a signature of another format claims its first bytes.");
      Assert.That(this.Draw(bytes).Width, Is.GreaterThan(0));
      Assert.That(this._Lines(this.Rewrite(bytes)), Is.EqualTo(this._Lines(bytes)), path.Name + " written again");
    }
  }
}
