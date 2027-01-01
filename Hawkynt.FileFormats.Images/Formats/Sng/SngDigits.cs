namespace FileFormat.Sng;

/// <summary>The digits of <c>base64</c> data, each a byte from 0 to 63. RFC 4648 gives them other values.</summary>
internal static class SngDigits {

  public const int Count = 64;

  private const string _Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz+/";

  public static byte CharacterOf(byte value) => (byte)_Digits[value];

  public static int ValueOf(byte character) => character switch {
    >= (byte)'0' and <= (byte)'9' => character - '0',
    >= (byte)'A' and <= (byte)'Z' => character - 'A' + 10,
    >= (byte)'a' and <= (byte)'z' => character - 'a' + 36,
    (byte)'+' => 62,
    (byte)'/' => 63,
    _ => -1,
  };
}
