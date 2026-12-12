using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.SmoothStreaming;

/// <summary>
/// The two shapes an H.264 stream's out-of-band configuration arrives in, and the conversion between
/// them: the <c>AVCDecoderConfigurationRecord</c> of ISO/IEC 14496-15 §5.2.4.1 that this package's
/// decoders and MP4 sample entries carry, and the Annex B byte stream — start-code-prefixed NAL
/// units — that a Smooth Streaming manifest's <c>CodecPrivateData</c> states, as FFmpeg's muxer
/// writes it.
/// </summary>
/// <remarks>
/// The record is the specification's own: configuration version 1, the profile, compatibility and
/// level bytes taken from the sequence parameter set they describe, a NAL length size of four, and
/// the parameter sets with two-byte lengths. The Annex B form is the same parameter sets with
/// four-byte start codes in place of the lengths — which is exactly what FFmpeg's
/// <c>ff_avc_write_annexb_extradata</c> produces, byte for byte, as its own muxer's output shows.
/// </remarks>
internal static class SmoothStreamingCodecData {

  /// <summary>Converts an Annex B parameter-set byte stream — start-code-prefixed SPS and PPS NAL
  /// units — into an <c>AVCDecoderConfigurationRecord</c>.</summary>
  /// <param name="annexB">The manifest's <c>CodecPrivateData</c> bytes.</param>
  /// <exception cref="InvalidDataException">The bytes hold no sequence parameter set, which every
  /// H.264 stream's configuration has.</exception>
  internal static byte[] AnnexBToAvcC(byte[] annexB) {
    ArgumentNullException.ThrowIfNull(annexB);

    var sets = _Split(annexB);
    byte[]? sps = null;
    var pps = new System.Collections.Generic.List<byte[]>();
    foreach (var set in sets) {
      if (set.Length == 0)
        continue;

      var type = set[0] & 0x1F;
      if (type == 7)
        sps ??= set;
      else if (type == 8)
        pps.Add(set);
    }

    if (sps == null)
      throw new InvalidDataException("An H.264 Smooth Streaming CodecPrivateData holds no sequence parameter set (NAL type 7).");

    using var record = new MemoryStream();
    record.WriteByte(1); // configurationVersion
    record.Write(sps.AsSpan(1, 3)); // AVCProfileIndication, profile_compat, AVCLevelIndication
    record.WriteByte(0xFF); // lengthSizeMinusOne = 3 (four-byte lengths), reserved bits set
    record.WriteByte((byte)(0xE0 | 1)); // reserved, sequenceParameterSetCount = 1
    record.WriteByte((byte)(sps.Length >> 8));
    record.WriteByte((byte)sps.Length);
    record.Write(sps);
    record.WriteByte((byte)pps.Count);
    foreach (var set in pps) {
      record.WriteByte((byte)(set.Length >> 8));
      record.WriteByte((byte)set.Length);
      record.Write(set);
    }

    return record.ToArray();
  }

  /// <summary>Converts an H.264 stream's codec private data — an <c>AVCDecoderConfigurationRecord</c>
  /// alone or inside a whole visual sample entry — into the Annex B byte stream a Smooth Streaming
  /// manifest states.</summary>
  /// <param name="privateData">The stream's <see cref="FileFormat.Core.MediaStreamInfo.CodecPrivateData"/>.</param>
  /// <exception cref="InvalidDataException">The bytes hold no configuration record.</exception>
  internal static byte[] AvcCToAnnexB(ReadOnlySpan<byte> privateData) {
    var record = _FindRecord(privateData);
    if (record.Length < 7 || record[0] != 1)
      throw new InvalidDataException("An H.264 Smooth Streaming stream's CodecPrivateData holds no AVCDecoderConfigurationRecord.");

    using var result = new MemoryStream();
    var at = 5;
    var count = record[at++] & 0x1F;
    for (var i = 0; i < count && at + 2 <= record.Length; ++i) {
      var length = BinaryPrimitives.ReadUInt16BigEndian(record[at..]);
      at += 2;
      if (at + length > record.Length)
        throw new InvalidDataException("An H.264 configuration record states a parameter set longer than the record holds.");

      _StartCode(result);
      result.Write(record[at..(at + length)]);
      at += length;
    }

    count = record[at++];
    for (var i = 0; i < count && at + 2 <= record.Length; ++i) {
      var length = BinaryPrimitives.ReadUInt16BigEndian(record[at..]);
      at += 2;
      if (at + length > record.Length)
        throw new InvalidDataException("An H.264 configuration record states a parameter set longer than the record holds.");

      _StartCode(result);
      result.Write(record[at..(at + length)]);
      at += length;
    }

    return result.ToArray();
  }

  /// <summary>Splits an Annex B byte stream into its NAL units, start codes removed.</summary>
  private static System.Collections.Generic.List<byte[]> _Split(byte[] annexB) {
    var result = new System.Collections.Generic.List<byte[]>();
    var start = -1;
    for (var i = 0; i + 3 <= annexB.Length; ++i) {
      if (annexB[i] != 0 || annexB[i + 1] != 0 || annexB[i + 2] != 1)
        continue;

      // A four-byte start code's extra leading zero belongs to the code, not to the NAL unit before
      // it: the unit ends before that zero, and the next one begins after the code either way. A
      // three-byte start code is the common one; FFmpeg's own muxer writes four-byte codes.
      var end = i > 0 && annexB[i - 1] == 0 ? i - 1 : i;
      if (start >= 0 && end > start)
        result.Add(annexB[start..end]);

      start = i + 3;
      if (start < annexB.Length && annexB[start] == 0)
        ++start;
    }

    if (start >= 0 && start < annexB.Length)
      result.Add(annexB[start..]);

    return result;
  }

  private static void _StartCode(Stream destination) => destination.Write(new byte[] { 0, 0, 0, 1 });

  /// <summary>Finds the configuration record inside whatever a container calls codec private data:
  /// the record itself, or a whole visual sample entry with the record as an <c>avcC</c> box in it.</summary>
  private static ReadOnlySpan<byte> _FindRecord(ReadOnlySpan<byte> privateData) {
    // The record begins with a configuration version of 1; a sample entry begins with its own
    // length, whose top byte is zero for any sample entry small enough to be one.
    if (privateData.Length >= 7 && privateData[0] == 1)
      return privateData;

    const int visualSampleEntryHeader = 86;
    for (var at = visualSampleEntryHeader; at + 8 <= privateData.Length;) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(privateData[at..]);
      if (size < 8 || at + size > privateData.Length)
        break;

      if (privateData[at + 4] == (byte)'a' && privateData[at + 5] == (byte)'v' &&
          privateData[at + 6] == (byte)'c' && privateData[at + 7] == (byte)'C')
        return privateData.Slice(at + 8, (int)size - 8);

      at += (int)size;
    }

    return ReadOnlySpan<byte>.Empty;
  }
}