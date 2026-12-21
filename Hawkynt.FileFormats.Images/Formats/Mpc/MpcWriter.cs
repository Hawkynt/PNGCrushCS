using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Mpc;

/// <summary>Writes Magick Persistent Cache pairs for the build <see cref="MpcProfile.Default"/> names.</summary>
public static class MpcWriter {

  /// <summary>The <c>.mpc</c> header, every image's in turn.</summary>
  /// <remarks>
  /// Fields are written in <c>WriteMPCImage</c>'s order and spelling, the header ended by
  /// <c>\f\n:\x1A</c>. Properties carried from a file read here go out as they came in, in braces when
  /// they hold white space, braces or backslashes.
  /// </remarks>
  public static byte[] ToBytes(MpcFile file) {
    _Check(file);
    var profile = file.Profile;
    using var stream = new MemoryStream();
    foreach (var image in file.Images) {
      var header = new StringBuilder();
      header.Append("id=MagickPixelCache\n");
      header.Append("magick-signature=").Append(profile.Signature.ToString(CultureInfo.InvariantCulture)).Append('\n');
      var colors = image.IsPseudoClass ? image.ColorMap!.Length / 3 : 0;
      header.Append(CultureInfo.InvariantCulture, $"class={(image.IsPseudoClass ? "PseudoClass" : "DirectClass")} colors={colors} alpha-trait={(image.HasAlpha ? "Blend" : "Undefined")}\n");
      header.Append(CultureInfo.InvariantCulture, $"number-channels={image.Channels} number-meta-channels={image.MetaChannels} channel-mask=0x0000000007ffffff\n");
      header.Append(CultureInfo.InvariantCulture, $"columns={image.Width} rows={image.Height} depth={image.Depth}\n");
      header.Append("colorspace=").Append(image.Colorspace).Append('\n');
      foreach (var (key, value) in image.Properties) {
        header.Append(key).Append('=');
        if (value.Length > 0 && value.IndexOfAny([' ', '\t', '\n', '\r', '\f', '\v', '{', '}', '\\']) < 0)
          header.Append(value);
        else {
          header.Append('{');
          foreach (var c in value) {
            if (c is '{' or '}' or '\\')
              header.Append('\\');
            header.Append(c);
          }

          header.Append('}');
        }

        header.Append('\n');
      }

      header.Append("\f\n:\x1A");
      stream.Write(Encoding.Latin1.GetBytes(header.ToString()));

      if (image.IsPseudoClass) {
        // Colour map at the image depth rounded to 8 or 16 bits and capped by the build, big-endian.
        var wide = image.Depth > 8 && profile.QuantumDepth >= 16;
        var entry = new byte[2];
        foreach (var value in image.ColorMap!) {
          var scaled = value / profile.QuantumRange * (wide ? 65535.0 : 255.0);
          var clamped = (int)Math.Clamp(Math.Round(scaled), 0, wide ? 65535 : 255);
          if (wide) {
            BinaryPrimitives.WriteUInt16BigEndian(entry, (ushort)clamped);
            stream.Write(entry);
          } else
            stream.WriteByte((byte)clamped);
        }
      }
    }

    return stream.ToArray();
  }

  /// <summary>The <c>.cache</c>: each image's samples in the build's type, each image starting on a page boundary.</summary>
  public static byte[] CacheBytes(MpcFile file) {
    _Check(file);
    var profile = file.Profile;
    var size = 0L;
    foreach (var image in file.Images) {
      var length = (long)image.Samples.Length * profile.SampleSize;
      // The last image is written without the padding, which only says where a next one would go.
      size = image == file.Images[^1] ? size + length : size + length + MpcReader.PageSize - length % MpcReader.PageSize;
    }

    var cache = new byte[size];
    var at = 0L;
    foreach (var image in file.Images) {
      var span = cache.AsSpan((int)at);
      for (var i = 0; i < image.Samples.Length; ++i) {
        var value = image.Samples[i];
        switch (profile.SampleSize) {
          case 1:
            span[i] = (byte)Math.Clamp(Math.Round(value), 0, 255);
            break;
          case 2:
            BinaryPrimitives.WriteUInt16LittleEndian(span[(i * 2)..], (ushort)Math.Clamp(Math.Round(value), 0, 65535));
            break;
          default:
            BinaryPrimitives.WriteSingleLittleEndian(span[(i * 4)..], value);
            break;
        }
      }

      var length = (long)image.Samples.Length * profile.SampleSize;
      at += length + MpcReader.PageSize - length % MpcReader.PageSize;
    }

    return cache;
  }

  private static void _Check(MpcFile file) {
    if (file.Images is not { Count: > 0 })
      throw new ArgumentException("An MPC needs at least one image.", nameof(file));
    if (MpcProfile.Identify(file.Profile.Signature) != file.Profile)
      throw new ArgumentException($"The build {file.Profile} is not one this writes.", nameof(file));

    foreach (var image in file.Images) {
      if (image.Width <= 0 || image.Height <= 0)
        throw new ArgumentException($"An MPC image needs a positive size, not {image.Width} x {image.Height}.", nameof(file));
      if ((long)image.Width * image.Height * image.Channels != image.Samples.Length)
        throw new ArgumentException("An MPC image's samples do not match its size and channels.", nameof(file));
      var expected = MpcReader.ColorChannelsOf(image.Colorspace) + (image.HasAlpha ? 1 : 0) + (image.IsPseudoClass ? 1 : 0) + image.MetaChannels;
      if (image.Channels != expected)
        throw new ArgumentException($"An MPC image of {image.Channels} channels does not match its colorspace, alpha and class.", nameof(file));
      if (image.IsPseudoClass && (image.ColorMap is null || image.ColorMap.Length % 3 != 0))
        throw new ArgumentException("A PseudoClass MPC image needs a colour map.", nameof(file));
    }
  }
}
