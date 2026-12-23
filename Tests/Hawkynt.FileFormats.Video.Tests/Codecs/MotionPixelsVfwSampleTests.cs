using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>Independent stored-row RGB555 checksums from the NihAV Motion Pixels test corpus.</summary>
/// <remarks>
/// Numeric expected vectors from https://github.com/chiririll/nihav/blob/main/nihav-misc/src/codecs/motionpixels.rs
/// (blob 6e536b3f0732f377d938d3b220079ff095407096). No AGPL implementation is incorporated.
/// NihAV hashes each stored RGB555 word most significant byte first, without row padding (alignment zero).
/// Set MOTION_PIXELS_VFW_SAMPLES to the directory holding the named original AVI files.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class MotionPixelsVfwSampleTests {
  private static IEnumerable<TestCaseData> _Samples() {
    yield return new TestCaseData("L1GS5.AVI", new string[] {
      "D6B64E26D7399D9C96CA5A739B3C28FB",
      "4D61C3E7313501F724ED1D806FAF672D",
      "24A8E315EBB56CE8F350F6BCA2BE3036",
      "B4D1D6F86B5C9C747A07220F749F1437",
      "327D2952104D2D54789160632326213B",
      "55543E5ABDA13A9FB3A9A8332E9B318C",
      "047F12A4B6F2E202588C0B338735239B",
      "80A4CA20C0441B80F22DB23327B74C44",
      "84EDF99A480AC8C9DF9FFB14363DD1ED",
      "C0EFF458829D0B9DF4D7E4F9784267AF",
      "FA71489EC60BA52C73846CDE4D2E19E5",
    }).SetName("MotionPixels_L1GS5.AVI_MatchesNihav");

    yield return new TestCaseData("L3AS5.AVI", new string[] {
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "3FB39DB098D44BCB5B23501553E8CFDB",
      "438DC55F323358E085BC40AA624C2132",
      "318303637E73A05EAA4B6E1F7A267520",
      "6A12830D25F4C331CFF6668CBBBABCE8",
    }).SetName("MotionPixels_L3AS5.AVI_MatchesNihav");

    yield return new TestCaseData("BKGFILE2.AVI", new string[] {
      "D87C4DEAB4C0CF8F9D04DC3C3D528729",
      "C6F44AC653971EDB235B4B8E3882987B",
      "06AE8A01D80DA962C7987C264AF64CEC",
    }).SetName("MotionPixels_BKGFILE2.AVI_MatchesNihav");

    yield return new TestCaseData("SHOT09.AVI", new string[] {
      "056F36EC40850329D752807D8D3F2C27",
      "780453DB50EBA6EEC78ECF9A279E4327",
      "975C5E7A907BC160FEB80922630CC8C3",
      "EE70FA6BC0187089878840AB2EA9ADBA",
      "12458ECA9CDD2E4C9D2206A72AC6713B",
      "2FD8EC5F54214A7650E258A2647FACF9",
      "F0FEF489B23EDDC4FBF55D3617B41E74",
      "5D8C94C0CDCC76D57E3A78C29C21F145",
      "7ECE4D2FEE0675FCA23604E2A309AE69",
      "F186402B144C79E1856D1E34008D472B",
      "1C193E86DEDD63394F6F0A93B13FC38F",
    }).SetName("MotionPixels_SHOT09.AVI_MatchesNihav");

    yield return new TestCaseData("MVITEST.AVI", new string[] {
      "06AE8A01D80DA962C7987C264AF64CEC",
      "2979284CF509334380062C553608E56E",
      "FDF182729C06D1BABA61FD6EF2E266E4",
      "CCD0127C22F41D96EB67E1BEB76B731B",
      "63C4BF7D06687BD7A70789AF40909D57",
      "BF3A9CE5ED9931D5003831AA69A317A7",
      "EFDA6EAABE6468EB3A53B1C8FBD530E7",
      "3E8FBC7B8CC8F8A3F711F02BD7DB134E",
      "ADFCF40F00D44D7EE90D9E8B77D74A90",
      "C11BBC22D5188139CE36240979624ACC",
      "B1E1E0CEA133684F84C554370D32B987",
    }).SetName("MotionPixels_MVITEST.AVI_MatchesNihav");

    yield return new TestCaseData("L2KPU.AVI", new string[] {
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "C8BFB97B3F80CA2B878EA6007111C1BE",
      "2ECCC798C4CEC8802F0919C4F26FD8B2",
      "79D01F018F22ABEBC5192DA658FD4E5D",
      "627F11E001767FB0E98908BB8F5487C2",
      "9FE2EF773AFC3352D7AC6E34E726705C",
      "AEFF0B5D1946D649D1CB8C084FC27B5A",
      "C945BE0C14A2A3DF9FCB2AAB5CCA962A",
    }).SetName("MotionPixels_L2KPU.AVI_MatchesNihav");

    yield return new TestCaseData("sirius.avi", new string[] {
      "06AE8A01D80DA962C7987C264AF64CEC",
      "E1A92B86821C055CFA5A60C7EF815230",
      "47452C0D4CC28125704B2052067ADAC6",
      "9B3ADACC3BAE3514D3291C4DFB85CB73",
      "04CF704A28AD007CA5EAED56AFDB5268",
      "A63743745367418F5F395F72C6A92C04",
      "0936BC8836DF7C7CD557FDB1EC938C89",
      "8772AEA4C3D408FF0C18921B13EEF346",
      "57433387EC9344110918F3101009BDF1",
      "E74ECE438B7C3515164CA241EBF8BB74",
      "EDF08649D98E4ACEA2D0286A68E43268",
    }).SetName("MotionPixels_sirius.avi_MatchesNihav");

    yield return new TestCaseData("SEVEN1.AVI", new string[] {
      "A02D931FEAB83F4F329E4D3CEF994028",
      "7D1A57525B0B5A30E4FDBE93C37F842E",
      "CE0947D47A53C495E9215FF87D475BB4",
      "97E3590F88E9EF4E758E67D21EBD6FB6",
      "F394ACBC2A6849A73FDC4D47F51D251B",
      "9E07A0A0D5D55691EC841F6B9AEEE3F5",
      "9E07A0A0D5D55691EC841F6B9AEEE3F5",
    }).SetName("MotionPixels_SEVEN1.AVI_MatchesNihav");
  }

  [TestCaseSource(nameof(_Samples))]
  [Explicit("Requires the original AVI sample corpus named in the NihAV test vectors.")]
  public void PublishedRgb555ChecksumsMatch(string name, string[] checksums) {
    var root = Environment.GetEnvironmentVariable("MOTION_PIXELS_VFW_SAMPLES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set MOTION_PIXELS_VFW_SAMPLES to the AVI sample directory.");
    var path = Path.Combine(root!, name);
    Assert.That(File.Exists(path), Is.True, path);
    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).First(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(MotionPixelsVideoDecoder.Accepts(stream), Is.True);
    var compression = BinaryPrimitives.ReadUInt32LittleEndian(stream.CodecPrivateData.Span[16..]);
    var bottomUp = (compression & 0x2000) == 0;
    var decoder = MotionPixelsVideoDecoder.Create(stream);
    var packed = new byte[checked(stream.Width * stream.Height * 2)];
    var frameIndex = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      if (!decoder.TryDecode(packet, out var picture))
        continue;
      var rgb = picture.ToRgb24();
      for (var y = 0; y < stream.Height; ++y) {
        var row = bottomUp ? stream.Height - 1 - y : y;
        for (var x = 0; x < stream.Width; ++x) {
          var source = (row * stream.Width + x) * 3;
          var word = (ushort)(((rgb[source] >> 3) << 10) | ((rgb[source + 1] >> 3) << 5) | (rgb[source + 2] >> 3));
          BinaryPrimitives.WriteUInt16BigEndian(packed.AsSpan((y * stream.Width + x) * 2), word);
        }
      }
      Assert.That(Convert.ToHexString(MD5.HashData(packed)), Is.EqualTo(checksums[frameIndex]), $"{name}, frame {frameIndex}");
      if (++frameIndex == checksums.Length)
        break;
    }
    Assert.That(frameIndex, Is.EqualTo(checksums.Length), $"{name}: number of published frames");
  }

  /// <summary>
  /// The AVI films on samples.ffmpeg.org that NihAV publishes no checksums for: every picture has to
  /// decode, which catches a refused dialect or a desynchronised bit reader, but proves no sample.
  /// </summary>
  [TestCase("intro.avi")]
  [TestCase("real-3.avi")]
  [Explicit("Requires intro.avi (game-formats/mvi1-avi) and real-3.avi (V-codecs/MVI2) from samples.ffmpeg.org.")]
  public void EveryPictureOfTheUnreferencedFilmsDecodes(string name) {
    var root = Environment.GetEnvironmentVariable("MOTION_PIXELS_VFW_SAMPLES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set MOTION_PIXELS_VFW_SAMPLES to the AVI sample directory.");
    var path = Path.Combine(root!, name);
    Assert.That(File.Exists(path), Is.True, path);
    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).First(static s => s.Kind == MediaStreamKind.Video);
    var decoder = MotionPixelsVideoDecoder.Create(stream);
    var packets = 0;
    var pictures = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      ++packets;
      if (decoder.TryDecode(packet, out _))
        ++pictures;
    }
    TestContext.Out.WriteLine($"{name}: {stream.Codec} {stream.Width}x{stream.Height}, {pictures} pictures from {packets} packets");
    Assert.That(pictures, Is.Positive);
  }
}
