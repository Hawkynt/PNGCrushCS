using System;
using System.Text;

namespace FileFormat.TkImgRaw;

/// <summary>Writes TkImg RAW files.</summary>
/// <remarks>Converted from TkImg's <c>raw/raw.c</c> (<c>writeHeader</c>); see THIRD-PARTY-NOTICE.TkImg.txt.</remarks>
public static class TkImgRawWriter {

  public static byte[] ToBytes(TkImgRawFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width < 1 || file.Height < 1)
      throw new ArgumentException("A TkImg RAW file needs a width and a height of at least 1.", nameof(file));
    if (file.Channels is < 1 or > 4)
      throw new ArgumentException("A TkImg RAW file has 1, 2, 3 or 4 channels.", nameof(file));
    if (!Enum.IsDefined(file.PixelType))
      throw new ArgumentException("Unknown TkImg RAW pixel type.", nameof(file));

    var length = checked((long)file.Width * file.Height * file.Channels * TkImgRawFile.BytesPerSample(file.PixelType));
    if (file.Samples.Length < length)
      throw new ArgumentException($"The file holds {file.Samples.Length} bytes of samples where {length} are needed.", nameof(file));

    string[] values = [
      TkImgRawReader.Magic,
      file.Width.ToString(System.Globalization.CultureInfo.InvariantCulture),
      file.Height.ToString(System.Globalization.CultureInfo.InvariantCulture),
      file.Channels.ToString(System.Globalization.CultureInfo.InvariantCulture),
      file.IsBigEndian ? "Motorola" : "Intel",
      file.IsBottomUp ? "BottomUp" : "TopDown",
      TkImgRawReader.PixelTypeNames[(int)file.PixelType],
    ];

    // Like writeHeader: each line padded with blanks to 19 characters, then its end.
    var header = new StringBuilder();
    for (var i = 0; i < values.Length; ++i) {
      var line = TkImgRawReader.Names[i] + values[i];
      if (line.Length >= TkImgRawReader.LineLength)
        throw new ArgumentException($"The header line {line} is longer than TkImg reads.", nameof(file));

      header.Append(line.PadRight(TkImgRawReader.LineLength - 1)).Append('\n');
    }

    var result = new byte[checked(header.Length + length)];
    Encoding.ASCII.GetBytes(header.ToString(), result);
    file.Samples.AsSpan(0, (int)length).CopyTo(result.AsSpan(header.Length));
    return result;
  }
}
