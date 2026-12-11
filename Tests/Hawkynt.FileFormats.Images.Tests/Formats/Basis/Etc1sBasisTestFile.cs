using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace FileFormat.Basis.Tests;

/// <summary>
/// Just enough of the <c>.basis</c> container (transcoder/basisu_file_headers.h: the packed 77-byte
/// header and 23-byte slice descriptors) to hand an ETC1S file's codebooks, tables and slices to
/// <see cref="BasisEtc1sCodec"/>,.
/// </summary>
internal sealed class Etc1sBasisTestFile {

  internal const int HeaderSize = 77;
  internal const int SliceDescSize = 23;
  internal const int TexTypeVideoFrames = 3;
  internal const int SliceFlagHasAlpha = 1;
  internal const int SliceFlagIsIFrame = 2;

  internal readonly record struct Slice(int ImageIndex, int LevelIndex, int Flags, int OrigWidth, int OrigHeight, int BlocksX, int BlocksY, byte[] Data) {
    public bool IsAlpha => (this.Flags & SliceFlagHasAlpha) != 0;
  }

  public int TexType { get; private init; }
  public int EndpointCount { get; private init; }
  public byte[] EndpointCodebook { get; private init; } = [];
  public int SelectorCount { get; private init; }
  public byte[] SelectorCodebook { get; private init; } = [];
  public byte[] Tables { get; private init; } = [];
  public List<Slice> Slices { get; } = [];

  public bool IsVideo => this.TexType == TexTypeVideoFrames;

  internal static string FixturePath(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Basis", name);

  public static Etc1sBasisTestFile Load(string fixtureName) => Parse(File.ReadAllBytes(FixturePath(fixtureName)));

  public static Etc1sBasisTestFile Parse(byte[] data) {
    static int U(byte[] d, int offset, int size) {
      var v = 0;
      for (var i = size - 1; i >= 0; --i)
        v = (v << 8) | d[offset + i];
      return v;
    }

    Assert.That(U(data, 0, 2), Is.EqualTo(('B' << 8) | 's'), "basis signature");
    Assert.That(U(data, 20, 1), Is.EqualTo(0), "tex format must be ETC1S");

    var file = new Etc1sBasisTestFile {
      TexType = U(data, 23, 1),
      EndpointCount = U(data, 39, 2),
      EndpointCodebook = data.AsSpan(U(data, 41, 4), U(data, 45, 3)).ToArray(),
      SelectorCount = U(data, 48, 2),
      SelectorCodebook = data.AsSpan(U(data, 50, 4), U(data, 54, 3)).ToArray(),
      Tables = data.AsSpan(U(data, 57, 4), U(data, 61, 4)).ToArray(),
    };

    var totalSlices = U(data, 14, 3);
    var sliceDescOffset = U(data, 65, 4);
    for (var i = 0; i < totalSlices; ++i) {
      var o = sliceDescOffset + i * SliceDescSize;
      file.Slices.Add(new(
        U(data, o, 3), U(data, o + 3, 1), U(data, o + 4, 1),
        U(data, o + 5, 2), U(data, o + 7, 2), U(data, o + 9, 2), U(data, o + 11, 2),
        data.AsSpan(U(data, o + 13, 4), U(data, o + 17, 4)).ToArray()));
    }

    return file;
  }

  /// <summary>
  /// Decodes every slice the way basisu's <c>cTFRGBA32</c> transcode does and returns one cropped RGBA
  /// picture per (image, level). Video keeps one replenishment state per (level, alpha).
  /// </summary>
  public Dictionary<(int Image, int Level), byte[]> DecodeAll(BasisEtc1sCodec codec) {
    var padded = new Dictionary<(int, int), (byte[] Rgba, Slice Slice)>();
    var states = new Dictionary<(int, bool), BasisEtc1sFrameState>();

    foreach (var slice in this.Slices) {
      var key = (slice.ImageIndex, slice.LevelIndex);
      if (!padded.TryGetValue(key, out var entry)) {
        entry = (new byte[slice.BlocksX * slice.BlocksY * 64], slice);
        padded[key] = entry;
      }

      BasisEtc1sFrameState? state = null;
      if (this.IsVideo && !states.TryGetValue((slice.LevelIndex, slice.IsAlpha), out state)) {
        state = new BasisEtc1sFrameState();
        states[(slice.LevelIndex, slice.IsAlpha)] = state;
      }

      codec.DecodeSlice(slice.Data, slice.BlocksX, slice.BlocksY, entry.Rgba, slice.IsAlpha, state);
    }

    var result = new Dictionary<(int, int), byte[]>();
    foreach (var (key, (rgba, slice)) in padded)
      result[key] = Crop(rgba, slice.BlocksX * 4, slice.OrigWidth, slice.OrigHeight);
    return result;
  }

  public static byte[] Crop(byte[] rgba, int paddedWidth, int width, int height) {
    var result = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      rgba.AsSpan(y * paddedWidth * 4, width * 4).CopyTo(result.AsSpan(y * width * 4));
    return result;
  }
}
