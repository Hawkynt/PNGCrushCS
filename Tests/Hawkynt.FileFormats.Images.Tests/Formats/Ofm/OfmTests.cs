using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.MachineEmbroidery.Tests;
using FileFormat.Fpx;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Ofm.Tests;

/// <summary>Melco DesignShop OFM: the container, the preview and the object inventory.</summary>
/// <remarks>
/// The one public OFM (Melco's February 2003 newsletter design) carries no licence, so the tests
/// build containers with the layout it has; <see cref="TheMelcoNewsletterDesign"/> reads the real
/// file where <c>EMBROIDERY_CORPUS</c> points at a directory holding it.
/// </remarks>
[TestFixture]
public sealed class OfmTests {

  private static RawImage _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i) {
      pixels[i * 3] = (byte)(i % width * 40);
      pixels[i * 3 + 1] = (byte)(i / width * 50);
      pixels[i * 3 + 2] = (byte)(i % 3 * 100);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static byte[] _Archive(params string[] classes) {
    var bytes = new MemoryStream();
    bytes.Write([6, 0, 0, 0, 6, 0, 0, 0]);
    foreach (var name in classes) {
      bytes.Write([0xFF, 0xFF, 0x01, 0x00, (byte)name.Length, 0x00]);
      bytes.Write(Encoding.ASCII.GetBytes(name));
      bytes.Write(new byte[17]);
    }

    return bytes.ToArray();
  }

  /// <summary>A container laid out as the Melco sample is: object archive, icon, status and job streams.</summary>
  private static byte[] _Ofm(RawImage icon, bool withObjects = true, bool withIcon = true) {
    var writer = new CompoundFileWriter(Guid.Empty);
    if (withObjects)
      writer.AddStream(0, OfmFile.ObjectStreamName, _Archive("CPrjDefaults", "CPaletteColor", "CDesign", "CWalk", "CColumn", "CColorChange", "CManual"));
    if (withIcon)
      writer.AddStream(0, OfmFile.IconStreamName, [4, 0, 0, 0, .. BmpWriter.ToBytes(BmpFile.FromRawImage(icon))]);
    writer.AddStream(0, "Design Status", new byte[130]);
    writer.AddStream(0, "McJob", new byte[72]);
    return writer.Build();
  }

  [Test]
  [Category("Unit")]
  public void ThePreviewIsTheDesignIcon() {
    var icon = _Picture(74, 65);
    var file = OfmReader.FromBytes(_Ofm(icon));
    Assert.Multiple(() => {
      Assert.That((file.Icon.Width, file.Icon.Height), Is.EqualTo((74, 65)));
      Assert.That(OfmFile.ToRawImage(file).ToRgb24(), Is.EqualTo(icon.ToRgb24()));
      Assert.That(file.IconPrefix, Is.EqualTo(4u));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheObjectClassesAndStreamsAreListed() {
    var file = OfmReader.FromBytes(_Ofm(_Picture(5, 4)));
    Assert.Multiple(() => {
      Assert.That(file.ObjectClasses, Is.EqualTo(new[] { "CPrjDefaults", "CPaletteColor", "CDesign", "CWalk", "CColumn", "CColorChange", "CManual" }));
      Assert.That(file.StreamNames, Is.EquivalentTo(new[] { "/EdsIV Object", "/Design Icon", "/Design Status", "/McJob" }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithAFullDecode() {
    var bytes = _Ofm(_Picture(9, 7));
    var info = OfmFile.ReadImageInfo(bytes);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((9, 7)));
  }

  [Test]
  [Category("Unit")]
  public void ACompoundFileWithTheObjectStreamIsDetectedAsOfmAndOneWithoutIsNot() {
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(_Ofm(_Picture(5, 4))), Is.EqualTo(ImageFormat.Ofm));
      Assert.That(FormatRegistry.DetectFromBytes(_Ofm(_Picture(5, 4), withObjects: false)), Is.Not.EqualTo(ImageFormat.Ofm));
      Assert.That(FormatRegistry.Read(_Ofm(_Picture(5, 4)))!.ToRgb24(), Is.EqualTo(_Picture(5, 4).ToRgb24()));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnOfmWithoutAnIconIsRefusedByName() {
    var error = Assert.Throws<InvalidDataException>(() => OfmReader.FromBytes(_Ofm(_Picture(5, 4), withIcon: false)));
    Assert.That(error!.Message, Does.Contain("Design Icon"));
  }

  [Test]
  [Category("Unit")]
  public void TheFormatIsReadOnly()
    => Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Not.Contain(ImageFormat.Ofm));

  [TestCaseSource(typeof(EmbroideryTestSupport), nameof(EmbroideryTestSupport.Foreign))]
  [Category("Unit")]
  public void RefusalAudit_AnotherFormatUnderTheNameIsRefused(byte[] foreign) {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => OfmReader.FromBytes(foreign));
      Assert.That(FormatRegistry.DetectFromBytes(foreign), Is.Not.EqualTo(ImageFormat.Ofm));
      Assert.That(OfmFile.ReadImageInfo(foreign), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedContainerIsRefused() {
    var bytes = _Ofm(_Picture(30, 30));
    Assert.Throws<InvalidDataException>(() => OfmReader.FromBytes(bytes.AsSpan(0, bytes.Length / 2).ToArray()));
  }

  /// <summary>
  /// Melco's FEB03.ofm (https://web.archive.org/web/20030226145227id_/http://www.melco.com:80/Newsletter/Newsletter_Vol_IV/FEB03.ofm),
  /// read from the directory <c>EMBROIDERY_CORPUS</c> names. Its icon is a 74x65 RLE8 bitmap, whose
  /// pixels have to be the ones Pillow 13 decodes from the same bytes.
  /// </summary>
  [Test]
  [Explicit("Needs EMBROIDERY_CORPUS pointing at a directory holding FEB03.ofm.")]
  [Category("Integration")]
  public void TheMelcoNewsletterDesign() {
    var directory = Environment.GetEnvironmentVariable("EMBROIDERY_CORPUS");
    var path = string.IsNullOrEmpty(directory) ? null : Directory.EnumerateFiles(directory, "FEB03.ofm", SearchOption.AllDirectories).FirstOrDefault();
    if (path == null)
      Assert.Ignore("EMBROIDERY_CORPUS holds no FEB03.ofm.");

    var bytes = File.ReadAllBytes(path!);
    var file = OfmReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Ofm));
      Assert.That((file.Icon.Width, file.Icon.Height), Is.EqualTo((74, 65)));
      Assert.That(file.ObjectClasses, Is.EqualTo(new[] { "CPrjDefaults", "CPaletteColor", "CDesign", "CWalk", "CCmplxFill", "CColumn1", "CColorChange", "CManual" }));
      Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file.Icon.ToRgb24())), Is.EqualTo(_Feb03IconSha256));
    });
  }

  /// <summary>SHA-256 of the icon's RGB24 pixels, top row first, as Pillow decodes them.</summary>
  private const string _Feb03IconSha256 = "0E966A9E6B9B330E91DA8D94F05152B80E6000777293B62E229ABD0910C2D057";
}
