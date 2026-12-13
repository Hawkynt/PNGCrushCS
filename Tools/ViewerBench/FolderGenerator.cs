using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FileFormat.Core;
using FileFormat.Jpeg;
using Hawkynt.FileFormats.Images;

namespace ViewerBench;

/// <summary>Writes a folder that looks like somebody's picture folder rather than like a test fixture.</summary>
/// <remarks>
/// <para>
/// The mix is what decides whether a measurement means anything. A folder of small PNGs makes every
/// viewer look fast; what holds a viewer up is a camera's output — twelve to twenty-four megapixel
/// JPEGs, most with an embedded preview and an orientation tag, some progressive — next to the odd
/// screenshot, animation, scan and broken download. The proportions here follow that.
/// </para>
/// <para>
/// Everything is derived from the seed, so two runs produce byte-identical folders and a timing
/// taken before a change is comparable with one taken after it. The big JPEGs are encoded once per
/// size and style and then written under many names with different EXIF blocks spliced in, which is
/// what keeps generating a thousand-file folder in the region of a minute instead of an hour.
/// </para>
/// </remarks>
internal static class FolderGenerator {

  /// <summary>The camera resolutions the JPEG share is spread over: 12, 16, 20 and 24 megapixels.</summary>
  private static readonly (int Width, int Height)[] _CameraSizes = [(4000, 3000), (4608, 3456), (5472, 3648), (6000, 4000)];

  /// <summary>Formats that make up the "exotic" share, when the registry can write them.</summary>
  private static readonly string[] _ExoticFormats = [
    "Tga", "Pcx", "Tiff", "Qoi", "Ico", "Psd", "Sgi", "Ppm", "Pgm", "Xpm", "Xbm", "Ras", "Wbmp", "Dds",
    "Hdr", "Pfm", "Farbfeld", "Jpeg2000", "JpegXl", "Exr", "Ilbm", "Degas", "Neochrome", "Koala", "Pi",
    "Msp", "Cut", "Mac", "Img", "Fits",
  ];

  /// <summary>Generates the mixed folder: about <paramref name="count"/> files.</summary>
  internal static void Mixed(DirectoryInfo target, int count, int seed, Action<string>? log = null) {
    target.Create();
    var random = new Random(seed);

    // Proportions of a real folder: mostly camera JPEGs, then PNGs, then the rest.
    var jpegs = count * 40 / 100;
    var pngs = count * 20 / 100;
    var gifs = count * 8 / 100;
    var bmps = count * 7 / 100;
    var webps = count * 5 / 100;
    var broken = count * 4 / 100;
    var exotic = count - jpegs - pngs - gifs - bmps - webps - broken;

    log?.Invoke($"Encoding camera JPEG masters ({_CameraSizes.Length * 2} pictures up to 24 MP)…");
    var masters = new List<CameraMaster>();
    Parallel.ForEach(
      Enumerable.Range(0, _CameraSizes.Length * 2),
      new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
      i => {
        var (width, height) = _CameraSizes[i % _CameraSizes.Length];
        var progressive = i >= _CameraSizes.Length;
        var master = CameraMaster.Create(width, height, seed + i, progressive);
        lock (masters)
          masters.Add(master);
      });

    masters.Sort((a, b) => a.Seed.CompareTo(b.Seed));

    // Named so the camera pictures list first, the way a camera's own folder does: the first screen
    // a person waits for is then the expensive one, not a row of small GIFs.
    var names = new List<(string Name, Func<byte[]> Bytes)>();
    for (var i = 0; i < jpegs; ++i) {
      var master = masters[random.Next(masters.Count)];

      // Three out of four carry EXIF the way a camera writes it: an orientation tag and a 160x120
      // preview. The rest are what an editor or a web download leaves: bare JFIF.
      var exif = random.Next(4) != 0;
      var orientation = exif ? _PickOrientation(random) : (ushort)1;
      names.Add(($"DSC_{1000 + i:D4}.jpg", () => exif ? master.WithExif(orientation) : master.Bytes));
    }

    for (var i = 0; i < pngs; ++i) {
      var local = seed * 31 + i;
      var kind = i % 4;
      names.Add(($"screenshot_{i:D4}.png", () => _Png(local, kind)));
    }

    for (var i = 0; i < gifs; ++i) {
      var local = seed * 37 + i;
      var animated = i % 4 == 0;
      names.Add(($"loop_{i:D3}.gif", () => _Gif(local, animated)));
    }

    for (var i = 0; i < bmps; ++i) {
      var local = seed * 41 + i;
      names.Add(($"scan_{i:D3}.bmp", () => _Encode(Photo.Create(1600 + local % 5 * 200, 1200 + local % 3 * 150, local), ImageFormat.Bmp)));
    }

    for (var i = 0; i < webps; ++i) {
      var local = seed * 43 + i;
      names.Add(($"web_{i:D3}.webp", () => _Encode(Photo.Create(1280, 960, local), ImageFormat.WebP)));
    }

    var exoticFormats = _WritableExotics();
    for (var i = 0; i < exotic; ++i) {
      var format = exoticFormats[i % exoticFormats.Count];
      var local = seed * 47 + i;
      var extension = FormatRegistry.PrimaryExtension(format);
      names.Add(($"retro_{i:D3}{extension}", () => _Encode(Photo.Create(320, 200, local), format)));
    }

    // A real folder has broken files in it; a viewer must show an error tile and move on, not hang.
    for (var i = 0; i < broken; ++i) {
      var local = seed * 53 + i;
      var master = masters[local % masters.Count];
      names.Add((i % 5) switch {
        0 => ($"truncated_{i:D3}.jpg", () => master.Bytes.AsSpan(0, master.Bytes.Length / 3).ToArray()),
        1 => ($"truncated_{i:D3}.png", () => { var png = _Png(local, 0); return png.AsSpan(0, png.Length / 2).ToArray(); }),
        2 => ($"empty_{i:D3}.png", () => []),
        3 => ($"garbage_{i:D3}.jpg", () => { var junk = new byte[4096 + local % 4096]; new Random(local).NextBytes(junk); return junk; }),
        _ => ($"headeronly_{i:D3}.jpg", () => master.Bytes.AsSpan(0, Math.Min(master.Bytes.Length, 700)).ToArray()),
      });
    }

    log?.Invoke($"Writing {names.Count} files to {target.FullName}…");
    Parallel.ForEach(
      names,
      new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
      entry => File.WriteAllBytes(Path.Combine(target.FullName, entry.Name), entry.Bytes()));
  }

