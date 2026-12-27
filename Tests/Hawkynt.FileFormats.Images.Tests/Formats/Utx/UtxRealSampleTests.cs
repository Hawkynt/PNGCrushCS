using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace FileFormat.Utx.Tests;

/// <summary>Real packages, decoded and compared to captured hashes.</summary>
/// <remarks>
/// The packages are commercial game data or community maps and are not committed. Set UTX_SAMPLES to a
/// folder holding them (searched recursively): the Unreal Tournament (1999) build 221 textures, the
/// community maps DM-Giga Studio and DM-NMC from archive.org, UT2004's TeamSymbols_UT2003.utx and a
/// Killing Floor package. Every hash was captured from this reader after UE Viewer (umodel, built from
/// commit a0bfb468) exported the same textures: the colour channels of all 3946 P8 textures of those
/// packages were identical; DXT textures agree within 1 (decoder rounding). UE Viewer keeps the stored
/// palette alpha of UE1 textures, which UE1 ignores, so alpha is not part of that comparison.
/// </remarks>
[TestFixture]
public sealed class UtxRealSampleTests {

  [TestCase("Ancient.utx", 61, 0, "A_bs2", 128, 128, "7C6931D6708475F2EC0AE2EE9C8745865533D2E1648BA89D55C9D11506434C40")]
  [TestCase("Crypt.utx", 61, 0, "C_chnm2", 64, 256, "8BF380D258C460446209A10D0B203EAEC729D477B1089693C398D61D8CD594E4")]
  [TestCase("Crypt2.utx", 61, 111, "C_ChainM", 64, 256, "346E46BC75B6FFB08CD1717FCD3E6BC3055A7576A81401AD8FEFC8DD52070B6C")]
  [TestCase("Belt_fx.utx", 63, 0, "newred", 256, 256, "9A3B402F318602550FEFCFF65D98A2153B489ABE45F4C2E6C89F1E687544BEA6")]
  [TestCase("FCommandoSkins.utx", 64, 0, "goth1T_3", 256, 256, "D72E9DB085BA0D14AA3890DC7A2F9CF73BBF777B6486E01EF50F0E9D05F8B3C2")]
  [TestCase("SoldierSkins.utx", 65, 0, "sldr3", 256, 256, "36B214BFC5A4EF48589B0CD4820265826F915B0176ACA5718C528BAEE6481097")]
  [TestCase("ue1_dm-giga-studio_GIGA.utx", 68, 0, "unrealuta", 256, 256, "0135CCE5D7A135ACA2E6850FD438681CD289FA1B9247A81197F7DE7766B3E0F0")]
  [TestCase("ue1_dm-nmc_a3text.utx", 69, 0, "concreteflalt", 256, 256, "2DEFC3FB76D60DA5C0E0A95E18C10A1D94D8E32740FAA0C11F1656F54EBC8E6E")]
  [TestCase("TeamSymbols_UT2003.utx", 126, 0, "sym01", 256, 256, "146EED23AE1188AF12F79EEB8F08AD5BD4139419571A3AF845AE60DE5AECFA64")]
  [TestCase("FosterWhite.utx", 128, 0, "FosterWhite_hand", 1024, 1024, "326BE7C0028E4F7F52BD30868B9757C900DA62984929C306E00DA6BAF6EB26DF")]
  [Category("Unit")]
  public void RealPackages_DecodeToCapturedHashes(string name, int version, int index, string texture, int width, int height, string sha256) {
    var folder = Environment.GetEnvironmentVariable("UTX_SAMPLES");
    var path = folder == null || !Directory.Exists(folder) ? null : Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault();
    if (path == null)
      Assert.Ignore("UTX_SAMPLES does not point at a folder holding " + name + ".");

    var file = UtxReader.FromFile(new FileInfo(path));
    var image = UtxFile.ToRawImage(file, index);
    Assert.Multiple(() => {
      Assert.That(file.FileVersion, Is.EqualTo(version));
      Assert.That(file.Textures[index].Name, Is.EqualTo(texture));
      Assert.That((image.Width, image.Height), Is.EqualTo((width, height)));
      Assert.That(Convert.ToHexString(SHA256.HashData(image.PixelData)), Is.EqualTo(sha256));
    });
  }

  /// <summary>
  /// UT GOTY CD2's S3TC texture packages (Textures/ArenaTex.utx and Egypt.utx of
  /// archive.org item ut-goty, UT_GOTY_CD2.iso), saved as S3TC_ArenaTex.utx and S3TC_Egypt.utx in
  /// UTX_SAMPLES: every texture carries a P8 base chain and a DXT1 (CompFormat 3) chain of the same
  /// sizes, and each object's data ends exactly after the second chain. UE Viewer skips the
  /// compressed chain, so no tool decodes it for comparison; both chains are encodings of the same
  /// artwork, so the DXT1 picture must stay close to the palettised one.
  /// </summary>
  [TestCase("S3TC_ArenaTex.utx")]
  [TestCase("S3TC_Egypt.utx")]
  [Category("Unit")]
  public void RealS3tcPackages_CompressedMipsMatchTheBaseArtwork(string name) {
    var folder = Environment.GetEnvironmentVariable("UTX_SAMPLES");
    var path = folder == null || !Directory.Exists(folder) ? null : Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault();
    if (path == null)
      Assert.Ignore("UTX_SAMPLES does not point at a folder holding " + name + ".");

    var file = UtxReader.FromFile(new FileInfo(path));
    var compressed = file.Textures.Select((t, i) => (Texture: t, Index: i)).Where(x => x.Texture.HasComp).ToArray();
    Assert.That(compressed, Is.Not.Empty);
    var worst = double.PositiveInfinity;
    foreach (var (texture, index) in compressed) {
      Assert.That(texture.CompFormat, Is.EqualTo(3), texture.Name);
      Assert.That(texture.CompMips.Select(m => (m.Width, m.Height)), Is.EqualTo(texture.Mips.Select(m => (m.Width, m.Height))), texture.Name);
      var base8 = UtxFile.ToRawImage(file, index).PixelData;
      var dxt = UtxFile.DecodeCompressed(file, index).PixelData;
      double sum = 0;
      long count = 0;
      for (var i = 0; i < base8.Length; i += 4) {
        if (base8[i + 3] == 0 || dxt[i + 3] == 0)
          continue;
        for (var c = 0; c < 3; ++c) {
          var d = base8[i + c] - dxt[i + c];
          sum += d * d;
        }
        count += 3;
      }
      if (count > 0)
        worst = Math.Min(worst, 10 * Math.Log10(255.0 * 255.0 / Math.Max(sum / count, 1e-9)));
    }
    TestContext.Out.WriteLine($"{name}: {compressed.Length} compressed textures, lowest PSNR {worst:F1} dB");
    Assert.That(worst, Is.GreaterThan(20));

    var again = UtxReader.FromBytes(UtxWriter.ToBytes(file));
    Assert.That(again.Textures.SelectMany(t => t.CompMips).Select(m => m.Data), Is.EqualTo(file.Textures.SelectMany(t => t.CompMips).Select(m => m.Data)));
  }
}

