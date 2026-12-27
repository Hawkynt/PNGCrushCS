using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace FileFormat.Stos.Tests;

/// <summary>Original files: Picture Packer pictures from its distribution
/// (cd.textfiles.com/geminiatari/FILES/GRAPHICS/UTILITY/PIC_PACK/PICTURES) and STOS banks and screens from Suzy B's
/// collection (cd.textfiles.com/suzybatari2/stos). Not in the repository; point <c>STOS_SAMPLES</c> at a folder of them.</summary>
/// <remarks>Hashes are of every picture's RGBA in order, as Deark 1.7.3 renders them (<c>-opt stos:res1=m</c> for
/// <c>.pac</c>); StosDearkTests checks the same live.</remarks>
[TestFixture]
[Category("Oracle")]
public sealed class StosSampleTests {

  [TestCase("BAMBI.PP1", 1, "fd43f28cc20fcd75e2335953daf7b0a5f048885e28256bfa8b043ea07aca2149")]
  [TestCase("COMPSNTA.PP3", 1, "2d7f33542d258374a9888662f661c42d40398b8b2917f75926a57adbd5d659e4")]
  [TestCase("ESCHER.PP2", 1, "a76ed935ff2e6286a59dbcda0b0cf70b237c526905b52f502cefe1296c881ae3")]
  [TestCase("F15.PP1", 1, "51c3effa9b295cb862f77130dbc13d14afd778ddc6247039a58e1a7b236c3718")]
  [TestCase("GREETIN.PP3", 1, "c4d6320e4af466412dd8d2bc4f3398d8a72092404263d894407f0f0f32599c8f")]
  [TestCase("MIDDLE_E.PP2", 1, "a4fa932c74a118051cac9d17acad3bc147685c703daccc8f1ce3f64fa25d1e96")]
  [TestCase("OGRE.PP2", 1, "c7e32b16004fa682f22852048cd4e6bee6c9752795fb51860a7f16007f97bd90")]
  [TestCase("SMAUG.PP1", 1, "4cf4a0f8aa27c629fffe29688874dd2b429225faf7293f5751419b6453ed9121")]
  [TestCase("YOGI.PP1", 1, "7fd54dbf0429ea095e2444e03d478583a927a52ecc8b306ed4081f2f74d1c9ac")]
  [TestCase("stos_16_c1.mbk", 1, "d178ed82efc8abf4e60713d7bead8343bd9236da1dca124a8d4b9522eea87080")]
  [TestCase("stos_21_demopic1.pac", 1, "adbc451f9d2920682c3bf599c69a6b0eb655534da162023aec3d86136c311462")]
  [TestCase("stos_21_demopic2.pac", 1, "d078727fd0e547aba927f5f027e937e3b5df299a937dedabfafa277617427fbb")]
  [TestCase("stos_21_demopic3.pac", 1, "27b48e6611a7e54ec03325e27a69a916f426a08e63c6ad03ab144e4e4dec3617")]
  [TestCase("stos_21_demopic4.pac", 1, "61314378dd474ff842e4e798ac1d49b3ecdccc04083a20d2e9985406b73e2268")]
  [TestCase("stos_21_demsprt1.mbk", 18, "6cb957c03e87694f6db10c055d30185e41f1de0d885e4cd698703bc36f20f272")]
  [TestCase("stos_21_demsprt2.mbk", 37, "0c44109fe61dbd63eba909cf7d94a0b059e8956b18a0f96a81034cbdb1e52a4b")]
  [TestCase("stos_21_scrn1.pac", 1, "2a1d89a8e073da96ab21a65929036fc7fa610f0aef311e3c95ccc34dc6e952a1")]
  [TestCase("stos_2_menupic1.mbk", 1, "2340787b78c883c24ccd2e2053bd7776995125c83891db5d3a325417ec9d3df8")]
  public void OriginalFile_DecodesToDearksPicturesAndWritesBackUnchanged(string name, int pictures, string sha256) {
    var folder = Environment.GetEnvironmentVariable("STOS_SAMPLES");
    if (string.IsNullOrEmpty(folder) || !File.Exists(Path.Combine(folder, name)))
      Assert.Ignore("STOS_SAMPLES does not hold " + name + ".");

    var data = File.ReadAllBytes(Path.Combine(folder!, name));
    var extension = Path.GetExtension(name);
    var decoded = StosDearkTests.OurPictures(data, extension);
    var written = extension.ToLowerInvariant() switch {
      ".pp1" => StosPp1File.ToBytes(StosPp1File.FromSpan(data)),
      ".pp2" => StosPp2File.ToBytes(StosPp2File.FromSpan(data)),
      ".pp3" => StosPp3File.ToBytes(StosPp3File.FromSpan(data)),
      _ => StosBankFile.ToBytes(StosBankFile.FromSpan(data)),
    };
    Assert.Multiple(() => {
      Assert.That(decoded, Has.Count.EqualTo(pictures));
      Assert.That(Convert.ToHexString(SHA256.HashData(decoded.SelectMany(static p => p).ToArray())).ToLowerInvariant(), Is.EqualTo(sha256));
      Assert.That(written, Is.EqualTo(data));
    });
  }
}
