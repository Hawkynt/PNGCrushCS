using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace FileFormat.Lepton;

/// <summary>The integer width of Lepton's DC and edge predictors, which changes the coded bits.</summary>
/// <remarks>
/// Current lepton_jpeg_rust files, and every file this package writes, record it in their header
/// and ignore this choice. Older files do not, and decode correctly only with the right one.
/// </remarks>
public enum LeptonArithmetic {
  /// <summary>Both predictors 16-bit: Dropbox's SSE (vector) build and current lepton_jpeg_rust. The default.</summary>
  SixteenBit,
  /// <summary>Both predictors 32-bit: Dropbox's scalar build.</summary>
  ThirtyTwoBit,
  /// <summary>32-bit DC estimate, 16-bit edge prediction: early lepton_jpeg_rust releases.</summary>
  ThirtyTwoBitDcEstimate,
}

/// <summary>One partition of a Lepton file: a band of luma rows coded with its own model.</summary>
internal sealed class LeptonPartition {
  public int LumaStart;
  public int LumaEnd;
  public uint SegmentSize;
  public byte OverhangByte;
  public byte OverhangBits;
  public readonly short[] LastDc = new short[4];
}

/// <summary>The Lepton container: fixed header, zlib-compressed JPEG header and recovery data, and the multiplexed partition streams.</summary>
/// <remarks>
/// Converted from lepton_jpeg_rust's <c>lepton_header.rs</c>, <c>lepton_file_reader.rs</c>,
/// <c>lepton_file_writer.rs</c>, <c>thread_handoff.rs</c> and <c>multiplexer.rs</c>. Partitions are
/// decoded one after another here; the reference runs them on separate threads, which changes no byte.
/// </remarks>
internal static class LeptonCodec {
  public const int FixedHeaderSize = 28;
  public const int MaxPartitions = 16;

  /// <summary>Largest original JPEG accepted (lepton_jpeg_rust's default limit).</summary>
  public const int MaxJpegFileSize = 128 * 1024 * 1024;

  /// <summary>The encoder version lepton_jpeg_rust 0.5.5 wrote, whose truncated files need the old garbage handling.</summary>
  private const byte _BadTruncationVersion = 55;

  /// <summary>What the fixed 28-byte header says.</summary>
  internal readonly record struct FixedHeader(bool Progressive, int Streams, bool HasFlags, byte Flags, byte EncoderVersion,
    uint JpegFileSize, int CompressedHeaderSize);

  public static bool HasSignature(ReadOnlySpan<byte> data)
    => data.Length >= 4 && data[0] == 0xCF && data[1] == 0x84 && data[2] == 0x01 && (data[3] == (byte)'Z' || data[3] == (byte)'X');

