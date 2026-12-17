using System;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class PentaxPefViewerTests {

  [TestCase(".pef")]
  [TestCase(".ptx")]
  public void PentaxSensor_ListsAndConvertsTheDevelopedImage(string extension) {
    // Little-endian TIFF, compression 65535, no MakerNote; 3x4 legacy Huffman CFA.
    var data = Convert.FromHexString(
      "49492A00080000000A000001" +
      "040001000000030000000101" +
      "040001000000040000000201" +
      "0300010000000C0000000301" +
      "030001000000FFFF00000601" +
      "030001000000238000000F01" +
      "020007000000860000001101" +
      "0400010000008D0000001501" +
      "030001000000010000001601" +
      "040001000000040000001701" +
      "040001000000080000000000" +
      "000050454E544158006AD20D" +
      "DAC323BBA1");
    using var scratch = new ScratchFolder("pentax-pef");
    var source = scratch.Sub("in");
    var file = new FileInfo(Path.Combine(source.FullName, "sensor" + extension));
    File.WriteAllBytes(file.FullName, data);

    var folder = new FolderModel();
    folder.Open(source);
    Assert.That(folder.Files.Select(f => f.Name), Is.EqualTo(new[] { file.Name }));
    var expected = FormatRegistry.Read(file);
    Assert.That(expected, Is.Not.Null);
    Assert.That((expected!.Width, expected.Height), Is.EqualTo((3, 4)));

    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Tiff, ImageFormat.Jpeg }) {
      var destination = scratch.Sub(format.ToString());
      var results = ConversionService.ConvertBatch([file], FormatRegistry.GetEntry(format)!, destination, overwrite: true);
      Assert.That(results.Where(r => !r.Succeeded).Select(r => r.Message), Is.Empty);
      var decoded = FormatRegistry.Read(destination.GetFiles().Single());
      Assert.That(decoded, Is.Not.Null);
      Assert.That((decoded!.Width, decoded.Height), Is.EqualTo((3, 4)));
      if (format != ImageFormat.Jpeg)
        Assert.That(decoded.ToRgb24(), Is.EqualTo(expected.ToRgb24()));
    }
  }
}
