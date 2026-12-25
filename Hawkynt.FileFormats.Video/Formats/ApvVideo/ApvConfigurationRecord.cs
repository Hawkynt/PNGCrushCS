using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.ApvVideo;

/// <summary>
/// The ISO base media binding of APV: the <c>apv1</c> sample entry, its <c>apvC</c> decoder
/// configuration record, and the four-byte size an MP4 sample puts in front of its access unit.
/// </summary>
/// <remarks>
/// From OpenAPV's <c>readme/apv_isobmff.md</c> (BSD-3-Clause), the published binding, checked against
/// FFmpeg's <c>libavformat/apv.c</c> (<c>ff_isom_write_apvc</c>) and its <c>mov.c</c> sample reader,
/// which is the reader the files written here have to satisfy. One configuration entry is written,
/// for the primary frame (PBU type 1), with one frame_info variation — the stream as an encoder of
/// constant format produces it. FFmpeg writes <c>frame_width</c> and <c>frame_height</c> themselves
/// although the binding's comment calls the fields <c>_minus1</c>; the binding's syntax names them
/// <c>frame_width</c> and <c>frame_height</c>, and that is what is written here too.
/// </remarks>
public static class ApvConfigurationRecord {

  /// <summary>The <c>compressorname</c> the binding prescribes: a length byte of ten, then the name.</summary>
  private static readonly byte[] _CompressorName = "\nAPV Coding"u8.ToArray();

  /// <summary>The fields of one frame_info variation.</summary>
  public readonly record struct FrameInfo(
    int ProfileIdc, int LevelIdc, int BandIdc, int Width, int Height, int ChromaFormatIdc, int BitDepth,
    int CaptureTimeDistance, bool ColorDescriptionPresent, int ColorPrimaries, int TransferCharacteristics,
    int MatrixCoefficients, bool FullRange);

  /// <summary>An MP4 sample: the four-byte big-endian <c>au_size</c>, then the access unit.</summary>
  public static byte[] ToSample(ReadOnlySpan<byte> accessUnit) {
    var sample = new byte[4 + accessUnit.Length];
    BinaryPrimitives.WriteUInt32BigEndian(sample, checked((uint)accessUnit.Length));
    accessUnit.CopyTo(sample.AsSpan(4));
    return sample;
  }

  /// <summary>The access unit inside an MP4 sample, without its <c>au_size</c>.</summary>
  public static ReadOnlyMemory<byte> FromSample(ReadOnlyMemory<byte> sample) {
    if (sample.Length < 4)
      throw new InvalidDataException($"An APV MP4 sample of {sample.Length} bytes cannot hold its four-byte au_size.");

    var size = BinaryPrimitives.ReadUInt32BigEndian(sample.Span);
    if (size > (uint)(sample.Length - 4))
      throw new InvalidDataException($"An APV MP4 sample states au_size {size} with {sample.Length - 4} bytes after it.");

    return sample.Slice(4, (int)size);
  }

  /// <summary>
  /// Reads the frame_info of the first primary frame of an access unit, and the colour description
  /// that follows it in the frame header.
  /// </summary>
  public static bool TryReadPrimaryFrameInfo(ReadOnlySpan<byte> accessUnit, out FrameInfo info) {
    info = default;
    if (accessUnit.Length < 4 || BinaryPrimitives.ReadUInt32BigEndian(accessUnit) != ApvVideoReader.SignatureApv1)
      return false;

    var at = 4;
    while (accessUnit.Length - at >= 8) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(accessUnit[at..]);
      at += 4;
      if (size < 4 || size > (uint)(accessUnit.Length - at))
        return false;

      if (accessUnit[at] == ApvVideoReader.PbuPrimaryFrame && accessUnit[at + 3] == 0)
        return _TryRead(accessUnit.Slice(at + 4, (int)size - 4), out info);

      at += (int)size;
    }

