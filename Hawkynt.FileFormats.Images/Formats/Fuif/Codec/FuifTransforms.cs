using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Fuif.Codec;

/// <summary>
/// FUIF's transforms: their effect on the channel layout when the header is read, their inverse
/// after decoding, and the forward colour transform the writer uses.
/// </summary>
/// <remarks>
/// Converted from FUIF's transform/*.h (Jon Sneyers; MIT): ycbcr, ycocg, subsample, quantize,
/// palette, squeeze, permute and approximate. The DCT and 2-D matching transforms are not
/// supported; files that use them are refused.
/// </remarks>
internal static class FuifTransforms {

  /// <summary>Most samples any channel layout may describe, so a forged header cannot exhaust memory.</summary>
  public const long MaxSamples = 1L << 26;

  private static int _Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;

  public static string Name(int id) => id switch {
    FuifTransform.YCbCr => "YCbCr",
    FuifTransform.YCoCg => "YCoCg",
    2 => "ICtCp",
    FuifTransform.ChromaSubsample => "ChromaSubsampling",
    FuifTransform.Dct => "DCT",
    FuifTransform.Quantize => "Quantization",
    FuifTransform.Palette => "Palette",
    FuifTransform.Squeeze => "Squeeze",
    FuifTransform.Match => "Matching",
    FuifTransform.Permute => "Permutation",
    FuifTransform.Approximate => "Approximation",
    11 => "XYB",
    _ => $"#{id}",
  };

  private static InvalidDataException _Unsupported(int id) => new($"FUIF transform {Name(id)} is not supported.");

  private static InvalidDataException _Corrupt(string what) => new($"FUIF {what}.");

  private static void _CheckBudget(FuifImage image) {
    long total = 0;
    foreach (var ch in image.Channels)
      total += Math.Max(0L, (long)ch.Width * ch.Height);

    if (total > MaxSamples || image.Channels.Count > 4096)
      throw _Corrupt("channel layout is too large");
  }

  // ---- Effect on the channel layout ----

  public static void MetaApply(FuifTransform t, FuifImage image) {
    switch (t.Id) {
      case FuifTransform.YCbCr:
      case FuifTransform.YCoCg:
      case FuifTransform.Quantize:
        return;
      case FuifTransform.ChromaSubsample:
        _MetaSubsample(image, t.Parameters);
        break;
      case FuifTransform.Squeeze:
        _MetaSqueeze(image, t.Parameters);
        break;
      case FuifTransform.Palette:
        _MetaPalette(image, t.Parameters);
        break;
      case FuifTransform.Permute:
        _MetaPermute(image, t.Parameters, false);
        break;
      case FuifTransform.Approximate:
        _MetaApproximate(image, t.Parameters);
        break;
      case FuifTransform.Match:
        _MetaMatch(image, t.Parameters);
        break;
      default:
        throw _Unsupported(t.Id);
    }

    _CheckBudget(image);
  }

  // ---- Inverse ----

  public static void Undo(FuifImage image) {
    while (image.Transforms.Count > 0) {
      var t = image.Transforms[^1];
      switch (t.Id) {
        case FuifTransform.YCbCr: _InverseYCbCr(image); break;
        case FuifTransform.YCoCg: _InverseYCoCg(image); break;
        case FuifTransform.ChromaSubsample: _InverseSubsample(image, [.. t.Parameters]); break;
        case FuifTransform.Quantize: _InverseQuantize(image); break;
        case FuifTransform.Palette: _InversePalette(image, t.Parameters); break;
        case FuifTransform.Squeeze: _Squeeze(image, t.Parameters, true); break;
        case FuifTransform.Permute: _InversePermute(image, t.Parameters); break;
        case FuifTransform.Approximate: _InverseApproximate(image, t.Parameters); break;
        case FuifTransform.Match: _InverseMatch(image, t.Parameters); break;
        default: throw _Unsupported(t.Id);
      }

      image.Transforms.RemoveAt(image.Transforms.Count - 1);
    }

    // Lossy coding can overshoot: clamp to the picture's range.
    foreach (var ch in image.Channels)
      for (var i = 0; i < ch.Data.Length; ++i)
        ch.Data[i] = (short)_Clamp(ch.Data[i], image.MinValue, image.MaxValue);
  }