  public static FixedHeader ReadFixedHeader(ReadOnlySpan<byte> data) {
    if (data.Length < FixedHeaderSize)
      throw new InvalidDataException("Lepton file is shorter than its fixed header.");
    if (data[0] != 0xCF || data[1] != 0x84)
      throw new InvalidDataException("Not a Lepton file (signature CF 84 missing).");
    if (data[2] != 0x01)
      throw new NotSupportedException($"Lepton format version {data[2]} is not supported; only version 1 exists.");
    if (data[3] != (byte)'Z' && data[3] != (byte)'X')
      throw new InvalidDataException($"Lepton file type 0x{data[3]:X2} is neither baseline (Z) nor progressive (X).");

    var hasFlags = data[8] == (byte)'M' && data[9] == (byte)'S';
    var jpegFileSize = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
    var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]);
    if (jpegFileSize > MaxJpegFileSize)
      throw new NotSupportedException($"Lepton file restores a JPEG of {jpegFileSize} bytes, more than the {MaxJpegFileSize} allowed.");
    if (compressedSize > data.Length - FixedHeaderSize)
      throw new InvalidDataException("Lepton compressed header runs past the end of the file.");

    return new(data[3] == (byte)'X', data[4], hasFlags, hasFlags ? data[14] : (byte)0, hasFlags ? data[15] : (byte)0, jpegFileSize, (int)compressedSize);
  }

  /// <summary>The frame of the stored JPEG, read from the compressed header alone.</summary>
  public static LeptonJpegHeader ReadJpegHeader(ReadOnlySpan<byte> data) {
    var fixedHeader = ReadFixedHeader(data);
    var plain = _Inflate(data.Slice(FixedHeaderSize, fixedHeader.CompressedHeaderSize), fixedHeader.JpegFileSize);
    var reconstruction = new LeptonReconstruction();
    _ParseCompressedHeader(plain, reconstruction);
    var header = new LeptonJpegHeader();
    var index = 0;
    if (!header.Parse(reconstruction.RawHeader, ref index, LeptonFeatures.VectorRead))
      throw new InvalidDataException("Lepton JPEG header holds no scan.");
    return header;
  }

  /// <summary>Restores the original JPEG bytes from a Lepton file.</summary>
  /// <param name="data">The Lepton file.</param>
  /// <param name="arithmetic">
  /// The predictor arithmetic to assume when the file does not record it (no flagged <c>MS</c> block).
  /// </param>
  public static byte[] Decompress(ReadOnlySpan<byte> data, LeptonArithmetic arithmetic = LeptonArithmetic.SixteenBit) {
    var fixedHeader = ReadFixedHeader(data);
    var features = LeptonFeatures.VectorRead with {
      SixteenBitDcEstimate = arithmetic == LeptonArithmetic.SixteenBit,
      SixteenBitAdvancedPredict = arithmetic != LeptonArithmetic.ThirtyTwoBit,
    };
    if (fixedHeader.HasFlags && (fixedHeader.Flags & 0x80) != 0)
      features = features with {
        SixteenBitDcEstimate = (fixedHeader.Flags & 1) != 0,
        SixteenBitAdvancedPredict = (fixedHeader.Flags & 2) != 0,
      };

    var plain = _Inflate(data.Slice(FixedHeaderSize, fixedHeader.CompressedHeaderSize), fixedHeader.JpegFileSize);
    var reconstruction = new LeptonReconstruction();
    var partitions = _ParseCompressedHeader(plain, reconstruction);

    var header = new LeptonJpegHeader();
    var headerIndex = 0;
    if (!header.Parse(reconstruction.RawHeader, ref headerIndex, features))
      throw new InvalidDataException("Lepton JPEG header holds no scan.");

    var truncation = new LeptonTruncation(header);
    if (reconstruction.EarlyEof)
      truncation.Truncate(header, reconstruction.MaxPositions);

    var codedBlocks = 0L;
    foreach (var blocks in truncation.CodedBlocks)
      codedBlocks += blocks;
    // Every coded block costs the JPEG at least one bit.
    if (codedBlocks > 8L * fixedHeader.JpegFileSize + 64)
      throw new InvalidDataException("Lepton JPEG header describes more blocks than its JPEG size can hold.");

    _FixPartitions(partitions, truncation, reconstruction, fixedHeader.JpegFileSize, headerIndex);

    var cmp = FixedHeaderSize + fixedHeader.CompressedHeaderSize;
    if (data.Length < cmp + 3 + 4 || data[cmp] != (byte)'C' || data[cmp + 1] != (byte)'M' || data[cmp + 2] != (byte)'P')
      throw new InvalidDataException("Lepton file lacks the CMP marker after its header.");

    var declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(data[^4..]);
    if (declaredSize != data.Length)
      throw new InvalidDataException($"Lepton file declares {declaredSize} bytes but has {data.Length}.");

    var streams = _Demultiplex(data[(cmp + 3)..^4], partitions.Count);
    var badTruncation = fixedHeader.EncoderVersion == _BadTruncationVersion;
    long limit = fixedHeader.JpegFileSize;
    if (!badTruncation) {
      limit -= reconstruction.Garbage.Length;
      if (limit < 0)
        throw new InvalidDataException("Lepton trailing data is larger than the whole JPEG.");
    }

    var output = new _LimitedOutput(limit);
    var quantization = new LeptonQuantization[header.ComponentCount];
    for (var i = 0; i < quantization.Length; ++i)
      quantization[i] = new LeptonQuantization(header.QuantTables[header.Components[i].QuantTable]);

    if (header.IsSingleScan) {
      output.Write([0xFF, 0xD8]);
      output.Write(reconstruction.RawHeader.AsSpan(0, headerIndex));
      for (var i = 0; i < partitions.Count; ++i) {
        var partition = partitions[i];
        var writer = new LeptonJpegBitWriter(partition.OverhangByte, partition.OverhangBits);
        var lastDc = (short[])partition.LastDc.Clone();
        LeptonCoefficientCoder.DecodeRows(streams[i], header, quantization, truncation, partition.LumaStart, partition.LumaEnd,
          i == partitions.Count - 1, features,
          (row, images) => LeptonScanWriter.WriteMcuRow(writer, row.McuRowIndex * header.McuColumns, lastDc, images, header, reconstruction, 0));
        var bytes = writer.Bytes;
        output.Write(bytes[..(int)Math.Min(bytes.Length, partition.SegmentSize)]);
      }

      // Older C++ files record restart markers that trailed the last interval instead of keeping them as trailing data.
      if (reconstruction.RestartErrors.Length > 0) {
        var cumulative = header.RestartInterval == 0 ? 0 : (header.McuCount - 1) / header.RestartInterval;
        for (var i = 0; i < reconstruction.RestartErrors[0]; ++i)
          output.Write([0xFF, (byte)(0xD0 + ((cumulative + i) & 7))]);
      }
    } else {
      var parts = new List<LeptonBlockImage[]>();
      for (var i = 0; i < partitions.Count; ++i)
        parts.Add(LeptonCoefficientCoder.DecodeRows(streams[i], header, quantization, truncation, partitions[i].LumaStart, partitions[i].LumaEnd,
          i == partitions.Count - 1, features, null));

      var frame = new LeptonBlockImage[header.ComponentCount];
      for (var c = 0; c < frame.Length; ++c) {
        var pieces = new LeptonBlockImage[parts.Count];
        for (var p = 0; p < parts.Count; ++p)
          pieces[p] = parts[p][c];
        frame[c] = LeptonBlockImage.Merge(pieces);
      }

      output.Write([0xFF, 0xD8]);
      output.Write(reconstruction.RawHeader.AsSpan(0, headerIndex));
      for (var scan = 0; ; ++scan) {
        if (scan >= LeptonFeatures.MaxScans)
          throw new NotSupportedException($"Lepton file has more than {LeptonFeatures.MaxScans} scans.");

        output.Write(LeptonScanWriter.WriteScan(frame, header, reconstruction, truncation, scan));
        var before = headerIndex;
        var more = header.Parse(reconstruction.RawHeader, ref headerIndex, features);
        output.Write(reconstruction.RawHeader.AsSpan(before, headerIndex - before));
        if (!more)
          break;
      }
    }

    output.Write(reconstruction.RawHeader.AsSpan(headerIndex));
    if (badTruncation)
      output.Write(reconstruction.Garbage);
    else
      output.WriteUnlimited(reconstruction.Garbage);

    return output.ToArray();
  }

  /// <summary>Compresses a baseline or progressive JPEG and proves the result restores it exactly.</summary>
  public static byte[] Compress(byte[] jpeg) {
    if (jpeg.Length > MaxJpegFileSize)
      throw new NotSupportedException($"JPEG of {jpeg.Length} bytes exceeds the {MaxJpegFileSize} Lepton allows.");

    var features = LeptonFeatures.VectorWrite;
    var contents = LeptonScanReader.Read(jpeg, features);
    var header = contents.Header;
    var reconstruction = contents.Reconstruction;

    // As lepton_jpeg_rust: quantisers from the header as it stands after the last scan.
    var quantization = new LeptonQuantization[header.ComponentCount];
    for (var i = 0; i < quantization.Length; ++i)
      quantization[i] = new LeptonQuantization(header.QuantTables[header.Components[i].QuantTable]);

    var stream = LeptonCoefficientCoder.EncodeAll(contents.Images, header, quantization, contents.Truncation, features);
    var partition = new LeptonPartition {
      LumaStart = 0,
      SegmentSize = (uint)(contents.Header.IsSingleScan ? contents.ScanEnd - contents.ScanStart : contents.ScanEnd),
    };

    var plain = _BuildCompressedHeader(reconstruction, partition);
    var compressed = _Deflate(plain);
    var output = new MemoryStream();
    Span<byte> fixedHeader = stackalloc byte[FixedHeaderSize];
    fixedHeader.Clear();
    fixedHeader[0] = 0xCF;
    fixedHeader[1] = 0x84;
    fixedHeader[2] = 0x01;
    fixedHeader[3] = header.Progressive == true ? (byte)'X' : (byte)'Z';
    fixedHeader[4] = 1;
    fixedHeader[8] = (byte)'M';
    fixedHeader[9] = (byte)'S';
    BinaryPrimitives.WriteUInt32LittleEndian(fixedHeader[10..], (uint)plain.Length);
    fixedHeader[14] = (byte)(0x80 | (features.SixteenBitDcEstimate ? 1 : 0) | (features.SixteenBitAdvancedPredict ? 2 : 0));
    // Bytes 15..19 name the encoder version and revision; zero claims neither.
    BinaryPrimitives.WriteUInt32LittleEndian(fixedHeader[20..], (uint)jpeg.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(fixedHeader[24..], (uint)compressed.Length);
    output.Write(fixedHeader);
    output.Write(compressed);
    output.Write("CMP"u8);
    _Multiplex(output, stream);
    var size = (uint)(output.Length + 4);
    Span<byte> tail = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(tail, size);
    output.Write(tail);

    var result = output.ToArray();
    var restored = Decompress(result);
    if (!restored.AsSpan().SequenceEqual(jpeg))
      throw new NotSupportedException("Lepton cannot reproduce this JPEG byte for byte.");

    return result;
  }

  private static byte[] _Inflate(ReadOnlySpan<byte> compressed, uint jpegFileSize) {
    // The header holds the JPEG's headers and trailing bytes plus small tables: bounded by the JPEG.
    var limit = 2L * jpegFileSize + 1024 * 1024;
    using var input = new MemoryStream(compressed.ToArray());
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    var output = new MemoryStream();
    var buffer = new byte[16384];
    int read;
    try {
      while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0) {
        output.Write(buffer, 0, read);
        if (output.Length > limit)
          throw new InvalidDataException("Lepton compressed header inflates beyond what its JPEG could need.");
      }
    } catch (InvalidDataException) {
      throw;
    } catch (Exception exception) when (exception is IOException or NotSupportedException) {
      throw new InvalidDataException("Lepton compressed header is not valid zlib data.", exception);
    }

    return output.ToArray();
  }

  private static byte[] _Deflate(byte[] plain) {
    var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(plain);
    return output.ToArray();
  }

  private static List<LeptonPartition> _ParseCompressedHeader(byte[] plain, LeptonReconstruction reconstruction) {
    var reader = new _HeaderReader(plain);
    if (!reader.TakeMarker("HDR"u8))
      throw new InvalidDataException("Lepton header does not start with HDR.");

    var rawHeaderSize = reader.UInt32();
    if (rawHeaderSize > MaxJpegFileSize)
      throw new InvalidDataException("Lepton JPEG header record is larger than any JPEG allowed.");
    reconstruction.RawHeader = reader.Take(rawHeaderSize, "JPEG header").ToArray();
    // Without trailing data the JPEG is taken to end with EOI; the size limit trims it when it did not.
    reconstruction.Garbage = [0xFF, 0xD9];

    var partitions = new List<LeptonPartition>();
    // A record marker cut short ends the records, as it does in the reference.
    while (reader.Remaining >= 3) {
      var marker = reader.Take(3, "marker");
      if (marker.SequenceEqual("P0D"u8))
        reconstruction.PadBit = reader.Byte();
      else if (marker.SequenceEqual("CRS"u8)) {
        var count = reader.UInt32();
        if (reconstruction.RestartCounts.Count + (long)count > LeptonFeatures.MaxScans)
          throw new InvalidDataException("Lepton restart count table is too large.");
        reconstruction.RestartCountsSet = true;
        for (var i = 0u; i < count; ++i)
          reconstruction.RestartCounts.Add(reader.UInt32());
      } else if (marker[..2].SequenceEqual("HH"u8)) {
        var count = marker[2];
        if (partitions.Count + count > MaxPartitions)
          throw new InvalidDataException("Lepton file has more than 16 partitions.");
        var first = partitions.Count;
        for (var i = 0; i < count; ++i) {
          var partition = new LeptonPartition {
            LumaStart = reader.UInt16(),
            SegmentSize = reader.UInt32(),
            OverhangByte = reader.Byte(),
            OverhangBits = reader.Byte(),
          };
          for (var j = 0; j < 3; ++j)
            partition.LastDc[j] = (short)reader.UInt16();
          reader.UInt16();
          partitions.Add(partition);
        }

        // As the reference: an end is known only inside one HH record; the very last is filled in later.
        for (var i = first + 1; i < partitions.Count; ++i)
          partitions[i - 1].LumaEnd = partitions[i].LumaStart;
      } else if (marker.SequenceEqual("FRS"u8)) {
        var count = reader.UInt32();
        if (reconstruction.RestartErrors.Length + (long)count > LeptonFeatures.MaxScans)
          throw new InvalidDataException("Lepton restart error table is too large.");
        reconstruction.RestartErrors = [.. reconstruction.RestartErrors, .. reader.Take(count, "restart errors")];
      } else if (marker.SequenceEqual("GRB"u8))
        reconstruction.Garbage = reader.Take(reader.UInt32(), "trailing data").ToArray();
      else if (marker.SequenceEqual("EEE"u8)) {
        reconstruction.MaxComponent = reader.UInt32();
        reconstruction.MaxBandPosition = reader.UInt32();
        var approximation = reader.UInt32();
        if (approximation > 255)
          throw new InvalidDataException("Lepton truncation record is invalid.");
        reconstruction.MaxSuccessiveApproximation = (byte)approximation;
        reconstruction.MaxDpos0 = reader.UInt32();
        reconstruction.MaxDpos1 = reader.UInt32();
        reconstruction.MaxDpos2 = reader.UInt32();
        reconstruction.MaxDpos3 = reader.UInt32();
        reconstruction.EarlyEof = true;
      } else if (marker.SequenceEqual("PGR"u8))
        throw new NotSupportedException("Lepton prefix trailing data (PGR) is not supported.");
      else
        throw new InvalidDataException("Lepton header holds an unknown record.");
    }

    return partitions;
  }

  private static void _FixPartitions(List<LeptonPartition> partitions, LeptonTruncation truncation, LeptonReconstruction reconstruction,
    uint jpegFileSize, int headerIndex) {
    if (partitions.Count is 0 or > MaxPartitions)
      throw new InvalidDataException($"Lepton file has {partitions.Count} partitions; 1 to 16 are allowed.");

    var maxLuma = truncation.CodedHeights[0];
    foreach (var partition in partitions) {
      partition.LumaStart = Math.Min(partition.LumaStart, maxLuma);
      partition.LumaEnd = Math.Min(partition.LumaEnd, maxLuma);
    }

    partitions[^1].LumaEnd = maxLuma;
    foreach (var partition in partitions)
      if (partition.LumaStart > partition.LumaEnd)
        throw new InvalidDataException("Lepton partition row ranges run backwards.");

    if (!reconstruction.EarlyEof)
      return;

    // A truncated file's last segment may be recorded too long; it can be no longer than what is left.
    var maxLast = (long)jpegFileSize - reconstruction.Garbage.Length - headerIndex - 2;
    for (var i = 0; i < partitions.Count - 1; ++i)
      maxLast -= partitions[i].SegmentSize;
    if (maxLast < 0)
      throw new InvalidDataException("Lepton segment sizes exceed the JPEG size.");
    if (partitions[^1].SegmentSize > maxLast)
      partitions[^1].SegmentSize = (uint)maxLast;
  }

  private static byte[] _BuildCompressedHeader(LeptonReconstruction reconstruction, LeptonPartition partition) {
    var output = new MemoryStream();
    var writer = new BinaryWriter(output);
    writer.Write("HDR"u8);
    writer.Write((uint)reconstruction.RawHeader.Length);
    writer.Write(reconstruction.RawHeader);
    writer.Write("P0D"u8);
    writer.Write((byte)(reconstruction.PadBit ?? 0));
    writer.Write("HH"u8);
    writer.Write((byte)1);
    writer.Write((ushort)partition.LumaStart);
    writer.Write(partition.SegmentSize);
    writer.Write(partition.OverhangByte);
    writer.Write(partition.OverhangBits);
    for (var i = 0; i < 4; ++i)
      writer.Write(i < 3 ? partition.LastDc[i] : (short)0);

    if (reconstruction.EarlyEof) {
      writer.Write("EEE"u8);
      writer.Write(reconstruction.MaxComponent);
      writer.Write(reconstruction.MaxBandPosition);
      writer.Write((uint)reconstruction.MaxSuccessiveApproximation);
      writer.Write(reconstruction.MaxDpos0);
      writer.Write(reconstruction.MaxDpos1);
      writer.Write(reconstruction.MaxDpos2);
      writer.Write(reconstruction.MaxDpos3);
    }

    if (reconstruction.Garbage.Length > 0) {
      writer.Write("GRB"u8);
      writer.Write((uint)reconstruction.Garbage.Length);
      writer.Write(reconstruction.Garbage);
    }

    writer.Flush();
    return output.ToArray();
  }

  /// <summary>Splits the partitions' interleaved packets back into one stream per partition.</summary>
  /// <remarks>
  /// A packet starts with a byte whose low nibble is the partition. Below 16 a two-byte length
  /// (minus one, little-endian) follows; otherwise bits 4-5 select 1024 &lt;&lt; (2 * n) bytes.
  /// </remarks>
  private static byte[][] _Demultiplex(ReadOnlySpan<byte> data, int partitionCount) {
    var streams = new MemoryStream[partitionCount];
    for (var i = 0; i < streams.Length; ++i)
      streams[i] = new MemoryStream();

    var at = 0;
    while (at < data.Length) {
      var marker = data[at++];
      var partition = marker & 15;
      if (partition >= partitionCount)
        throw new InvalidDataException($"Lepton packet names partition {partition} of {partitionCount}.");

      int length;
      if (marker < 16) {
        if (at + 2 > data.Length)
          throw new InvalidDataException("Lepton packet header is truncated.");
        length = data[at] + (data[at + 1] << 8) + 1;
        at += 2;
      } else
        length = 1024 << (2 * ((marker >> 4) & 3));

      if (at + length > data.Length)
        throw new InvalidDataException("Lepton packet runs past the end of the file.");
      streams[partition].Write(data.Slice(at, length));
      at += length;
    }

    var result = new byte[partitionCount][];
    for (var i = 0; i < result.Length; ++i)
      result[i] = streams[i].ToArray();
    return result;
  }

  private static void _Multiplex(MemoryStream output, byte[] stream) {
    const int chunk = 65536;
    for (var at = 0; at < stream.Length; at += chunk) {
      var length = Math.Min(chunk, stream.Length - at);
      if (length == chunk)
        output.WriteByte(0x30);
      else {
        output.WriteByte(0);
        output.WriteByte((byte)(length - 1));
        output.WriteByte((byte)((length - 1) >> 8));
      }

      output.Write(stream, at, length);
    }
  }

  /// <summary>Output that silently stops at the original file size, as the reference's does.</summary>
  private sealed class _LimitedOutput(long limit) {
    private readonly MemoryStream _stream = new();
    private long _left = limit;

    public void Write(ReadOnlySpan<byte> bytes) {
      var take = (int)Math.Min(bytes.Length, this._left);
      this._stream.Write(bytes[..take]);
      this._left -= take;
    }

    public void WriteUnlimited(ReadOnlySpan<byte> bytes) => this._stream.Write(bytes);

    public byte[] ToArray() => this._stream.ToArray();
  }

  private ref struct _HeaderReader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at;

    public readonly int Remaining => this._data.Length - this._at;

    public bool TakeMarker(ReadOnlySpan<byte> marker) {
      if (this._at + marker.Length > this._data.Length || !this._data.Slice(this._at, marker.Length).SequenceEqual(marker))
        return false;
      this._at += marker.Length;
      return true;
    }

    public ReadOnlySpan<byte> Take(long length, string what) {
      if (length > this._data.Length - this._at)
        throw new InvalidDataException($"Lepton header record ({what}) is truncated.");
      var result = this._data.Slice(this._at, (int)length);
      this._at += (int)length;
      return result;
    }

    public byte Byte() => this.Take(1, "byte")[0];
    public ushort UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(this.Take(2, "value"));
    public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(this.Take(4, "value"));
  }
}
