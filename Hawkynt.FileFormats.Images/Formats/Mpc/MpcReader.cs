using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Mpc;

/// <summary>Reads Magick Persistent Cache pairs: the <c>.mpc</c> header and the <c>.cache</c> beside it.</summary>
public static class MpcReader {

  /// <summary>The extension of the pixel cache, which ImageMagick puts in place of the header's.</summary>
  public const string CacheExtension = ".cache";

  /// <summary>Where the next image's pixels start: <c>PersistPixelCache</c> rounds each image up to the page size, always adding at least one byte.</summary>
  /// <remarks><c>GetMagickPageSize</c> on x86-64 Linux and Windows; a host with larger pages lays out multi-image caches differently.</remarks>
  public const int PageSize = 4096;

  /// <summary>The most channels a pixel may hold, ImageMagick's <c>MaxPixelChannels</c>.</summary>
  private const int _MaxChannels = 64;

  public static MpcFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MPC header not found.", file.FullName);

    var cache = Path.ChangeExtension(file.FullName, CacheExtension);
    if (!File.Exists(cache))
      throw new FileNotFoundException("An MPC header is read with the pixel cache ImageMagick writes beside it, and there is none.", cache);

    return FromSpan(File.ReadAllBytes(file.FullName), File.ReadAllBytes(cache));
  }

  public static MpcFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return FromBytes(StreamBytes.ReadAll(stream));
  }

  public static MpcFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a header on its own, which is not enough for a picture.</summary>
  /// <exception cref="InvalidDataException">Always, once the header is found to be one: the pixels are in the <c>.cache</c>, which these bytes do not include.</exception>
  public static MpcFile FromSpan(ReadOnlySpan<byte> data) {
    _ = _Headers(data, out _);
    throw new InvalidDataException("An MPC header keeps its pixels in a .cache file beside it; read it by file name, or hand both to FromSpan(header, cache).");
  }

  /// <summary>Reads a header and its pixel cache.</summary>
  /// <remarks>
  /// The header is <c>coders/mpc.c</c>'s: <c>key=value</c> pairs separated by white space, a value in
  /// braces when it holds white space, ended by <c>:</c> and one further byte. A colour map follows
  /// at the build's quantum depth, big-endian. Each image's pixels lie in the cache at the next page
  /// boundary after the last, every pixel its channels interleaved in the build's native sample type;
  /// see <see cref="MpcProfile"/>. Montage directories and profiles are stepped over.
  /// </remarks>
  public static MpcFile FromSpan(ReadOnlySpan<byte> header, ReadOnlySpan<byte> cache) {
    var headers = _Headers(header, out var profile);
    var images = new List<MpcImage>(headers.Count);
    var offset = 0L;
    foreach (var parsed in headers) {
      var pixels = (long)parsed.Width * parsed.Height;
      if (pixels > cache.Length)
        throw new InvalidDataException($"A {parsed.Width} x {parsed.Height} MPC image needs more pixel cache than the {cache.Length} bytes there are.");

      var length = pixels * parsed.Channels * profile.SampleSize;
      if (offset > cache.Length || length > cache.Length - offset)
        throw new InvalidDataException($"A {parsed.Width} x {parsed.Height} MPC image of {parsed.Channels} channels needs {length} bytes of pixel cache at {offset}; the cache holds {cache.Length}.");

      var samples = new float[pixels * parsed.Channels];
      var source = cache.Slice((int)offset, (int)length);
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = profile.SampleSize switch {
          1 => source[i],
          2 => BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]),
          _ => BinaryPrimitives.ReadSingleLittleEndian(source[(i * 4)..]),
        };

      images.Add(parsed with { Samples = samples });
      offset += length + PageSize - length % PageSize;
    }

    return new() { Profile = profile, Images = images };
  }

  /// <summary>Channels before alpha for a colorspace.</summary>
  internal static int ColorChannelsOf(string colorspace) => colorspace.ToUpperInvariant() switch {
    "GRAY" or "LINEARGRAY" => 1,
    "CMYK" => 4,
    _ => 3,
  };

  /// <summary>Parses every image header of an <c>.mpc</c>, and the colour maps between them.</summary>
  private static List<MpcImage> _Headers(ReadOnlySpan<byte> data, out MpcProfile profile) {
    if (!data.StartsWith("id=MagickPixelCache"u8))
      throw new InvalidDataException("An MPC header starts with id=MagickPixelCache.");

    var images = new List<MpcImage>();
    MpcProfile? found = null;
    var at = 0;
    while (true) {
      var fields = _Fields(data, ref at);
      var image = _Image(fields, ref found);
      var colors = image.IsPseudoClass ? _Int(fields, "colors", 0, 65536) : 0;

      // Profiles follow in the order the header named them, each a big-endian length and its bytes.
      foreach (var (key, _) in fields)
        if (key.Equals("profile", StringComparison.OrdinalIgnoreCase)) {
          if (data.Length - at < 4)
            throw new InvalidDataException("An MPC profile is cut short.");
          var size = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
          if (size > data.Length - at - 4)
            throw new InvalidDataException("An MPC profile states more bytes than the header file holds.");
          at += 4 + (int)size;
        }

      if (image.IsPseudoClass) {
        // WriteMPCImage stores the colour map at the image depth rounded up to 8, 16 or 32 bits and
        // capped at the build's quantum depth, most significant byte first.
        var depth = image.Depth <= 8 ? 8 : image.Depth <= 16 ? 16 : 32;
        depth = Math.Min(depth, found!.Value.QuantumDepth);
        var entry = depth / 8;
        if ((long)colors * 3 * entry > data.Length - at)
          throw new InvalidDataException($"An MPC colour map of {colors} entries is cut short.");

        var map = new float[colors * 3];
        var scale = found.Value.QuantumRange / (depth == 8 ? 255.0 : 65535.0);
        for (var i = 0; i < map.Length; ++i, at += entry)
          map[i] = (float)((entry == 1 ? data[at] : BinaryPrimitives.ReadUInt16BigEndian(data[at..])) * scale);
        image = image with { ColorMap = map };
      }

      images.Add(image);

      // Another image begins with its id; anything else ends the list, as in ReadMPCImage.
      while (at < data.Length && !_IsGraph(data[at]))
        ++at;
      if (at >= data.Length || (data[at] | 0x20) != 'i')
        break;
    }

    profile = found!.Value;
    return images;
  }

  private static MpcImage _Image(List<KeyValuePair<string, string>> fields, ref MpcProfile? profile) {
    string? Value(string key) {
      foreach (var (k, v) in fields)
        if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
          return v;
      return null;
    }

    if (Value("id") != "MagickPixelCache")
      throw new InvalidDataException("An MPC image header does not carry id=MagickPixelCache.");
    if (!uint.TryParse(Value("magick-signature"), NumberStyles.None, CultureInfo.InvariantCulture, out var signature))
      throw new InvalidDataException("An MPC header carries no magick-signature.");

    var build = MpcProfile.Identify(signature)
                ?? throw new InvalidDataException($"The MPC signature {signature} names an ImageMagick build this does not read: only Q8 and Q16 builds, with or without HDRI, of ImageMagick 7 on a little-endian host.");
    if (profile is { } earlier && earlier != build)
      throw new InvalidDataException("The images of this MPC name different ImageMagick builds.");
    profile = build;

    var width = _Int(fields, "columns", 1, int.MaxValue);
    var height = _Int(fields, "rows", 1, int.MaxValue);
    var depth = _Int(fields, "depth", 1, 64, 8);
    var storage = Value("class") ?? "";
    var pseudo = storage.Equals("PseudoClass", StringComparison.OrdinalIgnoreCase);
    if (!pseudo && !storage.Equals("DirectClass", StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException($"An MPC image of class '{storage}' is neither DirectClass nor PseudoClass.");

    var colorspace = Value("colorspace") ?? "sRGB";
    if (colorspace.ToUpperInvariant() is not ("SRGB" or "RGB" or "GRAY" or "LINEARGRAY" or "CMYK"))
      throw new InvalidDataException($"An MPC image in the {colorspace} colorspace is not one this reads: sRGB, RGB, Gray, LinearGray and CMYK are.");

    var alpha = (Value("alpha-trait") ?? "Undefined") is var trait && !trait.Equals("Undefined", StringComparison.OrdinalIgnoreCase);
    var channels = _Int(fields, "number-channels", 1, _MaxChannels - 1);
    var meta = _Int(fields, "number-meta-channels", 0, _MaxChannels - 1, 0);

    // ResetPixelChannelMap's order: colour, black, alpha, index, masks, meta channels. A header
    // whose count does not add up has mask channels, which it does not name, or is not one at all.
    var expected = ColorChannelsOf(colorspace) + (alpha ? 1 : 0) + (pseudo ? 1 : 0) + meta;
    if (channels != expected)
      throw new InvalidDataException($"This MPC image states {channels} channels where its colorspace, alpha and class make {expected}; mask channels are not read.");

    var properties = new List<KeyValuePair<string, string>>();
    foreach (var field in fields)
      if (field.Key.ToLowerInvariant() is not ("id" or "magick-signature" or "class" or "colors" or "alpha-trait" or "number-channels"
          or "number-meta-channels" or "channel-mask" or "columns" or "rows" or "depth" or "colorspace" or "profile"))
        properties.Add(field);

    return new() {
      Width = width, Height = height, Depth = depth, IsPseudoClass = pseudo, Colorspace = colorspace, HasAlpha = alpha,
      Channels = channels, MetaChannels = meta, Properties = properties,
    };
  }

  private static int _Int(List<KeyValuePair<string, string>> fields, string key, int min, int max, int? fallback = null) {
    foreach (var (k, v) in fields)
      if (k.Equals(key, StringComparison.OrdinalIgnoreCase)) {
        if (!long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < min || number > max)
          throw new InvalidDataException($"The MPC {key} '{v}' is not one of {min} to {max}.");
        return (int)number;
      }

    return fallback ?? throw new InvalidDataException($"An MPC header carries no {key}.");
  }

  /// <summary>Reads one header's fields up to and past its <c>:</c> and the byte after it.</summary>
  private static List<KeyValuePair<string, string>> _Fields(ReadOnlySpan<byte> data, ref int at) {
    var fields = new List<KeyValuePair<string, string>>();
    var text = new StringBuilder();
    while (true) {
      while (at < data.Length && _IsSpace(data[at]))
        ++at;
      if (at >= data.Length)
        throw new InvalidDataException("An MPC header ends before its ':' terminator.");

      var c = data[at];
      if (c == ':') {
        at = Math.Min(at + 2, data.Length);
        return fields;
      }

      if (c == '{') {
        // A comment: everything to the closing brace, a backslash escaping the next byte.
        text.Clear();
        for (++at; at < data.Length && data[at] != '}'; ++at) {
          if (data[at] == '\\' && at + 1 < data.Length)
            ++at;
          text.Append((char)data[at]);
        }

        ++at;
        fields.Add(new("comment", text.ToString()));
        continue;
      }

      if (!char.IsAsciiLetterOrDigit((char)c))
        throw new InvalidDataException($"An MPC header holds an unexpected byte 0x{c:X2} at {at}.");

      text.Clear();
      while (at < data.Length && data[at] != '=' && !_IsSpace(data[at]))
        text.Append((char)data[at++]);
      var key = text.ToString();
      while (at < data.Length && _IsSpace(data[at]))
        ++at;
      if (at >= data.Length || data[at] != '=') {
        fields.Add(new(key, ""));
        continue;
      }

      ++at;
      text.Clear();
      if (at < data.Length && data[at] == '{') {
        for (++at; at < data.Length && data[at] != '}'; ++at) {
          if (data[at] == '\\' && at + 1 < data.Length)
            ++at;
          text.Append((char)data[at]);
        }

        ++at;
      } else
        while (at < data.Length && !_IsSpace(data[at]))
          text.Append((char)data[at++]);

      fields.Add(new(key, text.ToString()));
      if (fields.Count > 65536)
        throw new InvalidDataException("An MPC header holds more fields than any ImageMagick writes.");
    }
  }

  private static bool _IsSpace(byte c) => c is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f' or (byte)'\v';

  private static bool _IsGraph(byte c) => c is > 0x20 and < 0x7F;
}
