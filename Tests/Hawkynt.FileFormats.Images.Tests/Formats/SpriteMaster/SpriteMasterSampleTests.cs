using System;
using System.IO;
using System.Security.Cryptography;
using FileFormat.SpriteMaster;

namespace FileFormat.SpriteMaster.Tests;

/// <summary>The five sprites of the 1991 distribution (spr_mast.zip, SHA-256 744fe6aae6069ac1…), which is all rights
/// reserved and so is not in the repository: point <c>SPRITEMASTER_SAMPLES</c> at the unpacked archive.</summary>
/// <remarks>Expected values from Tools/parity/spritemaster_samples.py, which decodes them independently of this reader
/// and checks that its re-encoding gives back each original file.</remarks>
[TestFixture]
[Category("Oracle")]
public sealed class SpriteMasterSampleTests {

  private static DirectoryInfo _Samples() {
    var path = Environment.GetEnvironmentVariable("SPRITEMASTER_SAMPLES");
    if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
      Assert.Ignore("SPRITEMASTER_SAMPLES does not name the unpacked Sprite Master distribution.");
    return new(path!);
  }

  [TestCase("3D45S.SPR", 137, 68, 153, "22204b4a245146c6c42f7d5ca79fa235b8ed5fd3cfbe734a81ca1fa8af0bbe39")]
  [TestCase("3DFRED.SPR", 294, 141, 0, "8226552a67f9c5cbefea5859fce7f7a28adca28a803e5065d4a0bbb35b8c51dd")]
  [TestCase("CLOWN.SPR", 90, 140, 0, "141b99a657510326e575a1c7886ef0e8f0c144af8a96cfac51fc2329267f2b9a")]
  [TestCase("DRAGON.SPR", 153, 132, 0, "68cb8538638b5a7076602e9109a4e9cb331f5d147f4a533283d532f007768c4a")]
  [TestCase("GIRLPIC.SPR", 320, 200, 0, "c0c53ea32e2c17f2c427568737f247537c31bec0dcf030af4904349ad6a9dad8")]
  public void OriginalSample_DecodesToTheRecoveredIndicesAndWritesBackByteForByte(string name, int width, int height, int missing, string sha256) {
    var path = Path.Combine(_Samples().FullName, name);
    var data = File.ReadAllBytes(path);
    var file = SpriteMasterReader.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.MissingBytes), Is.EqualTo((width, height, missing)));
      Assert.That(Convert.ToHexString(SHA256.HashData(file.PixelData)).ToLowerInvariant(), Is.EqualTo(sha256));
      Assert.That(SpriteMasterWriter.ToBytes(file), Is.EqualTo(data));
      Assert.That(Hawkynt.FileFormats.Images.FormatRegistry.DetectFromBytes(data), Is.EqualTo(Hawkynt.FileFormats.Images.ImageFormat.SpriteMaster));
    });
  }

  [Test]
  public void GirlPic_TakesItsOwnPaletteAndTheOthersShade() {
    var samples = _Samples();
    var girl = SpriteMasterReader.FromFile(new(Path.Combine(samples.FullName, "GIRLPIC.SPR")));
    var clown = SpriteMasterReader.FromFile(new(Path.Combine(samples.FullName, "CLOWN.SPR")));
    Assert.Multiple(() => {
      Assert.That(girl.Palette, Is.EqualTo(File.ReadAllBytes(Path.Combine(samples.FullName, "GIRLPIC.ARY"))));
      Assert.That(clown.Palette, Is.EqualTo(File.ReadAllBytes(Path.Combine(samples.FullName, "SHADE.ARY"))));
    });
  }
}
