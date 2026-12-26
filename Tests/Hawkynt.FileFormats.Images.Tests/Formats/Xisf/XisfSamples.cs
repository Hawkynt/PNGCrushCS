using System;
using System.IO;
using System.IO.Compression;

namespace FileFormat.Xisf.Tests;

/// <summary>Small XISF files written by the independent <c>xisf</c> Python package (sergio-dr/xisf 1.0.1).</summary>
/// <remarks>
/// Produced by <c>XISF.write</c> from 7x5 synthetic arrays (the generator is quoted beside each
/// constant), so they are data, not code from that GPL package. Each file is stored deflated and
/// Base64-encoded because XISF pads its header to 4 KiB with zeros.
/// </remarks>
internal static class XisfSamples {

  private static byte[] _Inflate(string base64) {
    using var input = new DeflateStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
    using var output = new MemoryStream();
    input.CopyTo(output);
    return output.ToArray();
  }

  /// <summary>[x / 6, y / 4, (x + y) / 10] as float32 RGB, codec zlib with shuffling; FITS keyword OBJECT = 'TEST'.</summary>
  public static byte[] F32RgbZlibSh => _Inflate(
    "7VPPaxRJGA0oUQR/XDy6FIUQWJnp7pnOzHTv9IRk4uiYBKM9YcMiYqW70l1YXdVW12R6xENEbyr+AwqeJKAXvXjUhRUvu7DksOxp" +
    "RVgPHjx58Kg1nZhossn6B/Q7NN3Uq/e97/tez7fdlm7o+u97hzLUx9KIgiUsEsKZA42iDgFmHvcJCxw412kVanCscaCekmQRKCpL" +
    "HBhKGdua1uv1ijFJCUtIEMqixyNtwIJrNDtNyDfUXrnIRaCVdN3Q5memXS/EESqo2xIxD8MtHtRtO8ko09xDMjvYvS5YP/6Po+xR" +
    "ULrFNPFho96OUIAB8R1IBm8QBJhHWIq+A6v2qF2GwOOUCzdGHnbg+VMTEChVTF3JheI7cJYihgQECYpiiltcREg6sEU5kuUSBAu8" +
    "y3w1KN02BlJRLHCy1ttVShZOJKFtlnTbhIBu9IakRF4YYSZtU7cqtqHX1NUQe5eTbuTAJEQFw/ZxycRl3zRrNRPreLFs4WrV8ryy" +
    "7plWxVq0qhhhy0OqxVa7407hfo8LHzAUKc9nJ86cbHbUnBHtqs+Rzkm3M5LZG1RVJfpMhlgSDwKtUdeyGTXqM1giH0nUqM8KHmMh" +
    "+9nc5lWM7KbAmfsOidQMZT9Wsq4UKjmwUdJLlYJRKhhWx7BsQw1VL1ZqllkZrWtflHbU5GI8jilZm81W5QCz75KY4X6XbvM1YIDZ" +
    "vgw5A2sMsDQIhgECIsPuQpaZBIuA8IIvsuB8V7Wz7tZK04R1093vTqj9Xx6nJGCDFbjk6obduTaTRmVjWYNIZGvZrjGD0jajhOFM" +
    "bBeNsl4t7aDR3Ixok/vYS7b2sh7b/5nEpso0XsL0i4iysWGiUt3JwnrUx2nAhdpEtM1D9gt87UDbzGa2p8ZQjhw5cuTIkSNHjhw5" +
    "vkF6787tqYMvwJHJV61C/PbCyvLFJ8uH6PLNlwfSH9/Rw8cPvjn2j/985ejo0KO/H3xcPRf+ZK0u7z/+2Lvxl2g+fP/v6T2tSxO/" +
    "DLcnH9269sfS3Wf7opFT9q/W2Pzwld8+Xf9w/8+Lz+TP2g9PX7OXnwE=");

