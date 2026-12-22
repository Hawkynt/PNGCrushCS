using System;
using System.IO;

namespace FileFormat.Fuif.Codec;

/// <summary>The FUIF header: everything before the transforms.</summary>
internal sealed record FuifHeader(bool Animated, int Channels, int BitDepth, int Width, int Height, int Frames, int ColorModel, int MaxProperties, int Position);

/// <summary>Decodes FUIF files completely; a file cut short is refused rather than shown as a preview.</summary>
/// <remarks>Converted from FUIF's encoding/encoding.cpp (Jon Sneyers; MIT).</remarks>
internal static class FuifDecoder {

  /// <summary>Reads FUIF's big-endian base-128 number.</summary>
  public static int ReadVarint(byte[] data, ref int position) {
    long result = 0;
    for (var i = 0; i < 10; ++i) {
      if (position >= data.Length)
        throw new InvalidDataException("FUIF data ends inside a number.");

      int b = data[position++];
      if (b < 128) {
        result += b;
        if (result > int.MaxValue)
          throw new InvalidDataException("FUIF number is out of range.");

        return (int)result;
      }

      result = (result + b - 128) << 7;
      if (result > int.MaxValue)
        throw new InvalidDataException("FUIF number is out of range.");
    }

    throw new InvalidDataException("FUIF number is too long.");
  }

  public static FuifHeader ReadHeader(byte[] data) {
    if (data.Length < 4)
      throw new InvalidDataException("Not a FUIF file.");

    bool animated;
    if (data.AsSpan(0, 4).SequenceEqual("FUAF"u8))
      animated = true;
    else if (data.AsSpan(0, 4).SequenceEqual("FUIF"u8))
      animated = false;
    else
      throw new InvalidDataException("Not a FUIF file.");

    var at = 4;
    var channels = ReadVarint(data, ref at) - '0';
    var bitDepth = ReadVarint(data, ref at) - '&';
    var width = ReadVarint(data, ref at) + 1;
    var height = ReadVarint(data, ref at) + 1;
    var frames = 1;
    if (animated) {
      frames = ReadVarint(data, ref at) + 2;
      ReadVarint(data, ref at); // frame rate denominator - 1
      if (ReadVarint(data, ref at) != 0)
        for (var i = 1; i < frames; ++i)
          ReadVarint(data, ref at);

      ReadVarint(data, ref at); // loops
    }

    var colorModel = ReadVarint(data, ref at);
    var maxProperties = ReadVarint(data, ref at);
    if (channels is < 1 or > 64)
      throw new InvalidDataException($"FUIF channel count {channels} is not supported.");

    // Samples are 16-bit signed in FUIF, so 15 bits is the deepest it can hold.
    if (bitDepth is < 1 or > 15)
      throw new InvalidDataException($"FUIF bit depth {bitDepth} is not supported.");

    if (width <= 0 || height <= 0 || frames <= 0 || height % frames != 0 && animated)
      throw new InvalidDataException("FUIF image size is invalid.");

    return new(animated, channels, bitDepth, width, height, frames, colorModel, Math.Min(maxProperties, 1 << 10), at);
  }

  public static (FuifHeader Header, FuifImage Image, string[] Transforms) Decode(byte[] data) {
    var header = ReadHeader(data);
    if ((long)header.Width * header.Height * header.Channels > FuifTransforms.MaxSamples)
      throw new InvalidDataException($"FUIF image {header.Width}x{header.Height} is too large to decode.");

    var image = new FuifImage(header.Width, header.Height, (1 << header.BitDepth) - 1, header.Channels, header.ColorModel) { Frames = header.Frames };
    var at = header.Position;
    for (var s = 0; s < 5; ++s)
      ReadVarint(data, ref at); // truncation offsets for previews

    var count = ReadVarint(data, ref at);
    if (count > 256)
      throw new InvalidDataException("FUIF lists too many transforms.");

    var names = new string[count];
    for (var i = 0; i < count; ++i) {
      var idAndCount = ReadVarint(data, ref at);
      var t = new FuifTransform(idAndCount & 0xF);
      if (t.HasParameters) {
        var n = idAndCount >> 4;
        if (n > data.Length - at)
          throw new InvalidDataException("FUIF transform parameters run past the end.");

        for (var j = 0; j < n; ++j)
          t.Parameters.Add(ReadVarint(data, ref at));
      }

      names[i] = FuifTransforms.Name(t.Id);
      FuifTransforms.MetaApply(t, image);
      image.Transforms.Add(t);
    }

    var channels = image.Channels.Count;
    for (var i = 0; i < channels; ++i) {
      if (image.Channels[i].Width == 0 || image.Channels[i].Height == 0)
        continue;

      at = _DecodeGroup(data, at, ref i, image, header.MaxProperties);
      if (i == 0 && image.Transforms.Count > 0 && image.Transforms[^1] is { Id: FuifTransform.Permute, Parameters.Count: 0 })
        FuifTransforms.PermuteMeta(image);
    }

    FuifTransforms.Undo(image);
    return (header, image, names);
  }

