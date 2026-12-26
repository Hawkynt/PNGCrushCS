using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Flir;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Flir.Tests;

/// <summary>Real FLIR files against independent decodes.</summary>
/// <remarks>Set FLIR_SAMPLES to a folder holding the public samples: flirpy's <c>test/test_data</c> (test.seq,
/// frame_000000.fff, frame_000000_le.fff) and <c>src/flirpy/bin/t/images/FLIR.jpg</c> (ExifTool's test image, renamed exiftool_FLIR.jpg), Thermimage's
/// <c>inst/extdata</c> (IR_2412.jpg, SampleSEQ.seq, SampleCSQ.csq) and FlirImageExtractor's <c>examples</c> (ax8.jpg,
/// flir_example.jpg, zenmuse_xtr.jpg). Expected counts: ExifTool 13.70 extracted each frame's RawThermalImage
/// (<c>-b</c>, and <c>-ee3 -DocN:</c> for later SEQ frames); PNG data was decoded by imagecodecs and byte-swapped, raw
/// data taken as stored, JPEG-LS decoded by CharLS (imagecodecs). ExifTool reads only the first CSQ frame, so the other
/// seven are CharLS decodes of the streams at the offsets the record directories give. Hashes are SHA-256 of the
/// little-endian counts. Temperatures: flirpy's raw2temp equations with ExifTool's calibration values (<c>-n</c>) at
/// the centre pixel.</remarks>
[TestFixture]
[Category("Unit")]
public sealed class FlirSampleTests {

  private static readonly (string File, FlirRawEncoding Encoding, int Width, int Height, string[] Frames)[] _Samples = [
    ("ax8.jpg", FlirRawEncoding.Png, 80, 60, ["deb866526985bf7a7d0cb0b6124684bf71a2183b115cb931ccfc1464fa9ac18d"]),
    ("flir_example.jpg", FlirRawEncoding.Png, 240, 320, ["02375a5e6c6a6254a2d906f68cd670cbe1dc3ec416181955baa872b0aa7bd337"]),
    ("frame_000000.fff", FlirRawEncoding.Uncompressed, 640, 512, ["0868740d7414ce78e11a56877bd9ee37e17a633f5111396b17be87122bdfcba4"]),
    ("frame_000000_le.fff", FlirRawEncoding.Uncompressed, 320, 240, ["88916e0aea22bd4644faf55b0670c085852396bbc6050ac87355dd80ed6500ae"]),
    ("IR_2412.jpg", FlirRawEncoding.Uncompressed, 640, 480, ["b85f16186f688e38a816c4b94cea67b551e2c171a674ef23a19a434e7e725697"]),
    ("zenmuse_xtr.jpg", FlirRawEncoding.Uncompressed, 640, 512, ["8fb058dda2b8861a96edf665313895fa5bcdefb0aac5f45f523ab578ad65ff86"]),
    ("SampleSEQ.seq", FlirRawEncoding.Uncompressed, 640, 480, [
      "b502339ec51f6a70c5d02b1d1c4a44423b8ed086778bf7530ea6f5b7e60c45fe",
      "30e785736394c9969a04962ee394e7c6efc85cad758fae8b405395ba07139a60",
    ]),
    ("test.seq", FlirRawEncoding.Uncompressed, 640, 512, [
      "0868740d7414ce78e11a56877bd9ee37e17a633f5111396b17be87122bdfcba4",
      "1edfd76efc59761d7e1606438aa1ff2a2b86897645281e68b38e4ad3b6ee72b7",
      "f5b40556b9ffc4d2721a6e25579476470ecc3398cce00bd51c4172a8dbb72d54",
      "e8336cc2e2614ae7a35e9215578a5bf48f9648459a1adfabf781f213fc20093e",
      "bd57c7f4967b2cfe5ec96b6bf05606312664fb5204eb2e9dc145e7ffe76ba530",
      "8ffaba73c30eafe41a9557025720908f371e49735a1be26bf5dee62a597c977c",
      "246f0b3a6262f2ff3078721d63a88c8a2795cc0c7438f90f6aaa95d8dbd7c732",
    ]),
    ("SampleCSQ.csq", FlirRawEncoding.JpegLs, 1024, 768, [
      "7d1ad1fb69aa167baf981cff86f09b7b17ee4f9c33f2bd9241ef49ec807740b7",
      "5f2bc7af18396b6dfcde72e09d65d33202815c19697506662f6ebb4bfb193bee",
      "b3c96a4b004d7636d88cccac95d8fcaa087eb4a887e5e31203f07d2d856418af",
      "73c769ea68e9cdeb09ef6afdfa895f4abdd6de7d2efc5ab9d5c96a0f5b3b88aa",
      "2069febef09e3e10c6584e979bfbd29622d4327d1922f20b9c46fd4020d369c3",
      "506ff963ac345411f618898a0a1638755c9096db96e99767287982e8b75aef32",
      "ea46eb69e173ad7b07f8e13504daf7a02c6d3b94e4498993977bbb486eb44af7",
      "57656b56ce32cbd892cf3871b6dc934846a846363212694919fe6079d5e746e2",
    ]),
  ];

