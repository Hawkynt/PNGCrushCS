using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.Mpc;

/// <summary>The ImageMagick build a pixel cache was written by: its quantum depth, whether it is HDRI, and its library interface.</summary>
/// <remarks>
/// A pixel cache is that build's memory laid on disk, so the build decides how wide a sample is and
/// what type it is. The header names the build only through <c>magick-signature</c>, a CRC-32 that
/// <c>GetMagickSignature</c> in <c>MagickCore/version.c</c> computes over four native unsigned ints —
/// quantum depth, HDRI flag, <c>MagickLibInterface</c>, the number 1 for byte order — an optional
/// fifth, <c>sizeof(ChannelType)</c>, on builds with 64-bit channel masks, and the nonce
/// <c>MagickPixelCache</c>. The CRC cannot be undone, so the reader computes it for every build it
/// knows how to read and takes the one that matches.
/// </remarks>
/// <param name="QuantumDepth">8 or 16: the build's <c>MAGICKCORE_QUANTUM_DEPTH</c>.</param>
/// <param name="Hdri">Whether samples are floats (<c>MAGICKCORE_HDRI_ENABLE</c>) rather than integers of the quantum depth.</param>
/// <param name="Interface">The build's <c>MagickLibInterface</c>.</param>
/// <param name="ChannelTypeSize">0 when the build has no 64-bit channel mask support, else <c>sizeof(ChannelType)</c>.</param>
public readonly record struct MpcProfile(int QuantumDepth, bool Hdri, int Interface, int ChannelTypeSize = 0) {

  /// <summary>The build this library writes: ImageMagick 7 at Q16 with HDRI, library interface 10 — the stock build of 7.1.</summary>
  public static MpcProfile Default { get; } = new(16, true, 10);

  /// <summary>The nonce <c>coders/mpc.c</c> hands <c>GetMagickSignature</c>.</summary>
  private const string _Nonce = "MagickPixelCache";

  /// <summary>Bytes a sample takes in the pixel cache.</summary>
  public int SampleSize => this.Hdri ? 4 : this.QuantumDepth / 8;

  /// <summary>The value of a full-intensity sample: <c>QuantumRange</c>.</summary>
  public double QuantumRange => this.QuantumDepth == 8 ? 255.0 : 65535.0;

  /// <summary>The <c>magick-signature</c> this build writes.</summary>
  public uint Signature {
    get {
      var words = this.ChannelTypeSize == 0 ? 4 : 5;
      var nonce = Encoding.ASCII.GetBytes(_Nonce);
      var message = new byte[words * 4 + nonce.Length];
      BinaryPrimitives.WriteUInt32LittleEndian(message, (uint)this.QuantumDepth);
      BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(4), this.Hdri ? 1u : 0u);
      BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(8), (uint)this.Interface);
      BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(12), 1u);
      if (this.ChannelTypeSize != 0)
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(16), (uint)this.ChannelTypeSize);
      nonce.CopyTo(message, words * 4);
      return System.IO.Hashing.Crc32.HashToUInt32(message);
    }
  }

  /// <summary>The builds this reads: Q8 and Q16, with and without HDRI, on a little-endian host, at the library interfaces of ImageMagick 7.</summary>
  /// <remarks>
  /// Q32 and Q64 builds are refused: their HDRI samples are doubles and long doubles and none of
  /// them was at hand to check against. So is any big-endian build, whose ints the CRC runs over in
  /// the other order and whose pixel cache is big-endian. Interfaces 6 to 10 cover ImageMagick 7.0
  /// to 7.1, whose pixel cache layout did not change; only interface 10 at Q16 HDRI was checked
  /// against a running ImageMagick.
  /// </remarks>
  public static MpcProfile? Identify(uint signature) {
    foreach (var depth in (ReadOnlySpan<int>)[16, 8])
    foreach (var hdri in (ReadOnlySpan<bool>)[true, false])
    for (var face = 10; face >= 6; --face)
    foreach (var channelType in (ReadOnlySpan<int>)[0, 8, 4]) {
      var profile = new MpcProfile(depth, hdri, face, channelType);
      if (profile.Signature == signature)
        return profile;
    }

    return null;
  }
}
