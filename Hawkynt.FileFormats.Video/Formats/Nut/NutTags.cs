using FileFormat.Core;

namespace FileFormat.Nut;

/// <summary>
/// The NUT-specific fourccs for raw audio (<c>docs/nut4cc.txt</c>, FFmpeg's <c>ff_nut_audio_tags</c>): three
/// letters for signedness and layout and a byte for the sample size, read little-endian; <c>PSD\x10</c> is signed
/// 16-bit little-endian PCM, <c>\x10DSP</c> its big-endian twin. Every other codec uses its AVI fourcc or, for
/// audio, its two-byte WAVE format tag.
/// </summary>
internal static class NutTags {

  private static readonly (string Id, uint Tag)[] _pcm = [
    ("pcm_f32le", _Tag('P', 'F', 'D', 32)), ("pcm_f64le", _Tag('P', 'F', 'D', 64)),
    ("pcm_f32be", _Tag(32, 'D', 'F', 'P')), ("pcm_f64be", _Tag(64, 'D', 'F', 'P')),
    ("pcm_s8", _Tag('P', 'S', 'D', 8)), ("pcm_u8", _Tag('P', 'U', 'D', 8)),
    ("pcm_s16le", _Tag('P', 'S', 'D', 16)), ("pcm_s24le", _Tag('P', 'S', 'D', 24)), ("pcm_s32le", _Tag('P', 'S', 'D', 32)),
    ("pcm_s64le", _Tag('P', 'S', 'D', 64)),
    ("pcm_s16be", _Tag(16, 'D', 'S', 'P')), ("pcm_s24be", _Tag(24, 'D', 'S', 'P')), ("pcm_s32be", _Tag(32, 'D', 'S', 'P')),
    ("pcm_s64be", _Tag(64, 'D', 'S', 'P')),
    ("pcm_u16le", _Tag('P', 'U', 'D', 16)), ("pcm_u24le", _Tag('P', 'U', 'D', 24)), ("pcm_u32le", _Tag('P', 'U', 'D', 32)),
    ("pcm_u16be", _Tag(16, 'D', 'U', 'P')), ("pcm_u24be", _Tag(24, 'D', 'U', 'P')), ("pcm_u32be", _Tag(32, 'D', 'U', 'P')),
    ("pcm_s8_planar", _Tag('P', 'S', 'P', 8)), ("pcm_s16le_planar", _Tag('P', 'S', 'P', 16)),
    ("pcm_s24le_planar", _Tag('P', 'S', 'P', 24)), ("pcm_s32le_planar", _Tag('P', 'S', 'P', 32)),
    ("pcm_s16be_planar", _Tag(16, 'P', 'S', 'P')),
  ];

  private static uint _Tag(int a, int b, int c, int d) => (uint)(a | b << 8 | c << 16 | d << 24);

  /// <summary>The codec id and sample size a raw-audio fourcc names, or nothing for any other.</summary>
  internal static (string? CodecId, int BitsPerSample) Describe(int streamClass, uint tag, int length) {
    if (streamClass != 1)
      return (null, 0);

    if (length == 4)
      foreach (var (id, candidate) in _pcm)
        if (candidate == tag) {
          var bits = (int)((tag & 0xFF) == 'P' ? tag >> 24 : tag & 0xFF);
          return (id, bits);
        }

    return (null, 0);
  }

  /// <summary>The NUT fourcc for a raw PCM stream described the way other containers describe it, or 0.</summary>
  internal static uint ForPcm(MediaStreamInfo stream) {
    var id = stream.CodecId?.ToLowerInvariant();
    if (id is "a_pcm/int/lit" || (id == null && stream.Codec.Value == 1))
      id = stream.BitsPerSample switch { 8 => "pcm_u8", 16 or 0 => "pcm_s16le", 24 => "pcm_s24le", 32 => "pcm_s32le", _ => null };
    else if (id is "a_pcm/int/big")
      id = stream.BitsPerSample switch { 16 => "pcm_s16be", 24 => "pcm_s24be", 32 => "pcm_s32be", _ => null };

    foreach (var (name, tag) in _pcm)
      if (name == id)
        return tag;

    return 0;
  }
}