  /// <summary>Generates <paramref name="count"/> small files, for timing the listing of a huge folder.</summary>
  /// <remarks>
  /// Small on purpose: what a ten-thousand-file folder tests is whether opening it waits for every
  /// file, and small pictures keep generating it fast. A tenth carry an extension no reader claims,
  /// which is the case that costs the listing a header read each.
  /// </remarks>
  internal static void Huge(DirectoryInfo target, int count, int seed, Action<string>? log = null) {
    target.Create();
    var jpeg = _Encode(Photo.Create(320, 240, seed), ImageFormat.Jpeg);
    var png = _Encode(Photo.Create(320, 240, seed + 1), ImageFormat.Png);
    var bmp = _Encode(Photo.Create(160, 120, seed + 2), ImageFormat.Bmp);
    log?.Invoke($"Writing {count} files to {target.FullName}…");
    Parallel.For(0, count, i => {
      var (extension, bytes) = (i % 10) switch {
        < 5 => (".jpg", jpeg),
        < 8 => (".png", png),
        8 => (".bmp", bmp),
        _ => (".dat", png),
      };
      File.WriteAllBytes(Path.Combine(target.FullName, $"photo_{i:D5}{extension}"), bytes);
    });
  }

  private static ushort _PickOrientation(Random random) => random.Next(8) switch {
    0 => 6,
    1 => 8,
    2 => 3,
    _ => 1,
  };

  private static byte[] _Encode(RawImage image, ImageFormat format)
    => FormatRegistry.Write(image, format) ?? throw new InvalidOperationException($"{format} refused the picture.");

  private static byte[] _Png(int seed, int kind) => kind switch {
    0 => _Encode(Photo.Create(1920, 1080, seed), ImageFormat.Png),
    1 => _Encode(Photo.Create(2560, 1440, seed, alpha: true), ImageFormat.Png),
    2 => _Encode(Photo.Create(3264, 2448, seed), ImageFormat.Png),
    _ => _Encode(Photo.Create(800, 600, seed), ImageFormat.Png),
  };

  private static byte[] _Gif(int seed, bool animated) {
    var frame = Photo.Create(640, 480, seed);
    if (!animated)
      return _Encode(frame, ImageFormat.Gif);

    // The registry writes one frame; an animation is several, so each frame is quantised by the
    // registry's own writer and the frames are then stitched into one file, each keeping its own
    // palette as a local colour table.
    var frames = new List<FileFormat.Gif.Frame>();
    for (var f = 0; f < 6; ++f) {
      var single = FileFormat.Gif.Reader.FromBytes(_Encode(Photo.Create(320, 240, seed * 7 + f), ImageFormat.Gif));
      var only = single.Frames[0];
      frames.Add(new() {
        Left = 0, Top = 0, Width = only.Width, Height = only.Height,
        LocalColorTable = only.LocalColorTable ?? single.GlobalColorTable,
        PixelData = only.PixelData,
        Delay = TimeSpan.FromMilliseconds(100),
      });
    }

    var file = new FileFormat.Gif.GifFile("89a", new(320, 240), null, FileFormat.Gif.LoopCount.LoopForever, 0, frames);
    return FileFormat.Gif.Writer.ToBytes(file);
  }

