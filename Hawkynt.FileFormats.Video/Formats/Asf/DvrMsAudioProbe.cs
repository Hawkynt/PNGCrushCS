using System;
using FileFormat.Core;

namespace FileFormat.Asf;

/// <summary>Identifies DVR-MS audio from two consecutive valid elementary-stream frame headers.</summary>
/// <remarks>
/// ISO/IEC 11172-3 and 13818-3 Layer II, ATSC A/52 AC-3; frame-size formulas and factual
/// bitrate tables cross-checked against FFmpeg mpegaudiodecheader.c and ac3tab.c.
/// Free-format MPEG audio and E-AC-3 are not inferred from a sync word.
/// </remarks>
internal static class DvrMsAudioProbe {

  private static ReadOnlySpan<int> _Mpeg1Rates => [32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384];
  private static ReadOnlySpan<int> _Mpeg2Rates => [8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
  private static ReadOnlySpan<int> _Ac3Rates => [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 448, 512, 576, 640];
  private static ReadOnlySpan<int> _SampleRates => [44100, 48000, 32000];

  internal static CodecTag Probe(ReadOnlySpan<byte> data) {
    for (var i = 0; i <= data.Length - 6; ++i) {
      var tail = data[i..];
      var size = _Ac3Size(tail);
      if (size > 0 && size <= tail.Length && _Ac3Size(tail[size..]) > 0)
        return new(0x2000);
      size = _Mp2Size(tail);
      if (size > 0 && size <= tail.Length && _Mp2Size(tail[size..]) > 0)
        return new(0x0050);
    }

    return CodecTag.None;
  }

  private static int _Mp2Size(ReadOnlySpan<byte> data) {
    if (data.Length < 4 || data[0] != 0xFF || (data[1] & 0xE0) != 0xE0 || ((data[1] >> 1) & 3) != 2)
      return 0;
    var version = (data[1] >> 3) & 3;
    var bitrate = data[2] >> 4;
    var frequency = (data[2] >> 2) & 3;
    if (version == 1 || bitrate is 0 or 15 || frequency == 3)
      return 0;

    var rate = (version == 3 ? _Mpeg1Rates : _Mpeg2Rates)[bitrate - 1];
    var hz = _SampleRates[frequency] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
    return 144_000 * rate / hz + ((data[2] >> 1) & 1);
  }

  private static int _Ac3Size(ReadOnlySpan<byte> data) {
    if (data.Length < 6 || data[0] != 0x0B || data[1] != 0x77 || (data[5] >> 3) > 10)
      return 0;
    var frequency = data[4] >> 6;
    var code = data[4] & 63;
    if (frequency == 3 || code > 37)
      return 0;

    var rate = _Ac3Rates[code >> 1];
    return frequency switch {
      0 => 4 * rate,
      1 => 2 * (320 * rate / 147 + (code & 1)),
      _ => 6 * rate,
    };
  }
}
