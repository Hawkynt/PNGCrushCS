namespace FileFormat.Hips;

/// <summary>The HIPS pixel-format codes this package reads, as <c>hips_pf.h</c> numbers them.</summary>
public enum HipsPixelFormat {
  Byte = 0,
  Short = 1,
  Int = 2,
  Float = 3,
  Complex = 4,
  Double = 6,
  DoubleComplex = 7,
  PackedMsbFirst = 30,
  PackedLsbFirst = 31,
  SignedByte = 32,
  UnsignedShort = 33,
  UnsignedInt = 34,
  Rgb = 35,
  Rgbz = 36,
  Zrgb = 37,
  Bgr = 41,
  Bgrz = 42,
  Zbgr = 43,
}

/// <summary>An extended parameter of a HIPS-2 header.</summary>
/// <param name="Name">The parameter's name.</param>
/// <param name="Type">Its type letter: <c>c</c> ASCII, <c>b</c> byte, <c>s</c> short, <c>i</c> int, <c>f</c> float.</param>
/// <param name="Count">How many values it has.</param>
/// <param name="Value">The value as the header writes it, for a single value; empty otherwise.</param>
/// <param name="Data">The values from the binary area, for more than one; empty otherwise.</param>
public sealed record HipsParameter(string Name, char Type, int Count, string Value, byte[] Data) {

  /// <summary>The size of one value of the type.</summary>
  public static int SizeOf(char type) => type switch { 'c' or 'b' => 1, 's' => 2, _ => 4 };
}
