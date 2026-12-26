namespace FileFormat.JpegLs.Tests;

/// <summary>The T.87 constants and derived parameters of the scan coder.</summary>
[TestFixture]
[Category("Unit")]
public sealed class JpegLsScanCoderTests {

  [Test]
  [TestCase(255, 0, 3, 7, 21)]
  [TestCase(65535, 0, 18, 67, 276)] // as CharLS writes them in its preset-parameter segment
  [TestCase(65535, 5, 33, 92, 311)]
  [TestCase(4095, 0, 18, 67, 276)]
  [TestCase(127, 0, 2, 3, 10)]
  [TestCase(15, 0, 2, 3, 4)]
  public void DefaultThresholds_FollowT87C2411(int maxVal, int near, int t1, int t2, int t3)
    => Assert.That(JpegLsScanCoder.DefaultThresholds(maxVal, near), Is.EqualTo((t1, t2, t3)));

  [Test]
  [TestCase(255, 0, 256, 8, 32)]
  [TestCase(255, 2, 52, 6, 32)]
  [TestCase(65535, 0, 65536, 16, 64)]
  [TestCase(3, 0, 4, 2, 20)]
  public void RangeQbppAndLimit_FollowT87A21(int maxVal, int near, int range, int qbpp, int limit) {
    var coder = JpegLsScanCoder.Create(maxVal, near);
    Assert.That((coder.Range, coder.Qbpp, coder.Limit), Is.EqualTo((range, qbpp, limit)));
  }

  [Test]
  [TestCase(10, 20, 25, 10)] // c above both: the smaller
  [TestCase(10, 20, 5, 20)]  // c below both: the larger
  [TestCase(10, 20, 15, 15)] // otherwise a + b - c
  [TestCase(7, 7, 7, 7)]
  public void Predict_IsTheMedianEdgeDetector(int a, int b, int c, int expected)
    => Assert.That(JpegLsScanCoder.Predict(a, b, c), Is.EqualTo(expected));

  [Test]
  public void RunOrderTable_IsT87TableA2()
    => Assert.That(JpegLsScanCoder.J, Is.EqualTo(new[] { 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 9, 10, 11, 12, 13, 14, 15 }));

  [Test]
  [TestCase(1, 0)]
  [TestCase(2, 1)]
  [TestCase(3, 2)]
  [TestCase(256, 8)]
  [TestCase(257, 9)]
  public void CeilLog2_RoundsUp(int value, int expected) => Assert.That(JpegLsScanCoder.CeilLog2(value), Is.EqualTo(expected));

  [Test]
  public void InvalidParameters_AreRefused() {
    Assert.Throws<System.IO.InvalidDataException>(() => JpegLsScanCoder.Create(255, 200));
    Assert.Throws<System.IO.InvalidDataException>(() => JpegLsScanCoder.Create(0, 0));
  }
}
