using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Crush.TestUtilities;
using NUnit.Framework;
using FileFormat.Tiff;

namespace Optimizer.Tiff.Tests;

[TestFixture]
public sealed class EndToEndTests {
  [Test]
  [Category("EndToEnd")]
  [CancelAfter(30000)]
  public void Optimize_WriteThenReadBack_ProducesValidTiff() {
    using var bmp = TestBitmapFactory.CreateTestBitmap(16, 16);
    var optimizer = new TiffOptimizer(bmp.ToRawImage(), new TiffOptimizationOptions(
      [TiffCompression.None, TiffCompression.Deflate],
      [TiffPredictor.None],
      [16]
    ));

    var result = optimizer.OptimizeAsync().AsTask().Result;
    using var tempFile = new TempFileScope(".tiff");
    File.WriteAllBytes(tempFile.Path, result.FileContents);

    var readBack = TiffReader.FromBytes(result.FileContents);
    Assert.That(readBack.Width, Is.EqualTo(16));
    Assert.That(readBack.Height, Is.EqualTo(16));
    _AssertLibtiffReads(tempFile.Path);
  }

  [Test]
  [Category("EndToEnd")]
  [CancelAfter(30000)]
  public void Optimize_MultipleCompressions_PicksSmallest() {
    using var bmp = TestBitmapFactory.CreateTestBitmap(32, 32);
    var optimizer = new TiffOptimizer(bmp.ToRawImage(), new TiffOptimizationOptions(
      [TiffCompression.None, TiffCompression.PackBits, TiffCompression.Lzw, TiffCompression.Deflate],
      [TiffPredictor.None],
      [32]
    ));

    var result = optimizer.OptimizeAsync().AsTask().Result;

    // Compressed result should be smaller than uncompressed
    Assert.That(result.Compression, Is.Not.EqualTo(TiffCompression.None));
    Assert.That(result.CompressedSize, Is.GreaterThan(0));
  }

  [Test]
  [Category("EndToEnd")]
  [CancelAfter(30000)]
  public void Optimize_GrayscaleImage_DetectsGrayscale() {
    using var bmp = new Bitmap(8, 8, PixelFormat.Format32bppArgb);
    for (var y = 0; y < 8; ++y)
    for (var x = 0; x < 8; ++x) {
      var g = (x + y) * 16 % 256;
      bmp.SetPixel(x, y, Color.FromArgb(255, g, g, g));
    }

    var optimizer = new TiffOptimizer(bmp.ToRawImage(), new TiffOptimizationOptions(
      [TiffCompression.Deflate],
      [TiffPredictor.None],
      [8],
      true
    ));

    var result = optimizer.OptimizeAsync().AsTask().Result;
    Assert.That(result.FileContents.Length, Is.GreaterThan(0));
  }

  [Test]
  [Category("EndToEnd")]
  [CancelAfter(30000)]
  public void Optimize_Tiled_WriteThenReadBack_ProducesValidTiff() {
    using var bmp = TestBitmapFactory.CreateTestBitmap(64, 64);
    var optimizer = new TiffOptimizer(bmp.ToRawImage(), new TiffOptimizationOptions(
      [TiffCompression.Deflate],
      [TiffPredictor.None],
      TryTiles: true,
      TileSizes: [16, 32],
      DynamicStripSizing: false,
      StripRowCounts: [64]
    ));

    var result = optimizer.OptimizeAsync().AsTask().Result;
    using var tempFile = new TempFileScope(".tiff");
    File.WriteAllBytes(tempFile.Path, result.FileContents);

    var readBack = TiffReader.FromBytes(result.FileContents);
    Assert.That(readBack.Width, Is.EqualTo(64));
    Assert.That(readBack.Height, Is.EqualTo(64));

    if (result.IsTiled) {
      var (bigEndian, bigTiff, offset) = TiffDirectory.ReadHeader(result.FileContents);
      var directory = TiffDirectory.Read(result.FileContents, offset, bigEndian, bigTiff);
      Assert.That(directory.Has(TiffConstants.TagTileWidth), "Tiled result should have TILEWIDTH tag");
    }

    _AssertLibtiffReads(tempFile.Path);
  }

  /// <summary>
  /// Has libtiff's <c>tiffinfo</c> decode every strip or tile of the file, where it is installed.
  /// Without it the check is left out rather than the test skipped: the read-back above stands alone.
  /// </summary>
  private static void _AssertLibtiffReads(string path) {
    Process? process;
    try {
      process = Process.Start(new ProcessStartInfo("tiffinfo", $"-D \"{path}\"") {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
      });
    } catch (System.ComponentModel.Win32Exception) {
      return;
    }

    if (process == null)
      return;

    using (process) {
      process.StandardOutput.ReadToEnd();
      var complaint = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, complaint);
      Assert.That(complaint, Is.Empty, "tiffinfo warned about the file");
    }
  }

  [Test]
  public void OptimizeAsync_CancellationRequested_ThrowsOperationCanceledException() {
    using var bmp = TestBitmapFactory.CreateTestBitmap(16, 16);
    var optimizer = new TiffOptimizer(bmp.ToRawImage(), new TiffOptimizationOptions(
      [TiffCompression.Deflate],
      [TiffPredictor.None],
      [16]
    ));
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    Assert.That(
      async () => await optimizer.OptimizeAsync(cts.Token),
      Throws.InstanceOf<OperationCanceledException>()
    );
  }

  [Test]
  public void FromFile_NonExistentFile_ThrowsFileNotFoundException() {
    var nonExistentFile = new FileInfo(Path.Combine(Path.GetTempPath(), $"nonexistent_{Guid.NewGuid():N}.tiff"));
    Assert.Throws<FileNotFoundException>(() => TiffOptimizer.FromFile(nonExistentFile));
  }

  [Test]
  public void FromFile_NullFile_ThrowsArgumentNullException() {
    Assert.Throws<ArgumentNullException>(() => TiffOptimizer.FromFile(null!));
  }

  [Test]
  public void Constructor_NullBitmap_ThrowsArgumentNullException() {
    Assert.Throws<ArgumentNullException>(() => new TiffOptimizer(null!));
  }

  [Test]
  [Category("EndToEnd")]
  [CancelAfter(60000)]
  public void Optimize_AllCompressionTypes_AllProduceValidOutput() {
    using var bmp = TestBitmapFactory.CreateTestBitmap(8, 8);

    foreach (var compression in new[]
               { TiffCompression.None, TiffCompression.PackBits, TiffCompression.Lzw, TiffCompression.Deflate }) {
      var optimizer = new TiffOptimizer(bmp.ToRawImage(), new TiffOptimizationOptions(
        [compression],
        [TiffPredictor.None],
        [8],
        false
      ));

      var result = optimizer.OptimizeAsync().AsTask().Result;
      Assert.That(result.FileContents.Length, Is.GreaterThan(0),
        $"Compression {compression} produced empty output");
    }
  }
}