    return false;
  }

  /// <summary>The <c>apv1</c> visual sample entry with its <c>apvC</c> box, for one frame_info variation.</summary>
  public static byte[] SampleEntry(FrameInfo info, int depth = 24) {
    var record = Record(info);
    var box = new byte[12 + record.Length];
    BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
    "apvC"u8.CopyTo(box.AsSpan(4));
    // FullBox version 0, flags 0.
    record.CopyTo(box, 12);

    var entry = new byte[86 + box.Length];
    var span = entry.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, (uint)entry.Length);
    "apv1"u8.CopyTo(span[4..]);
    BinaryPrimitives.WriteUInt16BigEndian(span[14..], 1); // data_reference_index
    BinaryPrimitives.WriteUInt16BigEndian(span[32..], (ushort)Math.Min(info.Width, ushort.MaxValue));
    BinaryPrimitives.WriteUInt16BigEndian(span[34..], (ushort)Math.Min(info.Height, ushort.MaxValue));
    BinaryPrimitives.WriteUInt32BigEndian(span[36..], 0x00480000); // 72 dpi
    BinaryPrimitives.WriteUInt32BigEndian(span[40..], 0x00480000);
    BinaryPrimitives.WriteUInt16BigEndian(span[48..], 1); // frame_count
    _CompressorName.CopyTo(span[50..]);
    BinaryPrimitives.WriteUInt16BigEndian(span[82..], checked((ushort)depth));
    BinaryPrimitives.WriteUInt16BigEndian(span[84..], 0xFFFF); // pre_defined
    box.CopyTo(span[86..]);
    return entry;
  }

  /// <summary><c>APVDecoderConfigurationRecord</c> with one entry for the primary frame.</summary>
  public static byte[] Record(FrameInfo info) {
    var record = new byte[info.ColorDescriptionPresent ? 22 : 18];
    var span = record.AsSpan();
    span[0] = 1; // configurationVersion
    span[1] = 1; // number_of_configuration_entry
    span[2] = ApvVideoReader.PbuPrimaryFrame;
    span[3] = 1; // number_of_frame_info
    span[4] = (byte)(info.ColorDescriptionPresent ? 2 : 0); // capture_time_distance_ignored = 0
    span[5] = (byte)info.ProfileIdc;
    span[6] = (byte)info.LevelIdc;
    span[7] = (byte)info.BandIdc;
    BinaryPrimitives.WriteUInt32BigEndian(span[8..], (uint)info.Width);
    BinaryPrimitives.WriteUInt32BigEndian(span[12..], (uint)info.Height);
    span[16] = (byte)((info.ChromaFormatIdc << 4) | (info.BitDepth - 8));
    span[17] = (byte)info.CaptureTimeDistance;
    if (info.ColorDescriptionPresent) {
      span[18] = (byte)info.ColorPrimaries;
      span[19] = (byte)info.TransferCharacteristics;
      span[20] = (byte)info.MatrixCoefficients;
      span[21] = (byte)(info.FullRange ? 0x80 : 0);
    }

    return record;
  }

  /// <summary>
  /// Reads the first frame_info variation of the primary-frame entry out of an <c>apv1</c> sample
  /// entry's <c>apvC</c> box.
  /// </summary>
  public static bool TryReadSampleEntry(ReadOnlySpan<byte> sampleEntry, out FrameInfo info) {
    info = default;
    if (sampleEntry.Length < 86 || !sampleEntry.Slice(4, 4).SequenceEqual("apv1"u8))
      return false;

    var at = 86;
    while (sampleEntry.Length - at >= 8) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(sampleEntry[at..]);
      if (size < 8 || size > (uint)(sampleEntry.Length - at))
        return false;

      if (sampleEntry.Slice(at + 4, 4).SequenceEqual("apvC"u8))
        return _TryReadRecord(sampleEntry.Slice(at + 12, (int)size - 12), out info);

      at += (int)size;
    }

    return false;
  }

  private static bool _TryReadRecord(ReadOnlySpan<byte> record, out FrameInfo info) {
    info = default;
    if (record.Length < 2 || record[0] != 1)
      return false;

    var at = 2;
    for (var entry = 0; entry < record[1]; ++entry) {
      if (record.Length - at < 2)
        return false;

      var pbuType = record[at];
      var count = record[at + 1];
      at += 2;
      for (var j = 0; j < count; ++j) {
        if (record.Length - at < 14)
          return false;

        var flags = record[at];
        var colour = (flags & 2) != 0;
        if (colour && record.Length - at < 18)
          return false;

        var candidate = new FrameInfo(
          record[at + 1], record[at + 2], record[at + 3],
          (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(record[(at + 4)..]), int.MaxValue),
          (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(record[(at + 8)..]), int.MaxValue),
          record[at + 12] >> 4, (record[at + 12] & 15) + 8, record[at + 13],
          colour,
          colour ? record[at + 14] : 2, colour ? record[at + 15] : 2, colour ? record[at + 16] : 2,
          colour && (record[at + 17] & 0x80) != 0);
        if (pbuType == ApvVideoReader.PbuPrimaryFrame) {
          info = candidate;
          return true;
        }

        at += colour ? 18 : 14;
      }
    }

    return false;
  }

  private static bool _TryRead(ReadOnlySpan<byte> frame, out FrameInfo info) {
    info = default;
    if (frame.Length < 14 || !ApvVideoReader.TryParseFrameInfo(frame, out var basic))
      return false;

    var captureTimeDistance = frame[10];
    // After frame_info() and its reserved byte: color_description_present_flag, then 8+8+8+1 bits.
    var colour = (frame[13] & 0x80) != 0 && frame.Length >= 17;
    int primaries = 2, transfer = 2, matrix = 2;
    var fullRange = false;
    if (colour) {
      var bits = (ulong)BinaryPrimitives.ReadUInt32BigEndian(frame[13..]) << 1;
      primaries = (int)((bits >> 24) & 0xFF);
      transfer = (int)((bits >> 16) & 0xFF);
      matrix = (int)((bits >> 8) & 0xFF);
      fullRange = ((bits >> 7) & 1) != 0;
    }

    info = new(basic.ProfileIdc, basic.LevelIdc, basic.BandIdc, basic.Width, basic.Height, basic.ChromaFormatIdc,
      basic.BitDepth, captureTimeDistance, colour, primaries, transfer, matrix, fullRange);
    return true;
  }

  /// <summary>Builds the sample entry for a stream from its first access unit.</summary>
  internal static byte[] SampleEntryFor(MediaStreamInfo stream, ReadOnlySpan<byte> firstAccessUnit) {
    if (!TryReadPrimaryFrameInfo(firstAccessUnit, out var info))
      throw new InvalidDataException(
        $"MP4 track {stream.Index} is APV, and its first access unit carries no primary frame header to build the 'apvC' configuration from.");

    return SampleEntry(info);
  }
}
