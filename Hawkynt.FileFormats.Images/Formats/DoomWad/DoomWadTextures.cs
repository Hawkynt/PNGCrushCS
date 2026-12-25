using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using FileFormat.DoomPicture;
using FileFormat.Wad;

namespace FileFormat.DoomWad;

/// <summary>The composite wall textures of <c>TEXTURE1</c>/<c>TEXTURE2</c>, put together from the patches <c>PNAMES</c> lists.</summary>
/// <remarks>
/// A texture lump is a count, that many offsets, and at each offset a texture: an 8-byte name, a
/// 4-byte flag word, width and height (s16), in Doom's layout a 4-byte column directory, then the
/// patch count (s16) and per patch its origin x and y (s16), its number in <c>PNAMES</c> (s16) and in
/// Doom's layout two more unused s16 (step direction, colour map). Strife leaves the column directory
/// and the two unused words out; the layout whose entry sizes fit the offsets is taken. Patches are
/// drawn in order, each over the ones before it, clipped to the texture; texels no patch covers stay
/// transparent. <c>PNAMES</c> is a count and that many 8-byte names; a name means the last lump of
/// that name in the WAD, as in the engine's lump lookup.
/// </remarks>
internal static class DoomWadTextures {

  /// <summary>The largest side accepted, well above any texture the engines draw.</summary>
  public const int MaxSide = 4096;

  private readonly record struct Layout(int PatchCountAt, int PatchesAt, int PatchSize);

  private static readonly Layout _Doom = new(20, 22, 10);
  private static readonly Layout _Strife = new(16, 18, 6);

  /// <summary>Every texture of every <c>TEXTURE1</c> and <c>TEXTURE2</c> lump, in lump and entry order.</summary>
  public static IEnumerable<DoomWadImage> Find(IReadOnlyList<WadLump> lumps) {
    for (var i = 0; i < lumps.Count; ++i) {
      var name = lumps[i].Name;
      if (!name.Equals("TEXTURE1", StringComparison.OrdinalIgnoreCase) && !name.Equals("TEXTURE2", StringComparison.OrdinalIgnoreCase))
        continue;

      var data = lumps[i].Data;
      if (_Offsets(data) is not { } offsets)
        continue;

      var layout = _Pick(data, offsets);
      for (var e = 0; e < offsets.Length; ++e)
        if (_Entry(data, offsets[e], layout) is { } entry)
          yield return new(i, entry.Name, DoomWadImageKind.Texture, entry.Width, entry.Height, e);
    }
  }

  /// <summary>Draws the texture: the patches in order over a transparent canvas.</summary>
  public static DoomPictureFile Compose(IReadOnlyList<WadLump> lumps, DoomWadImage image) {
    var data = lumps[image.LumpIndex].Data;
    var offsets = _Offsets(data) ?? throw new System.IO.InvalidDataException("The texture lump has no valid offset table.");
    var layout = _Pick(data, offsets);
    var entry = _Entry(data, offsets[image.Entry], layout) ?? throw new System.IO.InvalidDataException($"Texture {image.Entry} does not fit its lump.");
    int width = entry.Width, height = entry.Height;
    var pixels = new byte[width * height];
    var opaque = new bool[width * height];

    var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < lumps.Count; ++i)
      byName[lumps[i].Name] = i;

    var names = _PatchNames(lumps, byName);
    var cache = new Dictionary<int, DoomPictureFile?>();
    for (var p = 0; p < entry.PatchCount; ++p) {
      var at = offsets[image.Entry] + layout.PatchesAt + p * layout.PatchSize;
      var originX = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at));
      var originY = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at + 2));
      var number = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at + 4));
      if (number < 0 || number >= names.Count || !byName.TryGetValue(names[number], out var lump))
        continue;

      if (!cache.TryGetValue(lump, out var patch))
        cache[lump] = patch = DoomPictureReader.IsValid(lumps[lump].Data) ? DoomPictureReader.FromSpan(lumps[lump].Data) : null;

      if (patch is not { } picture)
        continue;

      for (var y = Math.Max(0, -originY); y < picture.Height && originY + y < height; ++y)
      for (var x = Math.Max(0, -originX); x < picture.Width && originX + x < width; ++x) {
        var source = y * picture.Width + x;
        if (!picture.Opaque[source])
          continue;

        var target = (originY + y) * width + originX + x;
        pixels[target] = picture.Pixels[source];
        opaque[target] = true;
      }
    }

    return new() { Width = width, Height = height, Pixels = pixels, Opaque = opaque };
  }

  private static List<string> _PatchNames(IReadOnlyList<WadLump> lumps, Dictionary<string, int> byName) {
    var names = new List<string>();
    if (!byName.TryGetValue("PNAMES", out var index))
      return names;

    var data = lumps[index].Data;
    if (data.Length < 4)
      return names;

    var count = BinaryPrimitives.ReadInt32LittleEndian(data);
    for (var i = 0; i < count && 4 + (i + 1) * 8L <= data.Length; ++i)
      names.Add(_Name(data.AsSpan(4 + i * 8, 8)));

    return names;
  }

  private static int[]? _Offsets(byte[] data) {
    if (data.Length < 4)
      return null;

    var count = BinaryPrimitives.ReadInt32LittleEndian(data);
    if (count < 0 || 4 + count * 4L > data.Length)
      return null;

    var offsets = new int[count];
    for (var i = 0; i < count; ++i)
      offsets[i] = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4 + i * 4));

    return offsets;
  }

  // The layout under which more entries end exactly where the next one (by position) starts or the lump ends; Doom's on a tie.
  private static Layout _Pick(byte[] data, int[] offsets) {
    var sorted = (int[])offsets.Clone();
    Array.Sort(sorted);
    int doom = 0, strife = 0;
    for (var i = 0; i < sorted.Length; ++i) {
      var next = i + 1 < sorted.Length ? sorted[i + 1] : data.Length;
      if (_End(data, sorted[i], _Doom) == next)
        ++doom;

      if (_End(data, sorted[i], _Strife) == next)
        ++strife;
    }

    return strife > doom ? _Strife : _Doom;
  }

  private static long _End(byte[] data, int offset, Layout layout) {
    if (offset < 0 || offset + (long)layout.PatchesAt > data.Length)
      return -1;

    var count = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + layout.PatchCountAt));
    return count < 0 ? -1 : offset + (long)layout.PatchesAt + count * layout.PatchSize;
  }

  private static (string Name, int Width, int Height, int PatchCount)? _Entry(byte[] data, int offset, Layout layout) {
    var end = _End(data, offset, layout);
    if (end < 0 || end > data.Length)
      return null;

    var width = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + 12));
    var height = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + 14));
    if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
      return null;

    return (_Name(data.AsSpan(offset, 8)), width, height, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + layout.PatchCountAt)));
  }

  private static string _Name(ReadOnlySpan<byte> raw) {
    var end = raw.IndexOf((byte)0);
    return Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]).ToUpperInvariant();
  }
}