  private static int _DecodeGroup(byte[] data, int at, ref int begin, FuifImage image, int maxProperties) {
    var first = ReadVarint(data, ref at);
    var end = begin + (first >> 4);
    var compress = (first & 1) != 0;
    var predictor = (first & 14) >> 1;
    var globalMin = 1 - ReadVarint(data, ref at);
    if (globalMin == 1)
      globalMin = ReadVarint(data, ref at);

    var globalMax = globalMin + ReadVarint(data, ref at);
    if (end >= image.Channels.Count || end < begin)
      throw new InvalidDataException("FUIF channel group names channels that do not exist.");

    var firstReal = begin;
    for (var i = begin; i <= end; ++i) {
      var ch = image.Channels[i];
      if (ch.Width * ch.Height <= 0)
        continue;

      ch.MinValue = globalMin;
      ch.MaxValue = globalMax;
      if (end > begin && globalMin < globalMax) {
        ch.MinValue += ReadVarint(data, ref at);
        ch.MaxValue = ch.MinValue + ReadVarint(data, ref at);
      }

      if (ch.MinValue < -short.MaxValue || ch.MaxValue > short.MaxValue || ch.MinValue > ch.MaxValue)
        throw new InvalidDataException("FUIF channel range is out of bounds.");

      if (ch.MinValue == ch.MaxValue) {
        ch.Data = new short[ch.Width * ch.Height];
        Array.Fill(ch.Data, (short)ch.MinValue);
        ++firstReal;
      }

      if (ch.MinValue == 0 && ch.MaxValue == 0)
        continue;

      ch.Quantization = ReadVarint(data, ref at);
      if (compress && _BitsNeeded(ch.MinValue, ch.MaxValue, predictor) > FuifSymbolChances.Bits)
        throw new InvalidDataException("FUIF channel needs more bits than the format codes.");
    }

    if (firstReal > end) {
      begin = end;
      return at;
    }

    var ranges = FuifManiac.PropertyRanges(image, begin, end, maxProperties);
    var predictability = 2048;
    if (predictor == 0 && compress) {
      var rounded = ReadVarint(data, ref at);
      if (rounded is < 1 or > 127)
        throw new InvalidDataException("FUIF zero chance is invalid.");

      predictability = rounded * 32;
    }

    var rac = new FuifRangeDecoder(data, at);
    if (!compress) {
      for (var i = begin; i <= end; ++i) {
        var ch = image.Channels[i];
        if (ch.MinValue == ch.MaxValue)
          continue;

        ch.SetZero();
        ch.Resize();
        for (var p = 0; p < ch.Data.Length; ++p)
          ch.Data[p] = (short)FuifSymbolCoder.ReadUniform(rac, ch.MinValue, ch.MaxValue - ch.MinValue);
      }

      begin = end;
      return rac.Position;
    }

    var tree = FuifManiac.ReadTree(rac, ranges);
    var leaves = new FuifSymbolChances[FuifManiac.NumberLeaves(tree)];
    for (var i = 0; i < leaves.Length; ++i)
      leaves[i] = new(predictability);

    var properties = new int[ranges.Length];
    var referenceCount = ranges.Length - FuifManiac.NonReferenceProperties;
    for (var i = begin; i <= end; ++i) {
      var ch = image.Channels[i];
      if (ch.MinValue == ch.MaxValue)
        continue;

      ch.SetZero();
      ch.Resize();
      var references = new int[ch.Width, Math.Max(referenceCount, 1)];
      for (var y = 0; y < ch.Height; ++y) {
        FuifManiac.PrecomputeReferences(ch, y, image, begin, maxProperties, references);
        for (var x = 0; x < ch.Width; ++x) {
          for (var r = 0; r < referenceCount; ++r)
            properties[r] = references[x, r];

          var guess = FuifManiac.Predict(properties, ch, x, y, predictor, referenceCount);
          var ctx = leaves[FuifManiac.FindLeaf(tree, properties)];
          var diff = FuifSymbolCoder.Read(rac, FuifManiac.PixelTable, ctx, ch.MinValue - guess, ch.MaxValue - guess);
          ch.Data[y * ch.Width + x] = (short)(diff + guess);
        }
      }
    }

    begin = end;
    return rac.Position;
  }

  /// <summary>The magnitude bits a channel's residuals can need with this predictor.</summary>
  internal static int _BitsNeeded(int min, int max, int predictor) {
    long amax = Math.Max(Math.Abs((long)max), -(long)min);
    if (predictor > 0)
      amax = Math.Max(amax, (long)max - min);

    return amax == 0 ? 1 : 64 - (int)ulong.LeadingZeroCount((ulong)amax);
  }
}
