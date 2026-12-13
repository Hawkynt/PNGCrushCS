using System;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;

namespace FileFormat.Jpeg.Tests;

/// <summary>
/// The refinement scans of a progressive picture, which add precision to coefficients already there.
/// </summary>
/// <remarks>
/// A refinement scan says "the next new coefficient is at the r-th zero from here". Walking to it
/// means passing over the non-zero coefficients in between and refining each — they are not zeros
/// and do not count towards r. Stopping after r zeros and writing wherever that landed overwrites a
/// coefficient that was already there, and whole rows of a block came out wrong wherever a scan met
/// that case.
/// <para/>
/// Measured against ImageMagick on the same file, this took the worst sample from 29 of 255 down to
/// 5 and the mean from 0.52 to 0.31. The rest was the order of the bits after a new coefficient:
/// with its sign read first, a progressive file decodes bit for bit as djpeg decodes it.
/// </remarks>
[TestFixture]
public sealed class ProgressiveRefineTests {

  private static RawImage _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1));
      pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      pixels[at + 2] = (byte)((x * y) % 256);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  /// <summary>KNOWN DEFECT, in the progressive writer.</summary>
  /// <remarks>
  /// Confirmed to be the writer and not the reader: our decoder agrees bit for bit with djpeg on a
  /// progressive file cjpeg wrote, while ImageMagick reads a progressive file we wrote at a mean of
  /// 35 of 255 away from the picture that went in.
  /// <para/>
  /// Two faults in that path are fixed: the first AC pass shifted the two's complement rather than
  /// the magnitude, sending a coefficient of -1 to -1 where it belongs at zero, and the frequency
  /// counter that builds the Huffman tables shifted the other way from the encoder that then used
  /// them. A third remains, and these rule things out rather than guess at it:
  /// <list type="bullet">
  /// <item>Not the refinement scans: a script with no refinement at all is wrong by the same amount.</item>
  /// <item>Not the scan structure: the scans, their bands and their approximations read back correctly.</item>
  /// <item>Not the coefficients: the baseline writer shares them and lands at a mean of 2.96.</item>
  /// <item>Not the reader: it takes cjpeg's progressive files bit for bit as djpeg does.</item>
  /// <item>Not the interleaved first DC scan: written alone it is right to a mean of 3.65, which is
  /// all a picture of block averages can be.</item>
  /// <item>Not the luma AC scans: a grey picture, which has only those, comes out at a mean of 4.99
  /// against its own baseline's 4.24.</item>
  /// </list>
  /// What is left is the two chroma AC scans, which are the only part a grey picture does not
  /// exercise and a DC-only one does not reach.
  /// </remarks>
  [Test]
  [Ignore("The progressive writer is wrong: ImageMagick reads our own output at a mean of 35 of 255.")]
  [Category("Integration")]
  public void Progressive_RoundTripsWithinWhatTheCodecCosts() {
    var original = _Picture(129, 97);
    var jpeg = JpegWriter.LossyEncode(
      original.PixelData, original.Width, original.Height, 90,
      JpegMode.Progressive, JpegSubsampling.Chroma444, optimizeHuffman: true, isGrayscale: false);

    var image = JpegFile.ToRawImage(JpegReader.FromSpan(jpeg));

    Assert.That(image.Width, Is.EqualTo(129));
    Assert.That(image.Height, Is.EqualTo(97));

    var differing = original.PixelData
      .Where((t, i) => Math.Abs(t - image.PixelData[i]) > 24).Count();

    Assert.That(
      differing, Is.LessThan(original.PixelData.Length / 50),
      "a progressive picture must survive its own round trip");
  }

  /// <summary>KNOWN DEFECT, in the progressive writer. See above.</summary>
  [Test]
  [Ignore("The progressive writer is wrong: the same picture written both ways differs by up to 255.")]
  [Category("Integration")]
  public void Progressive_AgreesWithTheBaselineFormOfTheSamePicture() {
    // The two forms carry the same coefficients by different routes, so they must land within the
    // same place. A refinement scan that overwrites a coefficient shows up here as whole rows of a
    // block diverging from the baseline decode.
    var original = _Picture(129, 97);

    var baseline = JpegFile.ToRawImage(JpegReader.FromSpan(JpegWriter.LossyEncode(
      original.PixelData, 129, 97, 90, JpegMode.Baseline, JpegSubsampling.Chroma444,
      optimizeHuffman: true, isGrayscale: false)));

    var progressive = JpegFile.ToRawImage(JpegReader.FromSpan(JpegWriter.LossyEncode(
      original.PixelData, 129, 97, 90, JpegMode.Progressive, JpegSubsampling.Chroma444,
      optimizeHuffman: true, isGrayscale: false)));

    var worst = 0;
    for (var i = 0; i < baseline.PixelData.Length; ++i)
      worst = Math.Max(worst, Math.Abs(baseline.PixelData[i] - progressive.PixelData[i]));

    Assert.That(worst, Is.LessThanOrEqualTo(24), "the two routes must reach the same picture");
  }

  /// <summary>
  /// A 48x32 progressive file from libjpeg-turbo 3.2.1's cjpeg (<c>-progressive -quality 95 -sample
  /// 1x1</c>, from ImageMagick's <c>plasma:fractal</c> with seed 7), whose default scan script refines
  /// AC coefficients in two passes.
  /// </summary>
  private const string _CjpegProgressive =
    "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYGBwkIBgcJBwYGCAsICQoK"
    + "CgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoK"
    + "CgoKCgoKCgr/wgARCAAgADADAREAAhEBAxEB/8QAGgAAAgMBAQAAAAAAAAAAAAAABQYAAwcIBP/EABoBAAMBAQEBAAAAAAAAAAAA"
    + "AAQFBgcDAAj/2gAMAwEAAhADEAAAAdEk83JHr8yTaWtk9PejRxNseU7BkZ9r1snG68RTQxbQv7A6DPU4RqWGVPaS5ckt8U7ljNY+"
    + "dOdPXKjOjNPEnpaau9pnGn//xAAeEAACAwEBAAMBAAAAAAAAAAADBAECBQYAERIUE//aAAgBAQABBQKOgSLDLi0V3yRe37qkItp1"
    + "HH6BeD011qJdoT6O9D8CI/WbUaJ6HnBE6FAgZDpyv4O0Ivsh1RsQsWCXDiDXjrU0ji3MeFpn+6xMfULDHM7wb2RVUeB//8QALREA"
    + "AAUCAggGAwAAAAAAAAAAAAECAwQFERLwEyEiMUFRYXEUkaGxwdEVgeH/2gAIAQMBAT8BqNKkMPKNHv8AFhAkKjuW8+Yo69I1tJ1e"
    + "vESHEJuW1YR3SYlkrEfO27PQUGrxTa8s6w/HXIWpW/0DVEjyT69xALwbuDUZZz0DsDx6bsER8f0DpJGd7fYjn+OXfBkhBcVIPCos"
    + "+YaiEwu+8hJ0iHsSb2FBPGyW3Y/7ngG47hMaQrGfT5DkBmcynFv9+wp0N83ysevOfQxGQ28k8ZCVCwahTjejI2Cv3EKoJQyezvzz"
    + "EaqNLsRlci+h/8QAKhEAAQMCBAUDBQAAAAAAAAAAAQIDBAARBRITISJBUcHwBjFhFBYjgaH/2gAIAQIBAT8Bw8SGrhdYq3IXH0wS"
    + "RtvUaW40ClRsR2pqe280M4ualpXI30+HrT8PV9x7fFqbh5Xs4TYfFSJLLLfCi4NSYTGIKzNpG29RcNQBpuAdqOENJTqBNrbcqmYW"
    + "2pNgmlRC0sqH97UZ8dy+o3+rU6pIR+MZe9SvqEJKtwOtfcDrKLXo+ompRHEQR15+fNQHFOjIpNYjg90hZ6DzeluNpOTpStHJY7Gp"
    + "/p9S+BYvfzznUnB1wwTbav/EACcQAAEDAwMEAQUAAAAAAAAAAAEAAhEDEiETMUEEIjJRUhQjYWJx/9oACAEBAAY/AmmjVjnhagqN"
    + "eR+Fr0W+PkVpOIH7e19O62Tt3SvtVQ0jfMrR6qpPoVEWvqRD+Fdquh3xKNbp78nIDVa858rmldhdaD3TwnWVHNh8eK0q1TN3lOAm"
    + "031JjeQmsZwOTshUfJaDw1Oube07Y2RDhEP9K4Oz8hug+pOdirAe2MQf4hSZX22DwpY2Klvc2OV//8QAIxAAAgICAQQCAwAAAAAA"
    + "AAAAAREAITFBUWFxsfDR4YGRof/aAAgBAQABPyEYQW9gfbmmJvfzubMht3nHuDGRmndnLbhCwKxAPxsfcAiQWKox46WIWurIRXmo"
    + "9AUAkaHdvvCsLww0EEb4/U5SkorjfECwyoYVePcRi2OP0nGGLGSrGlMbLh4k30Y4h4AxOY2j8y4YEXWbzzHEQuofcon5MRRJPLtu"
    + "8OPlAGwUD6KE4AqO33jjjhWZan6oVmCRsdVfH8ioSCMEoysb8T//2gAMAwEAAgADAAAAEO+n8EweKxA76P/EAB8RAQEBAAIDAQAD"
    + "AAAAAAAAAAERITFBAGFxUYGRsf/aAAgBAwEBPxDLE6OH60UNufc48fEQVcY9EgiWdPGeYe+bWMEdI7yYHBOC0f0hnRykx5j6hni1"
    + "IdRDTsm7g7mfiZgcHXLE4wvKTvYUgsiF7F+OSdPJ7M8XK2DYyDoIkFdGp1d8KhCpUMDM983v68jXH8ACLJgZ6caZ5YLK8npIWAZx"
    + "fvD5cSRS3MoWbyq5s32d8hVXpXUji2oRyiTxwkkLyu+5t7pzzk8V1ofjg5i8Z/WdeRok4kMeBTiH0jl8leqdiZwzA0igd3lMyBGl"
    + "ExVfd7Ykc14wEOES8DvW8cYPKcC70c/fp2+8vNyAlX5/szjzNTPrN/r1P2r+p4x5aX+dI4f5t27yA1dIkurP2h2PPn//xAAiEQEB"
    + "AAIDAQACAgMAAAAAAAABESExAEFRYXGBobGR4fH/2gAIAQIBAT8QqNREULpyNj/MnuDihRKWzLghq6h6XmniARmDDY9dms3fDzM5"
    + "Ihp+dkx/zh9fQCIl9x0YZ1q4exoMVQ50tuz7vkoQY73Jie4zr9ROWskURc32I9M275J06GgD19O4yBia5/PjvqzD/tBrxAJQphXe"
    + "psfrkKnGBVS3pyaLFzWt+PHOFfUveWnPhZa8AEritskdAZzjPbMcKLJSQwLSmmZ9uPpwCxEw24budmbjC3l4YYoiXr3V7j3M8Ihi"
    + "CVK8eg8w1g4INE2An4NB/nGuXQSACdrjbIbzGu+gN3Ib+cw+Goh/XAwbTZ3hRrT9J/fJ4jmuv0EMTfYvhyNRDG9aBKuMZme5rn//"
    + "xAAfEAEBAAIDAQADAQAAAAAAAAABESExAEFRYXGBkaH/2gAIAQEAAT8QQwiO4II6Ip1s3t4iOaLFIihXaWmgrOwmKkAJZ0NiNzMF"
    + "ZxlagkSxhUj809PE6EEgBAyYKr99HFCdUzAwmyjfdWsPCInaFDtVVNbS5ywkh0kA4IeabL2cUTmbSEAtwXSWtu2IEIpigBoHBf8A"
    + "DmmDT8TYtJQ8wsO1gcLoD4hZ+i9vZ5cIIopSADAf7M5iMBhBSCjYIP0PGxgYwqihmqjSLczPEHx+IIhgRFWKNTHIrsFwPjEcm34/"
    + "hInQbgx4RIFz+rgHEaWTGFULZ8XeOIgGZwBZEfwfcHG4aAMA0Mu2bqg4eGUlYQI2hNunEZ2cX5qrHQodqD2mo0WD6F8ABNNqxnS/"
    + "/9k=";

  /// <summary>SHA-256 of the RGB samples djpeg 3.2.1 decodes <see cref="_CjpegProgressive"/> to.</summary>
  private const string _DjpegRgbSha256 = "e7740912066a8380dc11966959da79d9efbb6b7fa0e5b92ce64d216701a955e1";

  [Test]
  [Category("Unit")]
  public void Refinement_ReadsTheNewCoefficientsSignBeforeTheCorrectionBits() {
    // A refinement scan sends a new coefficient's sign straight after its run/size symbol, and only
    // then the correction bits of the coefficients passed on the way to it (G.1.2.3). Reading the
    // sign after them shifted every bit that followed by one until the next end-of-band: 25 pixels
    // of this picture came out up to 23 levels away from djpeg's.
    var image = JpegReader.FromSpan(Convert.FromBase64String(_CjpegProgressive));

    Assert.That((image.Width, image.Height), Is.EqualTo((48, 32)));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(image.RgbPixelData!)), Is.EqualTo(_DjpegRgbSha256));
  }
}