  /// <summary>(x - 3) * 0.125 + y * 0.01 as float64, no codec; FITS keyword OBJECT = 'TEST'.</summary>
  public static byte[] F64MonoRaw => _Inflate(
    "7VI9bNNAFO7A1Jm5WLcUhsQ/+WusOFZbEQi0osVB6sBysS/OCfvOnC8kKSvMXZhZYGZDqpCQSxELAgRItIWtM6zsnC+m0JZWXZH8" +
    "DX6233vf9/7W2k5L0zWteG5KomGPwkC5h1iMKbGAXtSAgohLPUx8C9zqtApzwG5ON0Y47ikilMQW6HMemao6HA6LER5hEmO/z4su" +
    "DdU0CkzCzFGMD4UOS0XKfNXQNF1dW15y3D4KYUFkc0hcBI7UILLNWIYsURdy6ThdV8nc/3DJR0HwFkexB5qNdgh9pGDPAjh9A4qP" +
    "aIg4G1ugZlZMHSguDShzIugiC1xhcAwUQYsCh1MmEiywEkACGVBiGEYBalEWQm6BVkAhr5aB0qUD4olJaSlXcNAA5By6/RARbpa1" +
    "etU05kSnokn3TjwILRD3YUE3deiWkeEivVut9epdvarV6z29UtdqZVSq9YxuxUPVitETfbTaHec6Gg8p8xQCQ1HXjYVrlxc7Ypgw" +
    "GIjP2c5lpzObthOmqkJiTHgfcewCRW02VDmIZmMZcehBDpuNFUYjxPhYDmdN3Iq5yJCsvoNDMSg+jgStw5k4D9A0NKNa0I2CXu/o" +
    "dVOvmCWtWK1rpZrRUH8znchJ2XwUBXgym6PMPiJnolim3iA4VlcaoayMeZ8SZRKh3Eu3rys+5v1BVx5GjJiPacFj8jrOpHbDOaq0" +
    "hMlgdHrugtj/nfkA+yRdgYPXD8q91SZcrx4sKz0JuZbjHMtw1CYBJkiSncJR0mrGCRyL2Z3NBz5lYgxhfLQZeX9/N6P+OQw5pOZU" +
    "jhw5cuTIkSNHjhw5/jvsJRP7MbNbyWH/lp35M7tn397Y/nnx9m6yOfPw++rmh+SuNb37JHqZ3D//7Mr++gP76v66eHtlP41Sx8fM" +
    "7tmT+J0s/n0iw/ZfZHmPbEm7sZ3lf8rsV1u6z+8kl6Twu+TmhCjTf2wLMsH42v6xmv75lNmv9kTnS6bzNpnQP8/0ntoX0vSZN5nu" +
    "58x+s38B");

  /// <summary>(x * 3 + y * 1000) as uint16, codec lz4 (stored uncompressed: it did not shrink); FITS keyword OBJECT = 'TEST'.</summary>
  public static byte[] U16MonoLz4 => _Inflate(
    "7VJdi9NAFA1ELFoh4B9wmJd9avPRbdqGpkt32Up1yy6kwr5Ok9lk2GQmTKbb1l8jCIIgCD4JgiAIgk+CIAiC4JMgCIIg+OQk+6F2" +
    "3WVfhZyH0jD3nnvuuWd36A0M0zBuXFIKdNfmSQwOMM8Ioy406wYEmPosIDR04Z3xoNaGa72r3TnJ9oAspZkLIyFSR9dns1k9JXNC" +
    "MxJGou6zRM+r4GGZM8/IX6WzRp3xULcMw9R3R1ueH+EE1WS3QNTHcEmD7HayomSL+UgUD+fPBUfP/3gqfmqStz7PAtjrDhMUYkAC" +
    "F5L8HwQhZgkWfOHCltN0TAh8FjPupcjHLrzJ0QICSYtjTzAuG1y4EyOKOAQZStIYDxhPkJB2DakwbQjiE8lICORHCabCWTU6ttOS" +
    "q8mt/P1smrgwi1DNdCZBq2kFwaTt49Vmx27Zpr/XsZrWpDNpI7vdXLV8bAdGQwofDMfebbyYMR4AihIpZHv91ubGWLqH4qn8XBlv" +
    "euOVXH+SD5UjFlREWBAfAr3X1YvNe90RFihAAvW6O5ylmItF4cauDIezwXEhfkwS6YxYpJLWE1zmAfYsw7JrplUzO2Oz45hNp2HU" +
    "7Y5hmlZXP2Y6k5PxfprG5NCaZeYQ0wtRjFgwjU/pyivAzkJEjILDCnCQn9sEIRHRdFIkIcM8JKwW8CIOF5q27S1P2iJ0Oj+/d12e" +
    "f78fk5DmJ/DI3RO5x/k4OlaeiOIspzlGaD6kMaG4IDuHo2G0rDM4No5y1o9DxqUNSba8TJG/P5fRfwejMKmnlChRokSJEiVKlChR" +
    "4n+GqlxWrijXFE25rnxWv6hf1W/qd/WH+lN9U3lbeVd5X/lQ+Vj5VHlafVZ9Xn1RfVl9VX1dvafd1x5oD7VH2mPtifYL");

