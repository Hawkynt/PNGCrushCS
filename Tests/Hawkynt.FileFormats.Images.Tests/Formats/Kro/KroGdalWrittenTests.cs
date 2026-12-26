using System;
using System.Buffers.Binary;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Kro.Tests;

/// <summary>Files GDAL wrote, kept as captured output so the comparison runs where GDAL is not installed.</summary>
[TestFixture]
[Category("Unit")]
public sealed class KroGdalWrittenTests {

  /// <summary>
  /// Files GDAL 3.12.2 (rasterio 1.5.2's bundled build) wrote with its KRO driver from 5x3 arrays:
  /// band c, row y, column x holds i = c*15 + y*5 + x, mapped to (i*37+11)%256 for bytes,
  /// (i*4099+123)%65536 for 16-bit and (i-7)*0.375 + 0.001*i*i for float32.
  /// </summary>
  private static double _Expected(int depth, int i) => depth switch {
    8 => (i * 37 + 11) % 256,
    16 => (i * 4099 + 123) % 65536,
    _ => (float)((i - 7) * 0.375 + 1e-3 * i * i),
  };

  private static double _Stored(KroFile file, int x, int y, int c) {
    var at = ((y * file.Width + x) * file.Channels + c) * (file.Depth / 8);
    return file.Depth switch {
      8 => file.PixelData[at],
      16 => BinaryPrimitives.ReadUInt16BigEndian(file.PixelData.AsSpan(at)),
      _ => BinaryPrimitives.ReadSingleBigEndian(file.PixelData.AsSpan(at)),
    };
  }

  [TestCase(8, 1, "S1JPAQAAAAUAAAADAAAACAAAAAELMFV6n8TpDjNYfaLH7BE=")]
  [TestCase(8, 3, "S1JPAQAAAAUAAAADAAAACAAAAAMLNmEwW4ZVgKt6pdCfyvXE7xrpFD8OOWQzXolYg659qNOizfjH8h3sF0IRPGc=")]
  [TestCase(8, 4, "S1JPAQAAAAUAAAADAAAACAAAAAQLNmGMMFuGsVWAq9Z6pdD7n8r1IMTvGkXpFD9qDjlkjzNeibRYg67ZfajT/qLN+CPH8h1I7BdCbRE8Z5I=")]
  [TestCase(16, 1, "S1JPAQAAAAUAAAADAAAAEAAAAAEAexB+IIEwhECHUIpgjXCQgJOQlqCZsJzAn9Ci4KU=")]
  [TestCase(16, 2, "S1JPAQAAAAUAAAADAAAAEAAAAAIAe/CoEH4AqyCBEK4whCCxQIcwtFCKQLdgjVC6cJBgvYCTcMCQloDDoJmQxrCcoMnAn7DM0KLAz+Cl0NI=")]
  [TestCase(16, 4, "S1JPAQAAAAUAAAADAAAAEAAAAAQAe/Co4NXRAhB+AKvw2OEFIIEQrgDb8QgwhCCxEN4BC0CHMLQg4REOUIpAtzDkIRFgjVC6QOcxFHCQYL1Q6kEXgJNwwGDtURqQloDDcPBhHaCZkMaA83EgsJygyZD2gSPAn7DMoPmRJtCiwM+w/KEp4KXQ0sD/sSw=")]
  [TestCase(32, 1, "S1JPAQAAAAUAAAADAAAAIAAAAAHAKAAAwA/vnr/vfO6/vtkXv43ztr85mZq+rZFoPUi0OT7gxJw/VLxqP5zMzT/PfO5AATdMQBrQ5UA0i0Q=")]
  [TestCase(32, 3, "S1JPAQAAAAUAAAADAAAAIAAAAAPAKAAAQE5mZkEYZmbAD++eQGhiTkEfYEK/73zuQIE/fUEmYk6/vtkXQI5eNUEtbIu/jfO2QJuNUEE0fvq/OZmaQKjMzUE7mZq+rZFoQLYcrEFCvGo9SLQ5QMN87kFJ520+4MScQNDtkUFRGqA/VLxqQN5umEFYVgQ/nMzNQOwAAEFfmZo/z3zuQPmhy0Fm5WBAATdMQQOp/EFuOVhAGtDlQQqLREF1lYFANItEQRF0vEF8+ds=")]
  [TestCase(8, 5, "S1JPAQAAAAUAAAADAAAACAAAAAULNmGMtzBbhrHcVYCr1gF6pdD7Jp/K9SBLxO8aRXDpFD9qlQ45ZI+6M16JtN9Yg67ZBH2o0/4pos34I07H8h1Ic+wXQm2YETxnkr0=")]
  public void GdalWrittenFile_ReadsGdalSamples_AndWriterReproducesItsBytes(int depth, int channels, string base64) {
    var data = Convert.FromBase64String(base64);
    var file = KroReader.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Kro));
      Assert.That((file.Width, file.Height, file.Depth, file.Channels), Is.EqualTo((5, 3, depth, channels)));
      for (var c = 0; c < channels; ++c)
        for (var y = 0; y < 3; ++y)
          for (var x = 0; x < 5; ++x)
            Assert.That(_Stored(file, x, y, c), Is.EqualTo(_Expected(depth, c * 15 + y * 5 + x)), $"x{x} y{y} c{c}");
      Assert.That(KroWriter.ToBytes(file), Is.EqualTo(data));
      Assert.That(KroFile.ReadImageInfo(data)!.Value.Width, Is.EqualTo(5));
    });
  }

  [TestCase(8, 0x20000000)]
  [TestCase(32, 0x08000000)]
  public void HeaderWhoseBitsPerPixelOverflow_IsNotAnImage(int depth, int channels) {
    var header = new byte[20];
    "KRO\u0001"u8.CopyTo(header);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), 1);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), 1);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12), depth);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16), channels);
    Assert.That(KroFile.ReadImageInfo(header), Is.Null);
  }
}
