using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dst;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests.Embroidery;

namespace FileFormat.Hus.Tests;

/// <summary>
/// Husqvarna Viking HUS held to pyembroidery: its reading of the EmbroidePy samples, captured in
/// Fixtures/Hus, and, where it is installed, its reading of what the writer here writes.
/// </summary>
[TestFixture]
public sealed class HusTests {

  private const string _Folder = "Hus";

  private static readonly string[] _Samples = [
    "random1-me.hus", "random1-premier.hus", "random1-wilcom.HUS", "scene-wilcom.HUS", "spiralbox-me.hus", "spiralbox-wilcom.HUS",
  ];

  private static HusFile _Read(string name) => HusReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, name));

  /// <summary>Pictures in Husqvarna chart colours, so the writer keeps every colour exactly.</summary>
  private static IEnumerable<TestCaseData> _Pictures() {
    int[] chart = [0x0000E7, 0xFF0000, 0x00C600, 0xFFFF00, 0x840084, 0x845200, 0xFF8CA5, 0x000084];
    yield return new TestCaseData(EmbroideryFixtures.Blocks(1, 1, chart)).SetArgDisplayNames("1x1");
    yield return new TestCaseData(EmbroideryFixtures.Blocks(7, 3, chart[..4])).SetArgDisplayNames("7x3");
    yield return new TestCaseData(EmbroideryFixtures.Blocks(64, 48, chart)).SetArgDisplayNames("64x48");
    yield return new TestCaseData(EmbroideryFixtures.Blocks(301, 9, [0xFF0000])).SetArgDisplayNames("301x9, runs longer than a record reaches");
    yield return new TestCaseData(EmbroideryFixtures.TransparentEdges(0xFF0000, 0x0000E7)).SetArgDisplayNames("transparent edges");
  }

  // ============================================================================================
  // Reader
  // ============================================================================================

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void TheStitchListIsTheOnePyEmbroideryRead(string name)
    => Assert.That(EmbroideryFixtures.Lines(_Read(name).Stitches), Is.EqualTo(EmbroideryFixtures.StitchLines(_Folder, name)));

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void TheThreadsAreTheOnesPyEmbroideryNamed(string name)
    => Assert.That(EmbroideryFixtures.ThreadLines(_Read(name).Threads), Is.EqualTo(EmbroideryFixtures.ThreadLines(_Folder, name)));

  [TestCaseSource(nameof(_Samples))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsTheSamplesAsTheReaderDoes(string name) {
    var file = _Read(name);
    var expected = EmbroideryFixtures.Lines(file.Stitches).Concat(EmbroideryFixtures.ThreadLines(file.Threads).Select(static t => "THREAD " + t));
    Assert.That(EmbroideryFixtures.PyEmbroideryRead(EmbroideryFixtures.PathOf(_Folder, name)), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode(string name) {
    var bytes = EmbroideryFixtures.Bytes(_Folder, name);
    var info = HusFile.ReadImageInfo(bytes.AsSpan(0, HusFile.HeaderSize));
    var image = HusFile.ToRawImage(HusReader.FromBytes(bytes));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel), Is.EqualTo((image.Width, image.Height, 24)));
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void TheHeaderExtentsAreTheBoundsOfTheStitches(string name) {
    var file = _Read(name);
    Assert.That(file.StatedExtents, Is.EqualTo(HusStitchStreams.Extents(file.Stitches)));
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void ASampleIsDetectedByItsMagic(string name)
    => Assert.That(FormatRegistry.DetectFromBytes(EmbroideryFixtures.Bytes(_Folder, name)), Is.EqualTo(ImageFormat.Hus));

  // ============================================================================================
  // Compression
  // ============================================================================================

  [TestCase(1)]
  [TestCase(5)]
  [TestCase(255)]
  [TestCase(256)]
  [TestCase(512)]
  [TestCase(513)]
  [TestCase(65535)]
  [TestCase(70000)]
  [Category("Unit")]
  public void StoredBlocksExpandToWhatWasCompressed(int length) {
    var data = new byte[length];
    new Random(length).NextBytes(data);
    var expanded = HusCompression.Expand(HusCompression.Compress(data), length);
    Assert.That(expanded.Take(length), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void AStreamReferringBackBeforeItsStartIsRefused() {
    // A block whose literal code has a single symbol, 300: a back-reference of three bytes into an
    // empty output.
    var bits = new List<int>();
    void Put(int value, int count) { for (var i = count - 1; i >= 0; --i) bits.Add((value >> i) & 1); }
    Put(1, 16);
    Put(0, 5); Put(0, 5);
    Put(0, 9); Put(300, 9);
    Put(0, 5); Put(0, 5);
    var bytes = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      bytes[i / 8] |= (byte)(bits[i] << (7 - i % 8));

    Assert.Throws<InvalidDataException>(() => HusCompression.Expand(bytes, 10));
  }

  // ============================================================================================
  // Writer
  // ============================================================================================

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void RoundTrip_APictureInChartColoursIsLossless(RawImage picture) {
    var written = HusWriter.ToBytes(HusFile.FromRawImage(picture));
    EmbroideryFixtures.AssertSamePicture(HusFile.ToRawImage(HusReader.FromBytes(written)), picture);
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Unit")]
  public void TheWrittenHeaderStatesWhatTheRecordsHold(RawImage picture) {
    var written = HusWriter.ToBytes(HusFile.FromRawImage(picture));
    var file = HusReader.FromBytes(written);
    var info = HusFile.ReadImageInfo(written)!.Value;
    Assert.Multiple(() => {
      Assert.That(file.StatedExtents, Is.EqualTo(HusStitchStreams.Extents(file.Stitches)));
      Assert.That(file.StatedRecordCount, Is.EqualTo(file.Stitches.Count));
      Assert.That((info.Width, info.Height), Is.EqualTo((picture.Width, picture.Height)));
    });
  }

  [Test]
  [Category("Unit")]
  public void APictureInOtherColoursIsWrittenInTheNearestChartThreads() {
    var file = HusFile.FromRawImage(EmbroideryFixtures.Blocks(9, 4, [0xFE0102, 0x0203E0]));
    Assert.That(file.Threads.Select(static t => t.Color), Is.EqualTo(new[] { 0xFF0000, 0x0000E7 }));
  }

  [TestCaseSource(nameof(_Samples))]
  [Category("Unit")]
  public void RewritingASampleKeepsItsDesign(string name) {
    var file = _Read(name);
    var again = HusReader.FromBytes(HusWriter.ToBytes(file));
    Assert.Multiple(() => {
      Assert.That(EmbroideryFixtures.Lines(again.Stitches), Is.EqualTo(EmbroideryFixtures.Lines(file.Stitches)));
      Assert.That(again.Threads, Is.EqualTo(file.Threads));
      Assert.That(again.Unknown, Is.EqualTo(file.Unknown));
    });
  }

  [TestCaseSource(nameof(_Pictures))]
  [Category("Conformance")]
  public void PyEmbroideryLive_ReadsWhatTheWriterWroteAsTheReaderDoes(RawImage picture) {
    var written = HusWriter.ToBytes(HusFile.FromRawImage(picture));
    var file = HusReader.FromBytes(written);
    var expected = EmbroideryFixtures.Lines(file.Stitches).Concat(EmbroideryFixtures.ThreadLines(file.Threads).Select(static t => "THREAD " + t));
    Assert.That(EmbroideryFixtures.PyEmbroideryReadBytes(written, "written.hus"), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void ACommandHusHasNoRecordForIsRefused() {
    var file = new HusFile { Stitches = [new(0, 0, DstCommand.Stitch), new(3, 3, DstCommand.Stop), new(5, 5, DstCommand.Stitch)] };
    Assert.Throws<ArgumentException>(() => HusWriter.ToBytes(file));
  }

  // ============================================================================================
  // Refusal
  // ============================================================================================

  [TestCaseSource(typeof(EmbroideryFixtures), nameof(EmbroideryFixtures.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => HusReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Hus));
      Assert.That(HusFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutInsideItsHeaderIsRefused()
    => Assert.Throws<InvalidDataException>(() => HusReader.FromBytes(EmbroideryFixtures.Bytes(_Folder, "random1-me.hus")[..30]));

  [Test]
  [Category("Unit")]
  public void StreamOffsetsPastTheEndAreRefused() {
    var bytes = EmbroideryFixtures.Bytes(_Folder, "random1-me.hus");
    BitConverter.GetBytes(bytes.Length + 10).CopyTo(bytes, 28);
    var error = Assert.Throws<InvalidDataException>(() => HusReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("offsets"));
  }

  [Test]
  [Category("Unit")]
  public void AColourOutsideTheChartIsRefused() {
    var bytes = EmbroideryFixtures.Bytes(_Folder, "random1-me.hus");
    bytes[HusFile.HeaderSize] = 29;
    bytes[HusFile.HeaderSize + 1] = 0;
    var error = Assert.Throws<InvalidDataException>(() => HusReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain("chart"));
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdRecordCountIsRefusedBeforeAnythingIsAllocated() {
    var bytes = EmbroideryFixtures.Bytes(_Folder, "random1-me.hus");
    BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, 4);
    Assert.Throws<InvalidDataException>(() => HusReader.FromBytes(bytes));
  }
}
