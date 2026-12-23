using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Codecs.MotionWavelets;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MotionWaveletsVideoEncoderTests {

  [TestCase(320, 240, 4)]
  [TestCase(80, 60, 2)]
  [TestCase(176, 144, 3)]
  [TestCase(2048, 64, 3)]
  [TestCase(96, 2048, 3)]
  [TestCase(80, 2048, 3)]
  [Category("Unit")]
  public void GivenASizeTheLevelsAreTheVendorEncoders(int width, int height, int levels) {
    // The vendor encoder chose 4, 2, 3, 3 and 3 levels for the first five sizes.
    Assert.That(MotionWaveletsVideoEncoder.LevelsFor(width, height), Is.EqualTo(levels));
    var stream = _Encoder(width, height).DescribeStream();
    Assert.That(MotionWaveletsLayout.Create(stream).Levels, Is.EqualTo(levels));
  }

  [TestCase(72, 60)]
  [TestCase(88, 60)]
  [TestCase(80, 58)]
  [TestCase(80, 56)]
  [TestCase(2064, 64)]
  [TestCase(64, 2052)]
  [Category("Unit")]
  public void GivenASizeTheVendorEncoderRefusesItIsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => _Encoder(width, height));

  [Test]
  [Category("Unit")]
  public void GivenAStepOutsideItsRangeItIsRefused() {
    var encoder = _Encoder(80, 60);
    Assert.Throws<ArgumentOutOfRangeException>(() => encoder.Step = 0.01);
    Assert.Throws<ArgumentOutOfRangeException>(() => encoder.Step = 100);
    Assert.Throws<ArgumentOutOfRangeException>(() => encoder.Step = double.NaN);
    encoder.Step = 0.5;
    Assert.That(encoder.Step, Is.EqualTo(0.5));
  }

  [Test]
  [Category("Unit")]
  public void GivenAPictureThePacketHasTheVendorLayout() {
    var encoder = _Encoder(160, 120);
    Assert.That(encoder.TryEncode(Pattern(160, 120), 7, out var packet), Is.True);
    var data = packet.Data.Span;
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(7));
    Assert.That(data[..5].ToArray(), Is.EqualTo(new byte[] { 255, 255, 255, 255, 0xAA }));
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(data[5..]), Is.EqualTo(15));
    Assert.That(data.Slice(9, 6).ToArray(), Is.EqualTo(new byte[] { 0, 128, 0, 128, 0, 128 }));
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), Is.EqualTo((uint)data.Length));

    var layout = MotionWaveletsLayout.Create(encoder.DescribeStream());
    var position = 20;
    foreach (var band in layout.Bands) {
      Assert.That(data.Slice(position, 5).ToArray(), Is.EqualTo(new byte[] { 255, 255, 255, 255, 0xD1 }));
      var mode = data[position + 5];
      Assert.That(mode, band.IsLowBand ? Is.EqualTo(5) : Is.AnyOf(0, 9, 10));
      position += 6;
      if (mode == 0)
        continue;
      position += 4;
      var next = data[position..].IndexOf(new byte[] { 255, 255, 255, 255, 0xD1 });
      position = next < 0 ? data.Length : position + next;
    }
    Assert.That(position, Is.EqualTo(data.Length));
  }

  [TestCase(2.0, 34.0)]
  [TestCase(0.5, 40.0)]
  [Category("Unit")]
  public void GivenAPictureItRoundTripsThroughTheDecoder(double step, double minimumPsnr) {
    var encoder = _Encoder(160, 120);
    encoder.Step = step;
    var source = Pattern(160, 120);
    Assert.That(encoder.TryEncode(source, null, out var packet), Is.True);
    var decoder = MotionWaveletsVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Bgr24));
    Assert.That(_Psnr(source.PixelData, decoded.PixelData), Is.GreaterThan(minimumPsnr));
  }

  [Test]
  [Category("Unit")]
  public void GivenAFinerStepThePacketGrows() {
    var encoder = _Encoder(160, 120);
    var source = Pattern(160, 120);
    encoder.Step = 8;
    encoder.TryEncode(source, null, out var coarse);
    encoder.Step = 1;
    encoder.TryEncode(source, null, out var fine);
    Assert.That(fine.Data.Length, Is.GreaterThan(coarse.Data.Length));
  }

  [Test]
  [Category("Unit")]
  public void GivenAWrongPictureSizeItIsRefused()
    => Assert.Throws<ArgumentException>(() => _Encoder(80, 60).TryEncode(Pattern(96, 60), null, out _));

  [Test]
  [Category("Unit")]
  public void GivenTwoPicturesAviKeepsTheConfigurationAndBothDecode() {
    var encoder = _Encoder(80, 60);
    var stream = encoder.DescribeStream();
    encoder.TryEncode(Pattern(80, 60), 0, out var first);
    encoder.TryEncode(Pattern(80, 60, 1), 1, out var second);
    var avi = VideoIO.Mux<AviWriter>([stream], [first, second]);
    var container = AviContainer.FromBytes(avi);
    var actualStream = AviContainer.Streams(container).Single();
    var actualPackets = AviContainer.ReadPackets(container).ToArray();
    Assert.That(actualStream.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
    Assert.That(actualPackets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { first.Data.ToArray(), second.Data.ToArray() }));
    var decoder = VideoFormatRegistry.CreateDecoder(actualStream);
    Assert.That(decoder.TryDecode(actualPackets[1], out var decoded), Is.True);
    Assert.That(_Psnr(Pattern(80, 60, 1).PixelData, decoded.PixelData), Is.GreaterThan(30));
  }

  // Written by this encoder for Pattern(80, 60) at the default step 2. The digest is SHA-256 of the
  // BGR24 picture icmw_32.dll produced for this packet under Wine (rows bottom-up, as the driver writes
  // them); the driver's output and this decoder's agree byte for byte.
  private const string _VECTOR =
    "/////6oAAAAPAIAAgACAAAAACKv/////0QUABAAA1n6/rn/RP1/XP+hfZ9a/0l9f2K8fb9p/dj7ftP7p9v2x/dPt+2PgpSmVKmVK"
    + "mUp++Pr+o/rj6/rj+s+r64/rPq+uLz9v3L9C+77Z/Qvu+2f5Z+77Z/Qe3vH8h7+x/JHv7H8ke/vCXl4r+peXiv6l4+S/pnx8Z+kB"
    + "EQEQQRBAeU+/vP7J9/ef2T7+8/sXz90j5eJ+EePyPwjx+R+EePjH7116T+M9ek/jPTrP4z06q8du0fuN+0fuN+0fVHbc6ypUypUy"
    + "lMqVPc6dI9jp0j2OnSPeOnQme3afKe3Zea79l5rt3QD/////0QUAAgAA/kn397/un3+c/un5+8/VPv7yR8vlH328flH3R8vG33x8"
    + "vlHpM3mZm8zN5mbzN/KN94/bbtvH7I37W/bG+8E6aX/CdNZ/C+mk/jOmk/bHl5R87eflb5x5eUfOPLygv6el/lPp6z8p9fSflf09"
    + "J6RFoiItERaIi0Rbea1n7ZrW/0m1Z+l61l2xePhGLx8IvePjF7x8r9u09Z7dr9J7d56X7dpI69bd7desdo69Y7R16xe8zN5mbzM3"
    + "mZvM1tKjyhTbzhKPO0qCQn0kJ9JC/e4S/////9EFAAIAAP9RX0+i/nX0+i/nX0+c/zL6fRKPj8T+J8fgfxPj8Y/ifH4nzSSSlJKU"
    + "kkp8j09T9J6ep+k9fQ/VHr6jXn5r+C8/Nfvnz8p/evPzX7zx8T8Dx8j8Dx8T8Dx8SV6+q+qfX1X1L19l9S9fVdSACAAgADvPXqvv"
    + "WnVfeuui+9ddEjfc+yN9z7DfePsN9z4rv3XyXfsvFd+y+S790zr1PY6dT2OvWPY69TeUkkpSSlJJKxfEeRfB4mLniYuJWsvSbWXo"
    + "rWn0VrL/////0QkABAAAce8YxHzjGI94xiPeMx7xjEe8Ywe8YxHvHgArxVrLxVrLxVrLxWV5K1l5K1l5K1l5LJ6F7noXuehe56GT"
    + "0L3PQvc9C9z0PABXRRC6qIXVRC6LK6qIXVRC6qIXVZNyZNyZNyZNzJu5RuTL3Jk3PACqwdWDqwdeasHVg6sHXID/////0QkAAgAA"
    + "a6qIXVRC6qIXVZXVRC6qIXVRC0XgAm7mTdzJuTJuZN2k9xS9iZNudUD1QLVA9edWD1YPVg9fADw0nhpPDSeOcNJ4aTw0njmzB2YO"
    + "zB25swdmDswdvADnKctZnmeZ5nmeZyD/////0QkAAgAAa81aF5q1l5q1l5rK6KIXmohdFELzXgAncmTuTJ3Jk7mTsTJ2Jk7EydjK"
    + "6uIXVRC6qIXVZWiiFoohaKIWi8AE2EjZpPZynscbNJ7NJ7NJ7c1YOrB1YOvNWDqwdWDr4Ad2k7tJ3aTvzfmeb83y/////9EJAAQA"
    + "AKekwSYJMEmHt7Px8fb2fj4+3s/Hx9vZ+PjKZClwJOImXBe7ta93a17u1r3drWs73tZ3vazve1ne4NIGkDSBpdOj79+nR9+/To+/"
    + "fp0ffuDSBpA0gaUQ5mIczEOZiHMzLiJlxEy4iZcRT9tnrrts9ddtnrrts9daaeAA/////9EJAAIAAPACWTKBpGUtNHvvpo999NHv"
    + "vpo99wygaQNIGlA5QNIGkDUqXBMsiU4hS4in7Yda4w61xh1rjZ1rT0mCTBJgkwBpA0gaQNKn2s5vaHe8Wd72s7z4CYD/////0QkA"
    + "AgAAp4NIGkDSBpdOj79+nR9+/To+/fp0ffuDSBpA0gaUQ5mIczEOZiHMzLiJlxEy4iZcQ0xpMGmNLJvu9NN93ppvu9NN93pokxpM"
    + "FkaTBJgkwSYJMAaQNIGkDSp9bO97WeL1s73tZ4x4CYD/////0QkABAAA8AE5OTk4O5Mncm53Jk7nBycnJzPM8zzPM8zzPM0Qohwb"
    + "uZNyZNyZNzg5OTk5XK5XK5XK5XK8APDSeGk8NJ48BUD/////0QoAAgAA/Z0QJ0QJ0QJ0e00NDQ0NDQ0PblAmUCZQJl7TkcjQ0ND2"
    + "20tpbS37AP/////RCgACAAD53k6eRtZ8jaz5G1nyPF5OhoaGhoaW0ND27oE3QJugTd7TQ0NDQ0NDQ9ttLQrKiW/Y/////9EJAAIA"
    + "AOa14xjiteMY4rXjGOK1oda8YxxWvGMcVrxjHFa0OteMY4rXjGOK14xjitaHavGMcVrxjHFa8YxxatDtbi9+K14xjiteL44rWh3v"
    + "xa3F78Wtxe/FrcXvQ734tbi9+LW4vfi1uL3od78Wtxe/FrcXvxa3F70O9+LW4vfi1uL34tbi96He/FrcXvxa3F78Wtxe9Dtbi9+L"
    + "W4vfi1uL34tah2txe/FrcXvxa3F78WtQ7W4vfi1uL34tbi9+LWocW4vfiLcXvxa3Ezxa1DiOJniI4vPERxM8RFDmeIjiZ4iOJniI"
    + "4m9DmeIjiZ4iOJniI4maHM8RHEzxEcTPERxM0OZ4iOJniI4meIjiZoczxEcTPERxM8RHEzQ4jiZ4iOJniI4meIihxHEzxEcTPERx"
    + "M8RFDiOJniI4meIjiZ4iKHEcJcRHCniDhTxEUMOEuA4lcBwlwFDS4DhLgOEuA4SoaXAcJcBwlwHCVDS4DhLgOEuA4SoaXAcJcBwl"
    + "wHCVDS4DhLgOEuA4S5D/////0QkAAgAA8Iutq2te973ta1q3ve97WtW173ve1q2re973vfF8Wratr3vi9a1ra98Xvata1vi971ra"
    + "tvBjta1rXve97Wta173ve1rWte973ta1rXve973ve9rWta973va1rWve972ta1r3ve9rWtbwY4iIiZmZiIiJmZmIiImZmYiIiZmZ"
    + "m83mIiImbzeIiIm8zMREReZmYiIjwY4iIiZmZiIiJmZmIiImZmYiIiZmZmZmYiIiZmZiIiJmZmIiImZmYiIjwYwASSQAJJIAEkkA"
    + "CSSSSmCCEkkQRCSSABSkggPCLP/////RCgACAADxqe05na8nAYXQ8CJ/0ww=";

  private const string _VECTOR_DIGEST = "30D79B1AB833DAB5176B6B9AF1F36E0AE147F5250A7BCA38661E874F53AB3C39";

  [Test]
  [Category("Unit")]
  public void GivenTheCommittedVectorTheEncoderReproducesItAndTheDecoderMatchesTheVendorDigest() {
    var encoder = _Encoder(80, 60);
    Assert.That(encoder.TryEncode(Pattern(80, 60), null, out var packet), Is.True);
    var vector = Convert.FromBase64String(_VECTOR);
    Assert.That(packet.Data.ToArray(), Is.EqualTo(vector));

    var decoder = MotionWaveletsVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(new(0, vector), out var frame), Is.True);
    var bottomUp = new byte[frame.PixelData.Length];
    for (var y = 0; y < 60; ++y)
      Array.Copy(frame.PixelData, y * 240, bottomUp, (59 - y) * 240, 240);
    Assert.That(Convert.ToHexString(SHA256.HashData(bottomUp)), Is.EqualTo(_VECTOR_DIGEST));
  }

  /// <summary>A deterministic top-down BGR24 test picture: smooth colour ramps with a few sharp edges.</summary>
  internal static RawImage Pattern(int width, int height, int seed = 0) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = (y * width + x) * 3;
        var square = ((x + 4 * seed) / 10 + y / 10) % 2 == 0;
        pixels[i] = (byte)(x * 255 / width);
        pixels[i + 1] = (byte)(square ? 200 : 60 + y * 100 / height);
        pixels[i + 2] = (byte)((x + y + 20 * seed) * 255 / (width + height + 20 * seed));
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
  }

  private static MotionWaveletsVideoEncoder _Encoder(int width, int height)
    => MotionWaveletsVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });

  private static double _Psnr(byte[] expected, byte[] actual) {
    var sum = 0.0;
    for (var i = 0; i < expected.Length; ++i) {
      var d = expected[i] - actual[i];
      sum += d * d;
    }
    var mse = sum / expected.Length;
    return mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
  }
}