  private static List<ImageFormat> _WritableExotics() {
    var probe = Photo.Create(64, 48, 1);
    var result = new List<ImageFormat>();
    foreach (var name in _ExoticFormats) {
      if (!Enum.TryParse<ImageFormat>(name, out var format))
        continue;

      var entry = FormatRegistry.GetEntry(format);
      if (entry is not { SupportsRead: true, SupportsWrite: true })
        continue;

      try {
        if (FormatRegistry.Write(probe, format) is { Length: > 0 } bytes && FormatRegistry.Read(bytes) != null)
          result.Add(format);
      } catch {
        // A writer that cannot take an ordinary RGB picture is not one this folder can use.
      }
    }

    return result.Count > 0 ? result : [ImageFormat.Tga];
  }

  /// <summary>One encoded camera picture and the preview a camera would embed for it.</summary>
  private sealed class CameraMaster {

    internal required int Seed { get; init; }
    internal required byte[] Bytes { get; init; }
    internal required byte[] Preview { get; init; }

    internal static CameraMaster Create(int width, int height, int seed, bool progressive) {
      var photo = Photo.Create(width, height, seed);
      var rgb = photo.PixelData;
      var bytes = JpegWriter.LossyEncode(
        rgb, width, height, 92,
        progressive ? JpegMode.Progressive : JpegMode.Baseline,
        JpegSubsampling.Chroma420, optimizeHuffman: true, isGrayscale: false);

      var preview = Photo.Downscale(photo, 160, 120);
      var previewBytes = JpegWriter.LossyEncode(
        preview.PixelData, preview.Width, preview.Height, 80,
        JpegMode.Baseline, JpegSubsampling.Chroma420, optimizeHuffman: true, isGrayscale: false);

      return new() { Seed = seed, Bytes = bytes, Preview = previewBytes };
    }

    /// <summary>The picture with an APP1 EXIF block after SOI: orientation plus the IFD1 preview.</summary>
    internal byte[] WithExif(ushort orientation) {
      var tiff = Exif.Build(orientation, this.Preview);
      var segmentLength = 2 + 6 + tiff.Length;
      var result = new byte[this.Bytes.Length + 2 + segmentLength];
      result[0] = 0xFF;
      result[1] = 0xD8;
      result[2] = 0xFF;
      result[3] = 0xE1;
      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)segmentLength);
      "Exif\0\0"u8.CopyTo(result.AsSpan(6));
      tiff.CopyTo(result.AsSpan(12));
      this.Bytes.AsSpan(2).CopyTo(result.AsSpan(12 + tiff.Length));
      return result;
    }
  }

  /// <summary>The smallest EXIF block a camera writes that a viewer cares about.</summary>
  private static class Exif {

    /// <summary>A little-endian TIFF header, IFD0 holding the orientation, IFD1 pointing at a JPEG preview.</summary>
    internal static byte[] Build(ushort orientation, byte[] preview) {
      const int ifd0Offset = 8;
      const int ifd0Size = 2 + 1 * 12 + 4;
      const int ifd1Offset = ifd0Offset + ifd0Size;
      const int ifd1Size = 2 + 3 * 12 + 4;
      const int previewOffset = ifd1Offset + ifd1Size;

      var tiff = new byte[previewOffset + preview.Length];
      var span = tiff.AsSpan();
      "II"u8.CopyTo(span);
      BinaryPrimitives.WriteUInt16LittleEndian(span[2..], 42);
      BinaryPrimitives.WriteUInt32LittleEndian(span[4..], ifd0Offset);

      BinaryPrimitives.WriteUInt16LittleEndian(span[ifd0Offset..], 1);
      _Entry(span[(ifd0Offset + 2)..], 0x0112, 3, 1, orientation);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(ifd0Offset + 14)..], ifd1Offset);

      BinaryPrimitives.WriteUInt16LittleEndian(span[ifd1Offset..], 3);
      _Entry(span[(ifd1Offset + 2)..], 0x0103, 3, 1, 6);
      _Entry(span[(ifd1Offset + 14)..], 0x0201, 4, 1, previewOffset);
      _Entry(span[(ifd1Offset + 26)..], 0x0202, 4, 1, (uint)preview.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(ifd1Offset + 38)..], 0);

      preview.CopyTo(span[previewOffset..]);
      return tiff;
    }

    private static void _Entry(Span<byte> at, ushort tag, ushort type, uint count, uint value) {
      BinaryPrimitives.WriteUInt16LittleEndian(at, tag);
      BinaryPrimitives.WriteUInt16LittleEndian(at[2..], type);
      BinaryPrimitives.WriteUInt32LittleEndian(at[4..], count);
      if (type == 3)
        BinaryPrimitives.WriteUInt16LittleEndian(at[8..], (ushort)value);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(at[8..], value);
    }
  }
}