  /// <summary>(x * 1000 + y * 37 + 3) as uint16, codec lz4hc with shuffling; FITS keyword OBJECT = 'TEST'.</summary>
  public static byte[] U16MonoLz4hcSh => _Inflate(
    "7VNNaxNBGA60kqIFiwp6KQ7joaIk+5XPJZvShkaiCS1shOJtsjvdHbo7s8xOmqQXf4A/QI+Cf8C7iFfv4l28iicv4snZTdNqamp/" +
    "wD6HYYd53+d93vd9dr9jt1VNVT8s51I0NsdhAI4wjwmjFtSKKgSYOswl1LPg0367UIObzauNMYkPgAylsQV9ISJTUUajUTEiY0Jj" +
    "4vmi6LBQSaLgNMwcx+Sv0JFRZNxTdFXVlP1e13Z8HKKCzBaIOhjOaZDZZpyGdJmDRPpwcV1w8vyPp/QoSN7iOHZhs9EJkYcBcS1I" +
    "ki8IPMxCLPjEglWzbGoQOCxg3I6Qgy34iKMJBJIWB7ZgXCZYcC9AFHEIYhRGAW4zHiIhx9WhQqsk2WHEcTxtJzgu+c7D2DerqqlD" +
    "EJy2g4RAjh9iKsySWq+YlZLM9LFzGA9DC8Y+KmgmMlRHPThQDbVcGxiOXh0YRk0v6YbhqFoND2pOXasadV021e707Sd4MmLcBRSF" +
    "UuTu9uOdVl9OFgVDed3o79j9jVRdUlSWmFDhY0EcCJRmQ0mn0mz0sEAuEqjZ2OMswlxM0kntS+OYLY5T8X0SyqmJSSRpbcGlV2BT" +
    "V/VKQdMLWr2v1U2tbBpqsVKr1SulhjJjWsjJ+FYUBWQ6mnlmD9NLUfSYOwzO6UoiwN5E+IyCaQQ4SqygAY8IfzhIXRJj7hFWcHlq" +
    "lUtV27XnK3UJHY4vzt2W6z/cCohHkxXY5PhU7sw7J8tKHJGu5TxHD407NCAUp2QXcBhqVV/A0TpzaIu52Inne5m59j+jOKPp4iMc" +
    "zFikjlMVVWORhhOvbwUe43IV4TkR6T/wpwLlzJzpopq5DBkyZMiQIUOGDBkyLMaP9aVvn969eRHfX/v55ePbV73y+pXvn9/zZ9sP" +
    "bvz6+vK5t1u9m88t5a9dv3k7t5zP3VtZzederyWXldW1W3d+Aw==");

  /// <summary>[x * 30, y * 50, (x * y) % 256] as uint8 RGB, codec zstd; FITS keyword OBJECT = 'TEST'.</summary>
  public static byte[] U8RgbZstdNormal => _Inflate(
    "7VLLTttAFDWQBkqRWlVdsKpGs6GbxJ48HMdKgiAiVdpERXUqoe4Ge7BH2DPWeEIcPoQvoftuKnXTT+inVOrYQGhDoXyAzyKKNfee" +
    "e+6552joDAxkGJclLUdnN41CcEZEQjnrQlQ1ICDM5R5lfhd+mgwqFtztbXZSmpwAVcqSLgykjG1dn81m1ZimlCXUD2TV5ZGeVcGr" +
    "MjtN6F+ls3qVC1+vGQbSj8Yjxw1IhCuqW2LmErikQXXbSV4y4i6W+cPDc8H18z+e8p+K4q2miQd7nWGEfQKo14U0+weBT3hEpJh3" +
    "Yctu2nUIXB5y4cTYJV348e0+BIqVhI7kQtV34WGIGRYQJDiKQzLgIsJSuTVk0sp6o1iQ5GqZ80R6NjKaEISLPbCU2A0iwqTdMNqm" +
    "bZqqKSDuaTKNujAJcAXZrXbDqyGEaxayThpe06gfN42m0bJc0mhg02oem62TJqqrbQbDifOezGdceIDhSMn7sP/uoD9RluJwqj53" +
    "JgfOZCcXlg1VI+ZMBkRSFwK919FzO3qdMZHYwxL3OoeCx0TIeW7RkUqM3RckFz+hkbJLzmNF60ihQgJ7NaNmVlCtgtoT1LaR8s+o" +
    "mlbbQqij3zDdy8nFXhyH9MqaZWafsEdRjLk3De/oyirA4VwGnIGrCnCWZQABn8pgepzHIyHCp7ziiTwjj5r2wVmeNKJsmj7cu6/O" +
    "f7oXUp9lJ3Do+UJulhpkLo6VJSI/y12OMU6HLKSM5GQPcNSNVu0ejv5tOPvcI26yvEsW2P/YcEsxImckvGFQGhYKkHHf/Ouc74U+" +
    "F+oM0R0Bef7/VKDfBjM/Uk8rUKBAgQIFChQoUKDAo/Dmi/4L0B8rmlzVXnc+pxeXNe/iu7ayulZ6UtZWS+WNzS1trfx06/lLrbSx" +
    "9eLV9roGnm2vl9f6Xy2j9PPbxm8=");

}