  private static readonly (string File, int X, int Y, int Count, double Kelvin, double Compensated)[] _Temperatures = [
    ("ax8.jpg", 40, 30, 16868, 298.258742, 298.565692),
    ("flir_example.jpg", 120, 160, 13319, 303.068582, 303.650334),
    ("frame_000000.fff", 320, 256, 2710, 285.883427, 284.985235),
    ("frame_000000_le.fff", 160, 120, 18045, 296.768953, 296.853461),
    ("IR_2412.jpg", 320, 240, 18426, 298.475355, 298.794345),
    ("SampleCSQ.csq", 512, 384, 15697, 303.805478, 304.426239),
    ("SampleSEQ.seq", 320, 240, 17853, 295.378073, 295.513812),
    ("zenmuse_xtr.jpg", 320, 256, 3355, 298.219394, 298.953683),
  ];

  private static string _Folder() {
    var folder = Environment.GetEnvironmentVariable("FLIR_SAMPLES");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Ignore("Set FLIR_SAMPLES to the folder of public FLIR samples.");
    return folder!;
  }

  private static string _Hash(ushort[] counts) {
    var bytes = new byte[counts.Length * 2];
    for (var i = 0; i < counts.Length; ++i)
      BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), counts[i]);
    return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
  }

  [Test]
  public void EverySampleFrame_MatchesTheIndependentDecode() {
    var folder = _Folder();
    Assert.Multiple(() => {
      foreach (var (name, encoding, width, height, frames) in _Samples) {
        var path = Path.Combine(folder, name);
        var file = FlirReader.FromFile(new FileInfo(path));
        Assert.That(file.Frames.Select(f => _Hash(f.Counts)), Is.EqualTo(frames), name);
        Assert.That(file.Frames.All(f => f.Width == width && f.Height == height && f.Encoding == encoding), name);
        Assert.That(file.Frames.All(f => f.CameraInfo is { HasCalibration: true }), name);
      }
    });
  }

  [Test]
  public void EverySample_IsDetectedAsFlirAndItsInfoAgreesWithTheDecode() {
    var folder = _Folder();
    Assert.Multiple(() => {
      foreach (var (name, _, width, height, frames) in _Samples) {
        var path = Path.Combine(folder, name);
        var bytes = File.ReadAllBytes(path);
        // A radiometric JPEG stays the photo for the registry; FlirReader reads its thermal frame.
        var expected = FlirReader.IsRadiometricJpeg(bytes) ? ImageFormat.Jpeg : ImageFormat.Flir;
        Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(expected), name);
        Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(expected), name);
        var info = FlirFile.ReadImageInfo(bytes);
        Assert.That((info?.Width, info?.Height, info?.FrameCount), Is.EqualTo(((int?)width, (int?)height, (int?)frames.Length)), name);
        var picture = FlirFile.ToRawImage(FlirReader.FromBytes(bytes));
        Assert.That((picture.Width, picture.Height), Is.EqualTo((width, height)), name);
      }
    });
  }

  [Test]
  public void CentreTemperatures_AgreeWithFlirpysEquationsWithinAHundredthKelvin() {
    var folder = _Folder();
    Assert.Multiple(() => {
      foreach (var (name, x, y, count, kelvin, compensated) in _Temperatures) {
        var frame = FlirReader.FromFile(new FileInfo(Path.Combine(folder, name))).Frames[0];
        Assert.That(frame[x, y], Is.EqualTo(count), name);
        Assert.That(frame.KelvinAt(x, y), Is.EqualTo(kelvin).Within(0.01), name);
        Assert.That(frame.CompensatedKelvinAt(x, y), Is.EqualTo(compensated).Within(0.01), name);
      }
    });
  }

  [Test]
  public void ExifToolsStrippedTestImage_IsRefusedBecauseItsPngIsNotTheRecordedSize() {
    // ExifTool's own t/images/FLIR.jpg keeps the record header (120×120) but replaces the PNG with an 8×8 placeholder.
    var path = Path.Combine(_Folder(), "exiftool_FLIR.jpg");
    var error = Assert.Throws<InvalidDataException>(() => FlirReader.FromFile(new FileInfo(path)));
    Assert.That(error!.Message, Does.Contain("8×8").And.Contain("120×120"));
  }

  [Test]
  public void RadiometricJpeg_OffersThePhotoAfterTheThermalFrame() {
    var folder = _Folder();
    var file = FlirReader.FromFile(new FileInfo(Path.Combine(folder, "flir_example.jpg")));
    Assert.Multiple(() => {
      // Thermal counts, the JPEG photo itself, then the visual picture embedded in the frame.
      Assert.That(FlirFile.ImageCount(file), Is.EqualTo(3));
      Assert.That(FlirFile.ToRawImage(file, 0).Format, Is.EqualTo(FileFormat.Core.PixelFormat.Gray16));
      Assert.That(FlirFile.ToRawImage(file, 1).Width, Is.GreaterThan(0));
      Assert.That(FlirFile.ToRawImage(file, 2).Width, Is.GreaterThan(0));
      Assert.That(file.Frames[0].Records.Select(r => r.Type), Does.Contain(FlirRecord.PaletteInfo));
    });
  }
}
