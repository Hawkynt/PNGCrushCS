using System;
using System.IO;

namespace FileFormat.DataEastSegaCd;

/// <summary>Linear stereo PCM conversion for the RF5C164 sample representation carried by Data East movies.</summary>
public static class DataEastSegaCdPcm {

  /// <summary>Converts interleaved original samples to interleaved unsigned PCM8 using hardware polarity.</summary>
  /// <remarks>Both zero encodings become 128. The hardware loop marker cannot be converted without
  /// loop register state and is refused. Keep the original packets for lossless remuxing.</remarks>
  public static byte[] DecodeUnsigned8(ReadOnlySpan<byte> samples) {
    if ((samples.Length & 1) != 0)
      throw new InvalidDataException("A Data East Sega CD stereo PCM packet must contain complete sample pairs.");

    var pcm = new byte[samples.Length];
    for (var i = 0; i < samples.Length; ++i) {
      var sample = samples[i];
      if (sample == 0xff)
        throw new NotSupportedException("RF5C164 loop marker 0xff cannot be expanded without the hardware loop address.");
      var magnitude = sample & 0x7f;
      pcm[i] = (byte)(128 + ((sample & 0x80) != 0 ? magnitude : -magnitude));
    }
    return pcm;
  }
}
