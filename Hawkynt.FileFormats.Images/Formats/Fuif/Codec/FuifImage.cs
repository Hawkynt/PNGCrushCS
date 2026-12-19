using System;
using System.Collections.Generic;

namespace FileFormat.Fuif.Codec;

/// <summary>One channel of samples; transforms change the number, sizes and meaning of channels.</summary>
/// <remarks>
/// Converted from FUIF's image/image.h (Jon Sneyers; MIT). Samples are 16-bit as in FUIF's default
/// build, and reads or writes past the end hit the channel's "zero" value, as there.
/// </remarks>
internal sealed class FuifChannel {

  public short[] Data = [];
  public int Width;
  public int Height;
  public int MinValue;
  public int MaxValue;

  /// <summary>Zero if it is a valid value, else the valid value nearest to it.</summary>
  public short Zero;

  public int Quantization = 1;
  public int HShift;
  public int VShift;
  public int HCShift;
  public int VCShift;
  public int Component = -1;

  public FuifChannel() { }

  public FuifChannel(int width, int height, int minValue, int maxValue, int quantization = 1, int hshift = 0, int vshift = 0, int hcshift = 0, int vcshift = 0) {
    this.Width = width;
    this.Height = height;
    this.MinValue = minValue;
    this.MaxValue = maxValue;
    this.Quantization = quantization;
    this.HShift = hshift;
    this.VShift = vshift;
    this.HCShift = hcshift;
    this.VCShift = vcshift;
    this.Data = new short[checked(width * height)];
    this.SetZero();
  }

  public FuifChannel Clone() {
    var copy = (FuifChannel)this.MemberwiseClone();
    copy.Data = (short[])this.Data.Clone();
    return copy;
  }

  public void SetZero() => this.Zero = (short)(this.MinValue > 0 ? this.MinValue : this.MaxValue < 0 ? this.MaxValue : 0);

  /// <summary>Sizes the data to the dimensions, keeping what is there and filling with zero.</summary>
  public void Resize() {
    var size = checked(this.Width * this.Height);
    if (this.Data.Length == size)
      return;

    var old = this.Data;
    this.Data = new short[size];
    Array.Copy(old, this.Data, Math.Min(old.Length, size));
    if (old.Length < size)
      Array.Fill(this.Data, this.Zero, old.Length, size - old.Length);
  }

  public short this[int row, int column] {
    get {
      var at = row * this.Width + column;
      return (uint)at < (uint)this.Data.Length ? this.Data[at] : this.Zero;
    }
    set {
      var at = row * this.Width + column;
      if ((uint)at < (uint)this.Data.Length)
        this.Data[at] = value;
      else
        this.Zero = value;
    }
  }

  public void ActualMinMax() {
    int min = short.MaxValue, max = -short.MaxValue;
    foreach (var v in this.Data) {
      if (v < min) min = v;
      if (v > max) max = v;
    }

    this.MinValue = min;
    this.MaxValue = max;
  }
}

/// <summary>A transform recorded in the file, undone in reverse order after decoding.</summary>
internal sealed class FuifTransform(int id) {
  public const int YCbCr = 0;
  public const int YCoCg = 1;
  public const int ChromaSubsample = 3;
  public const int Dct = 4;
  public const int Quantize = 5;
  public const int Palette = 6;
  public const int Squeeze = 7;
  public const int Match = 8;
  public const int Permute = 9;
  public const int Approximate = 10;

  public int Id { get; } = id;
  public List<int> Parameters { get; } = [];

  public bool HasParameters => this.Id is ChromaSubsample or Palette or Squeeze or Dct or Match or Permute or Approximate;
}

/// <summary>The channels of a picture under its transforms.</summary>
/// <remarks>Converted from FUIF's image/image.h and image.cpp (Jon Sneyers; MIT).</remarks>
internal sealed class FuifImage {

  public List<FuifChannel> Channels = [];
  public readonly List<FuifTransform> Transforms = [];
  public int Width;
  public int Height;
  public int MinValue;
  public int MaxValue;
  public int NbChannels;
  public int RealNbChannels;
  public int NbMetaChannels;
  public int ColorModel;
  public int Frames = 1;
  public bool Error;

  public FuifImage(int width, int height, int maxValue, int channels, int colorModel) {
    this.Width = width;
    this.Height = height;
    this.MaxValue = maxValue;
    this.NbChannels = channels;
    this.RealNbChannels = channels;
    this.ColorModel = colorModel;
    for (var i = 0; i < channels; ++i)
      this.Channels.Add(new(width, height, 0, maxValue) { Component = i });
  }
}