  // ---- YCbCr ----

  private static void _InverseYCbCr(FuifImage image) {
    if (image.Channels.Count < 3)
      throw _Corrupt("YCbCr transform needs three channels");

    var (c0, c1, c2) = (image.Channels[0], image.Channels[1], image.Channels[2]);
    int w = c0.Width, h = c0.Height;
    if (c1.Width < w || c1.Height < h || c2.Width < w || c2.Height < h)
      throw _Corrupt("YCbCr transform has subsampled chroma left");

    float half = (image.MaxValue + 1) / 2;
    double lo = image.MinValue, hi = image.MaxValue;
    static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        float yy = c0[y, x];
        var cb = c1[y, x] - half;
        var cr = c2[y, x] - half;
        c0[y, x] = (short)Clamp(yy + 1.402 * cr + 0.5, lo, hi);
        c1[y, x] = (short)Clamp(yy - 0.344136 * cb - 0.714136 * cr + 0.5, lo, hi);
        c2[y, x] = (short)Clamp(yy + 1.772 * cb + 0.5, lo, hi);
      }
  }

  // ---- YCoCg ----

  private static void _InverseYCoCg(FuifImage image) {
    var m = image.NbMetaChannels;
    if (image.NbChannels < 3 || image.Channels.Count < m + 3)
      throw _Corrupt("YCoCg transform needs three channels");

    var (cy, co, cg) = (image.Channels[m], image.Channels[m + 1], image.Channels[m + 2]);
    int w = cy.Width, h = cy.Height;
    if (co.Width < w || co.Height < h || cg.Width < w || cg.Height < h)
      throw _Corrupt("YCoCg transform has subsampled chroma left");

    var max = image.MaxValue;
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var luma = _Clamp(cy[y, x], 0, max);
        int orange = co[y, x];
        int green = cg[y, x];
        var g = _Clamp(luma - ((-green) >> 1), 0, max);
        var b = _Clamp(luma + ((1 - green) >> 1) - (orange >> 1), 0, max);
        var r = _Clamp(orange + b, 0, max);
        cy[y, x] = (short)r;
        co[y, x] = (short)g;
        cg[y, x] = (short)b;
      }
  }

  /// <summary>The forward lossless YCoCg transform on channels 0-2.</summary>
  public static void ForwardYCoCg(FuifImage image) {
    var (cr, cgreen, cb) = (image.Channels[0], image.Channels[1], image.Channels[2]);
    for (var i = 0; i < cr.Data.Length; ++i) {
      int r = cr.Data[i], g = cgreen.Data[i], b = cb.Data[i];
      cr.Data[i] = (short)((((r + b) >> 1) + g) >> 1);
      cgreen.Data[i] = (short)(r - b);
      cb.Data[i] = (short)(g - ((r + b) >> 1));
    }

    image.Transforms.Add(new(FuifTransform.YCoCg));
  }

  // ---- Chroma subsampling ----

  private static List<int> _SubsampleParameters(List<int> parameters) {
    var p = new List<int>(parameters);
    if (p.Count == 1)
      switch (p[0]) {
        case 0: p = [1, 2, 2, 2]; break;
        case 1: p = [1, 2, 2, 1]; break;
        case 2: p = [1, 2, 1, 2]; break;
        case 3: p = [1, 2, 4, 1]; break;
      }

    if (p.Count % 4 != 0)
      throw _Corrupt("subsampling parameters are invalid");

    return p;
  }

  private static void _MetaSubsample(FuifImage image, List<int> parameters) {
    var p = _SubsampleParameters(parameters);
    for (var i = 0; i < p.Count; i += 4) {
      int c1 = p[i], c2 = p[i + 1], srh = p[i + 2], srv = p[i + 3];
      if (srh is not (1 or 2) || srv is not (1 or 2) || c1 < 0 || c2 >= image.Channels.Count)
        throw _Corrupt("subsampling parameters are invalid");

      for (var c = c1; c <= c2; ++c) {
        var ch = image.Channels[c];
        ch.Width = (ch.Width + srh - 1) / srh;
        ch.Height = (ch.Height + srv - 1) / srv;
        ch.HShift += srh == 1 ? 0 : 1;
        ch.VShift += srv == 1 ? 0 : 1;
      }
    }
  }

  private static void _InverseSubsample(FuifImage image, List<int> parameters) {
    var p = _SubsampleParameters(parameters);
    for (var i = 0; i < p.Count; i += 4) {
      int c1 = p[i], c2 = p[i + 1], srh = p[i + 2], srv = p[i + 3];
      for (var c = c1; c <= c2; ++c) {
        var input = image.Channels[c];
        var reference = image.Channels[image.NbMetaChannels];
        int ow = input.Width, oh = input.Height;
        if (ow >= reference.Width && oh >= reference.Height)
          continue;

        var output = new FuifChannel(ow * srh, oh * srv, input.MinValue, input.MaxValue);
        if (srv <= 2 && srh <= 2) {
          if (srh == 2)
            for (var y = 0; y < oh; ++y)
              for (var x = 0; x < ow; ++x) {
                output[y * srv, x * srh] = (short)((3 * input[y, x] + input[y, x != 0 ? x - 1 : 0] + 1) >> 2);
                output[y * srv, x * srh + 1] = (short)((3 * input[y, x] + input[y, x + 1 < ow ? x + 1 : x] + 2) >> 2);
              }
          else
            for (var y = 0; y < oh; ++y)
              for (var x = 0; x < ow; ++x)
                output[y * srv, x] = input[y, x];

          if (srv == 2) {
            var orig = output.Clone();
            for (var y = 0; y < oh; ++y)
              for (var x = 0; x < ow * srh; ++x) {
                output[y * srv, x] = (short)((3 * orig[y * srv, x] + orig[y != 0 ? (y - 1) * srv : 0, x] + 1) >> 2);
                output[y * srv + 1, x] = (short)((3 * orig[y * srv, x] + orig[y + 1 < oh ? (y + 1) * srv : y * srv, x] + 2) >> 2);
              }
          }
        } else
          for (var y = 0; y < oh * srv; ++y)
            for (var x = 0; x < ow * srh; ++x)
              output[y, x] = input[y / srv, x / srh];

        image.Channels[c] = output;
      }
    }
  }

  // ---- Quantization ----

  private static void _InverseQuantize(FuifImage image) {
    for (var c = image.NbMetaChannels; c < image.Channels.Count; ++c) {
      var ch = image.Channels[c];
      if (ch.Data.Length == 0 || ch.Quantization == 1)
        continue;

      var q = ch.Quantization;
      for (var y = 0; y < ch.Height; ++y)
        for (var x = 0; x < ch.Width; ++x)
          ch[y, x] = (short)(ch[y, x] * q);

      ch.MinValue = (short)(ch.MinValue * q);
      ch.MaxValue = (short)(ch.MaxValue * q);
      ch.Quantization = 1;
    }
  }

  // ---- Palette ----

  private static void _MetaPalette(FuifImage image, List<int> parameters) {
    if (parameters.Count != 3)
      throw _Corrupt("palette transform has wrong parameters");

    var begin = image.NbMetaChannels + parameters[0];
    var end = image.NbMetaChannels + parameters[1];
    if (parameters[0] < 0 || begin > end || end >= image.Channels.Count || parameters[2] is < 0 or > 1 << 20)
      throw _Corrupt("palette transform has wrong parameters");

    var nb = end - begin + 1;
    image.NbMetaChannels++;
    image.NbChannels -= nb - 1;
    image.Channels.RemoveRange(begin + 1, end - begin);
    image.Channels.Insert(0, new(parameters[2], nb, 0, 1) { HShift = -1 });
  }

  private static void _InversePalette(FuifImage image, List<int> parameters) {
    if (image.NbMetaChannels < 1 || parameters.Count != 3)
      throw _Corrupt("palette transform has no palette");

    var palette = image.Channels[0];
    var nb = palette.Height;
    var c0 = image.NbMetaChannels + parameters[0];
    if (c0 >= image.Channels.Count)
      throw _Corrupt("palette transform has wrong parameters");

    int w = image.Channels[c0].Width, h = image.Channels[c0].Height;
    if ((long)w * h * nb > MaxSamples)
      throw _Corrupt("palette transform expands too far");

    for (var i = 1; i < nb; ++i)
      image.Channels.Insert(c0 + 1, new(w, h, 0, 1) { Component = parameters[0] + i });

    var indices = image.Channels[c0];
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var index = _Clamp(indices[y, x], 0, palette.Width - 1);
        for (var c = 0; c < nb; ++c)
          image.Channels[c0 + c][y, x] = palette[c, index];
      }

    image.NbChannels += nb - 1;
    image.NbMetaChannels--;
    image.Channels.RemoveAt(0);
  }

  // ---- Squeeze ----

  private static int _SmoothTendency(int b, int a, int n) {
    var diff = 0;
    if (b >= a && a >= n) {
      diff = (short)((4 * b - 3 * n - a + 6) / 12);
      if (diff - (diff & 1) > 2 * (b - a)) diff = 2 * (b - a) + 1;
      if (diff + (diff & 1) > 2 * (a - n)) diff = 2 * (a - n);
    } else if (b <= a && a <= n) {
      diff = (short)((4 * b - 3 * n - a - 6) / 12);
      if (diff + (diff & 1) < 2 * (b - a)) diff = 2 * (b - a) - 1;
      if (diff - (diff & 1) < 2 * (a - n)) diff = 2 * (a - n);
    }

    return (short)diff;
  }

  private static short _Unsqueeze(int avg, int diff, out short second) {
    var first = (short)(((avg << 1) + diff + (diff > 0 ? -(diff & 1) : diff & 1)) >> 1);
    second = (short)(first - diff);
    return first;
  }

  private static void _InverseHSqueeze(FuifImage image, int c, int rc) {
    var input = image.Channels[c];
    var residual = image.Channels[rc];
    var output = new FuifChannel(input.Width + residual.Width, input.Height, input.MinValue, input.MaxValue, input.Quantization,
      input.HShift - 1, input.VShift, input.HCShift - 1, input.VCShift) { Component = input.Component };
    if (input.Width == 0)
      throw _Corrupt("squeeze has an empty channel");

    for (var y = 0; y < input.Height; ++y) {
      int avg = input[y, 0];
      int next = 1 < input.Width ? input[y, 1] : avg;
      var diff = (short)(residual[y, 0] + _SmoothTendency(avg, avg, next));
      output[y, 0] = _Unsqueeze(avg, diff, out var b0);
      output[y, 1] = b0;
      for (var x = 1; x < residual.Width; ++x) {
        avg = input[y, x];
        next = x + 1 < input.Width ? input[y, x + 1] : avg;
        int left = output[y, (x << 1) - 1];
        diff = (short)(residual[y, x] + _SmoothTendency(left, avg, next));
        output[y, x << 1] = _Unsqueeze(avg, diff, out var b);
        output[y, (x << 1) + 1] = b;
      }

      if ((output.Width & 1) != 0)
        output[y, output.Width - 1] = input[y, input.Width - 1];
    }

    image.Channels[c] = output;
  }

  private static void _InverseVSqueeze(FuifImage image, int c, int rc) {
    var input = image.Channels[c];
    var residual = image.Channels[rc];
    var output = new FuifChannel(input.Width, input.Height + residual.Height, input.MinValue, input.MaxValue, input.Quantization,
      input.HShift, input.VShift - 1, input.HCShift, input.VCShift - 1) { Component = input.Component };
    for (var x = 0; x < input.Width; ++x) {
      int avg = input[0, x];
      int next = 1 < input.Height ? input[1, x] : avg;
      var diff = (short)(residual[0, x] + _SmoothTendency(avg, avg, next));
      output[0, x] = _Unsqueeze(avg, diff, out var b);
      output[1, x] = b;
    }

    for (var y = 1; y < residual.Height; ++y)
      for (var x = 0; x < input.Width; ++x) {
        int avg = input[y, x];
        int next = y + 1 < input.Height ? input[y + 1, x] : avg;
        int top = output[(y << 1) - 1, x];
        var diff = (short)(residual[y, x] + _SmoothTendency(top, avg, next));
        output[y << 1, x] = _Unsqueeze(avg, diff, out var b);
        output[(y << 1) + 1, x] = b;
      }

    if ((output.Height & 1) != 0) {
      var y = input.Height - 1;
      for (var x = 0; x < input.Width; ++x)
        output[y << 1, x] = input[y, x];
    }

    image.Channels[c] = output;
  }

  private const int _MAX_FIRST_PREVIEW_SIZE = 8;

  private static List<int> _DefaultSqueeze(FuifImage image) {
    var p = new List<int>();
    var m = image.NbMetaChannels;
    var nb = image.NbChannels;
    if (m >= image.Channels.Count)
      throw _Corrupt("squeeze has no channel to work on");

    int w = image.Channels[m].Width, h = image.Channels[m].Height;
    var wide = w > h;
    if (nb > 2 && m + 1 < image.Channels.Count && image.Channels[m + 1].Width == w && image.Channels[m + 1].Height == h) {
      p.AddRange([1 + 2, m + 1, m + 2]);
      p.AddRange([0 + 2, m + 1, m + 2]);
    }

    if (!wide && h > _MAX_FIRST_PREVIEW_SIZE) {
      p.AddRange([0, m, m + nb - 1]);
      h = (h + 1) / 2;
    }

    while (w > _MAX_FIRST_PREVIEW_SIZE || h > _MAX_FIRST_PREVIEW_SIZE) {
      if (w > _MAX_FIRST_PREVIEW_SIZE) {
        p.AddRange([1, m, m + nb - 1]);
        w = (w + 1) / 2;
      }

      if (h > _MAX_FIRST_PREVIEW_SIZE) {
        p.AddRange([0, m, m + nb - 1]);
        h = (h + 1) / 2;
      }
    }

    return p;
  }

  private static void _MetaSqueeze(FuifImage image, List<int> parameters) {
    if (parameters.Count == 0)
      parameters.AddRange(_DefaultSqueeze(image));

    for (var i = 0; i + 2 < parameters.Count; i += 3) {
      var horizontal = (parameters[i] & 1) != 0;
      var inPlace = (parameters[i] & 2) == 0;
      int begin = parameters[i + 1], end = parameters[i + 2];
      if (begin < 0 || begin > end || end >= image.Channels.Count)
        throw _Corrupt("squeeze names a channel that does not exist");

      var offset = inPlace ? end + 1 : image.NbMetaChannels + image.NbChannels;
      for (var c = begin; c <= end; ++c) {
        var ch = image.Channels[c];
        var dummy = new FuifChannel { HCShift = ch.HCShift, VCShift = ch.VCShift, Component = ch.Component };
        if (horizontal) {
          var w = ch.Width;
          ch.Width = (w + 1) / 2;
          ch.HShift++;
          ch.HCShift++;
          dummy.Width = w - (w + 1) / 2;
          dummy.Height = ch.Height;
        } else {
          var h = ch.Height;
          ch.Height = (h + 1) / 2;
          ch.VShift++;
          ch.VCShift++;
          dummy.Height = h - (h + 1) / 2;
          dummy.Width = ch.Width;
        }

        dummy.HShift = ch.HShift;
        dummy.VShift = ch.VShift;
        var at = offset + c - begin;
        if (at > image.Channels.Count)
          throw _Corrupt("squeeze names a channel that does not exist");

        image.Channels.Insert(at, dummy);
      }

      if (image.Channels.Count > 4096)
        throw _Corrupt("squeeze makes too many channels");
    }
  }

  private static void _Squeeze(FuifImage image, List<int> parameters, bool inverse) {
    // Parameters were filled in by the meta step when the file left them empty.
    for (var i = parameters.Count - 3; i >= 0; i -= 3) {
      var horizontal = (parameters[i] & 1) != 0;
      var inPlace = (parameters[i] & 2) == 0;
      int begin = parameters[i + 1], end = parameters[i + 2];
      if (end >= image.Channels.Count)
        throw _Corrupt("squeeze names a channel that does not exist");

      var offset = inPlace ? end + 1 : image.NbMetaChannels + image.NbChannels;
      if (offset + end - begin >= image.Channels.Count)
        throw _Corrupt("squeeze names a channel that does not exist");

      for (var c = begin; c <= end; ++c) {
        var residual = image.Channels[offset + c - begin];
        if (residual.Data.Length == 0)
          residual.Resize();

        if (horizontal)
          _InverseHSqueeze(image, c, offset + c - begin);
        else
          _InverseVSqueeze(image, c, offset + c - begin);
      }

      image.Channels.RemoveRange(offset, end - begin + 1);
    }
  }

  // ---- Permutation ----

  private static void _MetaPermute(FuifImage image, List<int> parameters, bool useChannel) {
    var nb = image.Channels.Count - image.NbMetaChannels;
    if (parameters.Count == 0 || useChannel) {
      image.NbMetaChannels++;
      image.Channels.Insert(0, new(nb, 1, 0, nb - 1) { HShift = -1 });
    } else if (parameters.Count <= nb) {
      var original = new List<FuifChannel>(image.Channels);
      for (var i = 0; i < parameters.Count; ++i) {
        var c = parameters[i];
        if (c < 0 || c >= parameters.Count)
          throw _Corrupt("permutation loses a channel");

        for (var j = 0; j < i; ++j)
          if (parameters[j] == c)
            throw _Corrupt("permutation maps a channel twice");

        image.Channels[image.NbMetaChannels + c] = original[image.NbMetaChannels + i];
      }
    } else
      throw _Corrupt("permutation has too many parameters");
  }

  /// <summary>A parameterless permutation is read from channel 0 as soon as that is decoded.</summary>
  public static void PermuteMeta(FuifImage image) {
    var map = image.Channels[0];
    var original = new List<FuifChannel>(image.Channels);
    for (var i = 0; i < map.Width; ++i) {
      int c = map[0, i];
      if (c < 0 || c >= map.Width || image.NbMetaChannels + c >= image.Channels.Count)
        throw _Corrupt("permutation names a channel that does not exist");

      for (var j = 0; j < i; ++j)
        if (map[0, j] == c)
          throw _Corrupt("permutation maps a channel twice");

      image.Channels[image.NbMetaChannels + c] = original[image.NbMetaChannels + i];
    }
  }

  private static void _InversePermute(FuifImage image, List<int> parameters) {
    var original = new List<FuifChannel>(image.Channels);
    var useChannel = parameters.Count == 0;
    var length = useChannel ? image.Channels[0].Width : parameters.Count;
    for (var i = 0; i < length; ++i) {
      var c = useChannel ? image.Channels[0][0, i] : parameters[i];
      if (c < 0 || image.NbMetaChannels + c >= original.Count || image.NbMetaChannels + i >= image.Channels.Count)
        throw _Corrupt("permutation names a channel that does not exist");

      image.Channels[image.NbMetaChannels + i] = original[image.NbMetaChannels + c];
    }

    if (useChannel) {
      image.NbMetaChannels--;
      image.Channels.RemoveAt(0);
    }
  }

  // ---- Approximation ----

  private static int _ApproximateFactor(List<int> p, int c) {
    var at = c + 2 - p[0];
    return at < p.Count ? p[at] : p[^1];
  }

  // ---- 2-D matching (copies from earlier positions or frames) ----

  private static void _MetaMatch(FuifImage image, List<int> parameters) {
    if (parameters.Count == 0)
      parameters.AddRange([0, image.NbChannels - 1, 0, 1000000]);

    if (parameters.Count < 3)
      throw _Corrupt("matching transform has wrong parameters");

    var begin = image.NbMetaChannels + parameters[0];
    var end = image.NbMetaChannels + parameters[1];
    if (parameters[0] < 0 || begin > end || end >= image.Channels.Count)
      throw _Corrupt("matching transform has wrong parameters");

    image.NbMetaChannels++;
    image.Channels.Insert(0, new(image.Channels[begin].Width, image.Channels[begin].Height, 0, 1));
  }

  /// <summary>The offset a match code names: rings of growing size around the pixel, in the scanline past.</summary>
  internal static (int X, int Y) MatchOffset(int code) {
    int layer = 0, layerSize = 4;
    while (code > layerSize) {
      code -= layerSize;
      ++layer;
      layerSize += 4;
    }

    if ((layer & 1) != 0) {
      if (code <= layer)
        return (1 + layer, -code);

      return code <= 3 + 3 * layer ? (2 + 2 * layer - code, -1 - layer) : (-1 - layer, -4 - 4 * layer + code);
    }

    if (code <= 1 + layer)
      return (-1 - layer, 1 - code);

    return code <= 4 + 3 * layer ? (-3 - 2 * layer + code, -1 - layer) : (1 + layer, -5 - 4 * layer + code);
  }

  private static void _InverseMatch(FuifImage image, List<int> parameters) {
    if (image.NbMetaChannels < 1 || parameters.Count < 3)
      throw _Corrupt("matching transform has wrong parameters");

    var m = image.Channels[0];
    var c0 = image.NbMetaChannels + parameters[0];
    var cn = image.NbMetaChannels + parameters[1];
    if (parameters[0] < 0 || c0 > cn || cn >= image.Channels.Count)
      throw _Corrupt("matching transform has wrong parameters");

    var soft = parameters[2] != 0;
    int w = image.Channels[c0].Width, h = image.Channels[c0].Height;
    var frameHeight = h / Math.Max(1, image.Frames);
    (int X, int Y)[]? offsets = null;
    if (m.Quantization == 1) {
      offsets = new (int, int)[Math.Clamp(m.MaxValue, 0, short.MaxValue) + 1];
      for (var i = 1; i < offsets.Length; ++i)
        offsets[i] = MatchOffset(i);
    } else if (m.Quantization != 2L * frameHeight * frameHeight + (frameHeight & 1))
      throw _Corrupt("matching transform has an unexpected quantization factor");

    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        int z = m[y, x];
        if (z == 0)
          continue;

        int sy, sx;
        if (offsets != null) {
          if ((uint)z >= (uint)offsets.Length)
            throw _Corrupt("match code is out of range");

          (sx, sy) = (x + offsets[z].X, y + offsets[z].Y);
        } else
          (sx, sy) = (x, y - z * frameHeight);

        for (var c = c0; c <= cn; ++c) {
          var ch = image.Channels[c];
          var source = ch[sy, sx];
          ch[y, x] = (short)(soft ? ch[y, x] + source : source);
        }
      }

    image.NbMetaChannels--;
    image.Channels.RemoveAt(0);
  }

  private static void _MetaApproximate(FuifImage image, List<int> parameters) {
    if (parameters.Count < 3)
      throw _Corrupt("approximation has too few parameters");

    var nb = parameters[1] - parameters[0] + 1;
    if (nb < 1 || parameters[0] < 0 || parameters[1] >= image.Channels.Count)
      throw _Corrupt("approximation has wrong parameters");

    for (var c = parameters[0]; c <= parameters[1]; ++c)
      if (_ApproximateFactor(parameters, c) != 0) {
        var copy = image.Channels[c].Clone();
        image.Channels.Add(copy);
        _CheckBudget(image);
      }
  }

  private static void _InverseApproximate(FuifImage image, List<int> parameters) {
    int begin = parameters[0], end = parameters[1];
    var offset = image.Channels.Count - (end - begin + 1);
    for (var c = begin; c <= end; ++c)
      if (_ApproximateFactor(parameters, c) == 0)
        ++offset;

    var i = 0;
    for (var c = begin; c <= end; ++c) {
      var q = _ApproximateFactor(parameters, c) + 1;
      if (q == 1)
        continue;

      if (offset + i >= image.Channels.Count || c >= image.Channels.Count)
        throw _Corrupt("approximation names a channel that does not exist");

      var ch = image.Channels[c];
      var remainder = image.Channels[offset + i];
      ++i;
      if (remainder.Data.Length != 0)
        ch.Quantization = remainder.Quantization;

      for (var y = 0; y < ch.Height; ++y)
        for (var x = 0; x < ch.Width; ++x)
          ch[y, x] = (short)(ch[y, x] * q + (remainder.Data.Length == 0 ? 0 : remainder[y, x]));
    }

    image.Channels.RemoveRange(offset, image.Channels.Count - offset);
  }
}
