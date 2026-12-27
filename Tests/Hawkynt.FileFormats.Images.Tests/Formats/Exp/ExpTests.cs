using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Embroidery;
using FileFormat.Embroidery.Tests;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Exp.Tests;

[TestFixture]
public sealed class ExpTests : EmbroideryFormatTests {

  protected override string Extension => "exp";
  protected override ImageFormat Format => ImageFormat.Exp;
  protected override IReadOnlyList<int> ExactColors => [];

  protected override (IReadOnlyList<EmbroideryStitch> Stitches, IReadOnlyList<EmbroideryThread?> Threads) Read(byte[] bytes)
    => (ExpReader.FromBytes(bytes).Stitches, []);

  protected override RawImage Draw(byte[] bytes) => ExpFile.ToRawImage(ExpReader.FromBytes(bytes));
  protected override byte[] Write(RawImage picture) => ExpWriter.ToBytes(ExpFile.FromRawImage(picture));
  protected override byte[] Write(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread?> threads) => ExpWriter.ToBytes(new ExpFile { Stitches = stitches });
  protected override byte[] Rewrite(byte[] bytes) => ExpWriter.ToBytes(ExpReader.FromBytes(bytes));
  protected override ImageInfo? Info(byte[] bytes) => ExpFile.ReadImageInfo(bytes);
  protected override bool HasEndMarker => false;
  protected override bool HasSignature => false;

  [Test]
  [Category("Unit")]
  public void ATextFileIsNotDetectedAsExp() {
    var text = System.Text.Encoding.ASCII.GetBytes(string.Concat(System.Linq.Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 20)));
    Assert.That(FormatRegistry.DetectFromBytes(text), Is.Not.EqualTo(ImageFormat.Exp));
  }

  [Test]
  [Category("Unit")]
  public void AnOpeningJumpIsDetectedByContent() {
    // Real files open with a few stitches and a jump (FF 00 80 04 ...), as do this writer's.
    byte[] real = [0x01, 0x0F, 0xFF, 0x00, 0x80, 0x04, 0x1D, 0x4A, 0x0A, 0x00, 0x0A, 0x00, 0x0A, 0x00];
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(real), Is.EqualTo(ImageFormat.Exp));
      Assert.That(FormatRegistry.DetectFromBytes(EmbroideryFixtures.Bytes("outline_fill.exp")), Is.EqualTo(ImageFormat.Exp));
      Assert.That(FormatRegistry.DetectFromBytes(this.Write(EmbroideryFixtures.Picture(5, 3, [0x102030, 0xA0B0C0]))), Is.EqualTo(ImageFormat.Exp));
    });
  }

  [Test]
  [Category("Unit")]
  public void HeaderlessBytesWithoutAnEarlyJumpAreLeftToTheExtension() {
    Assert.That(FormatRegistry.DetectFromBytes(new byte[64]), Is.Not.EqualTo(ImageFormat.Exp));
    byte[] lateJump = [0x0A, 0x00, 0x0A, 0x00, 0x0A, 0x00, 0x0A, 0x00, 0x80, 0x04, 0x05, 0x05, 0x0A, 0x00];
    Assert.That(FormatRegistry.DetectFromBytes(lateJump), Is.Not.EqualTo(ImageFormat.Exp));
  }
}
