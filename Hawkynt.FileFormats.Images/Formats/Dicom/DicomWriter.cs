using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileFormat.Jpeg;
using FileFormat.Jpeg2000;
using FileFormat.JpegLs;

namespace FileFormat.Dicom;

/// <summary>Assembles DICOM Part 10 files: native in implicit or explicit VR, little or big endian, deflated, or encapsulated with a lossless codec.</summary>
public static class DicomWriter {

  /// <summary>SOP Class UID for Secondary Capture.</summary>
  private const string _SOP_CLASS_UID = "1.2.840.10008.5.1.4.1.1.7";

  /// <summary>Placeholder SOP Instance UID, also written as the Media Storage SOP Instance UID.</summary>
  private const string _SOP_INSTANCE_UID = "1.2.3.4.5.6.7.8.9";

  /// <summary>Implementation Class UID (fictional, for writing).</summary>
  private const string _IMPL_CLASS_UID = "1.2.826.0.1.3680043.8.1234.1";

  private static readonly HashSet<string> _LongVrs = ["OB", "OD", "OF", "OL", "OV", "OW", "SQ", "SV", "UC", "UN", "UR", "UT", "UV"];

  /// <summary>Whether <see cref="ToBytes(DicomFile, DicomTransferSyntax)"/> can encode a transfer syntax at all.</summary>
  public static bool CanWrite(DicomTransferSyntax syntax) => syntax is DicomTransferSyntax.ExplicitVrLittleEndian
    or DicomTransferSyntax.ImplicitVrLittleEndian or DicomTransferSyntax.ExplicitVrBigEndian
    or DicomTransferSyntax.DeflatedExplicitVrLittleEndian or DicomTransferSyntax.EncapsulatedUncompressed
    or DicomTransferSyntax.RleLossless or DicomTransferSyntax.JpegLosslessSv1 or DicomTransferSyntax.JpegLsLossless
    or DicomTransferSyntax.Jpeg2000Lossless or DicomTransferSyntax.HtJpeg2000Lossless;

  /// <summary>Writes the file in its <see cref="DicomFile.TransferSyntax"/> when that can be encoded, Explicit VR Little Endian otherwise.</summary>
  public static byte[] ToBytes(DicomFile file)
    => ToBytes(file, CanWrite(file.TransferSyntax) ? file.TransferSyntax : DicomTransferSyntax.ExplicitVrLittleEndian);

  /// <summary>Writes the file in the given transfer syntax.</summary>
  /// <exception cref="NotSupportedException">The syntax is lossy or cannot hold this picture.</exception>
  public static byte[] ToBytes(DicomFile file, DicomTransferSyntax syntax) {
    if (!CanWrite(syntax))
      throw new NotSupportedException($"DICOM transfer syntax {syntax} is read-only here; the writer encodes only lossless syntaxes.");

    _Validate(file);
    var frames = file.FrameCount;
    var photometric = file.PhotometricInterpretation;
    byte[][]? fragments = null;
    if (DicomTransferSyntaxes.IsEncapsulated(syntax)) {
      fragments = new byte[frames][];
      for (var f = 0; f < frames; ++f)
        fragments[f] = _EncodeFrame(file, f, syntax, ref photometric);
    }

    using var ms = new MemoryStream();
    ms.Write(new byte[128]);
    ms.Write("DICM"u8);

    var meta = new Encoder(implicitVr: false, bigEndian: false);
    var metaBody = new Encoder(implicitVr: false, bigEndian: false);
    metaBody.Bytes(0x0002, 0x0001, "OB", [0x00, 0x01]);
    metaBody.Uid(0x0002, 0x0002, _SOP_CLASS_UID);
    metaBody.Uid(0x0002, 0x0003, _SOP_INSTANCE_UID);
    metaBody.Uid(0x0002, 0x0010, DicomTransferSyntaxes.Uid(syntax));
    metaBody.Uid(0x0002, 0x0012, _IMPL_CLASS_UID);
    var metaBytes = metaBody.ToArray();
    meta.UInt32(0x0002, 0x0000, (uint)metaBytes.Length);
    ms.Write(meta.ToArray());
    ms.Write(metaBytes);

    var dataset = new Encoder(DicomTransferSyntaxes.IsImplicitVr(syntax), DicomTransferSyntaxes.IsBigEndian(syntax));
    dataset.Uid(0x0008, 0x0016, _SOP_CLASS_UID);
    dataset.Uid(0x0008, 0x0018, _SOP_INSTANCE_UID);
    dataset.UInt16(0x0028, 0x0002, (ushort)file.SamplesPerPixel);
    dataset.Text(0x0028, 0x0004, "CS", _PhotometricToString(photometric));
    if (file.SamplesPerPixel > 1)
      dataset.UInt16(0x0028, 0x0006, 0);
    if (frames > 1)
      dataset.Text(0x0028, 0x0008, "IS", frames.ToString(CultureInfo.InvariantCulture));
    dataset.UInt16(0x0028, 0x0010, (ushort)file.Height);
    dataset.UInt16(0x0028, 0x0011, (ushort)file.Width);
    dataset.UInt16(0x0028, 0x0100, (ushort)file.BitsAllocated);
    dataset.UInt16(0x0028, 0x0101, (ushort)file.BitsStored);
    dataset.UInt16(0x0028, 0x0102, (ushort)(file.BitsStored - 1));
    dataset.UInt16(0x0028, 0x0103, (ushort)file.PixelRepresentation);
    if (file.WindowCenter != 0.0 || file.WindowWidth != 0.0) {
      dataset.Text(0x0028, 0x1050, "DS", _Decimal(file.WindowCenter));
      dataset.Text(0x0028, 0x1051, "DS", _Decimal(file.WindowWidth));
    }

    if (file.RescaleIntercept is { } intercept)
      dataset.Text(0x0028, 0x1052, "DS", _Decimal(intercept));
    if (file.RescaleSlope is { } slope)
      dataset.Text(0x0028, 0x1053, "DS", _Decimal(slope));

    if (photometric == DicomPhotometricInterpretation.PaletteColor)
      _WritePalettes(dataset, file);

    if (fragments != null)
      dataset.Encapsulated(fragments);
    else {
      var bytes = _NativeBytes(file);
      var vr = file.BitsAllocated <= 8 ? "OB" : "OW";
      dataset.Pixels(vr, bytes, file.BitsAllocated);
    }

    var body = dataset.ToArray();
    if (syntax == DicomTransferSyntax.DeflatedExplicitVrLittleEndian) {
      using var deflated = new MemoryStream();
      using (var deflater = new DeflateStream(deflated, CompressionLevel.Optimal, leaveOpen: true))
        deflater.Write(body);

      if ((deflated.Length & 1) != 0)
        deflated.WriteByte(0);

      body = deflated.ToArray();
    }

    ms.Write(body);
    return ms.ToArray();
  }

  private static void _Validate(DicomFile file) {
    if (file.Width is < 1 or > 65535 || file.Height is < 1 or > 65535)
      throw new ArgumentException($"A DICOM image is 1 to 65535 pixels a side, not {file.Width} x {file.Height}.", nameof(file));
    if (file.BitsAllocated is not (1 or 8 or 16 or 32))
      throw new ArgumentException($"BitsAllocated must be 1, 8, 16 or 32, not {file.BitsAllocated}.", nameof(file));
    if (file.BitsStored < 1 || file.BitsStored > file.BitsAllocated)
      throw new ArgumentException($"BitsStored {file.BitsStored} does not fit BitsAllocated {file.BitsAllocated}.", nameof(file));
    if (file.SamplesPerPixel is not (1 or 3))
      throw new ArgumentException($"SamplesPerPixel must be 1 or 3, not {file.SamplesPerPixel}.", nameof(file));
    if (file.PhotometricInterpretation is DicomPhotometricInterpretation.YbrFull422 or DicomPhotometricInterpretation.YbrPartial422 or DicomPhotometricInterpretation.YbrPartial420)
      throw new NotSupportedException($"Pixel data in {file.PhotometricInterpretation} is held at full resolution here and cannot be written subsampled; convert it to YBR_FULL or RGB.");
    if (file.PixelData == null)
      throw new ArgumentException("The DICOM image has no pixel data.", nameof(file));

    var needed = file.BitsAllocated == 1
      ? ((long)file.Width * file.Height * file.SamplesPerPixel * file.FrameCount + 7) / 8
      : (long)file.Width * file.Height * file.SamplesPerPixel * (file.BitsAllocated / 8) * file.FrameCount;
    if (file.PixelData.Length < needed)
      throw new ArgumentException($"The pixel data holds {file.PixelData.Length} bytes; {file.FrameCount} frames need {needed}.", nameof(file));
  }

  private static byte[] _NativeBytes(DicomFile file) {
    var needed = file.BitsAllocated == 1
      ? ((long)file.Width * file.Height * file.SamplesPerPixel * file.FrameCount + 7) / 8
      : (long)file.Width * file.Height * file.SamplesPerPixel * (file.BitsAllocated / 8) * file.FrameCount;
    return file.PixelData.Length == needed ? file.PixelData : file.PixelData[..(int)needed];
  }

  private static byte[] _EncodeFrame(DicomFile file, int frame, DicomTransferSyntax syntax, ref DicomPhotometricInterpretation photometric) {
    if (file.BitsAllocated == 1)
      throw new NotSupportedException("One-bit pixel data can only be written native.");

    var bytesPerSample = file.BitsAllocated / 8;
    var frameBytes = file.Width * file.Height * file.SamplesPerPixel * bytesPerSample;
    var native = file.PixelData.AsSpan(frame * frameBytes, frameBytes);
    switch (syntax) {
      case DicomTransferSyntax.EncapsulatedUncompressed:
        return native.ToArray();

      case DicomTransferSyntax.RleLossless:
        return DicomRle.Encode(native, file.Width, file.Height, file.SamplesPerPixel, file.BitsAllocated);

      case DicomTransferSyntax.JpegLosslessSv1: {
        if (file.BitsAllocated > 16 || file.BitsStored < 2)
          throw new NotSupportedException("Lossless JPEG holds 2 to 16 bits a sample.");

        return JpegLosslessEncoder.Encode(_StoredPatterns(file, native), file.Width, file.Height, file.SamplesPerPixel, file.BitsStored, 1, 0);
      }

      case DicomTransferSyntax.JpegLsLossless: {
        if (file.BitsAllocated > 16 || file.BitsStored < 2)
          throw new NotSupportedException("JPEG-LS holds 2 to 16 bits a sample.");

        var samples = _StoredPatterns(file, native);
        var wide = file.BitsStored > 8;
        var pixels = new byte[samples.Length * (wide ? 2 : 1)];
        for (var i = 0; i < samples.Length; ++i)
          if (wide)
            BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(i * 2), samples[i]);
          else
            pixels[i] = (byte)samples[i];

        return JpegLsWriter.ToBytes(new JpegLsFile {
          Width = file.Width,
          Height = file.Height,
          BitsPerSample = file.BitsStored,
          ComponentCount = file.SamplesPerPixel,
          PixelData = pixels,
        });
      }

      default: {
        if (file.BitsAllocated != 8 || file.PixelRepresentation != 0)
          throw new NotSupportedException("The JPEG 2000 writer encodes 8-bit unsigned samples only.");
        if (file.SamplesPerPixel == 3 && file.PhotometricInterpretation != DicomPhotometricInterpretation.Rgb)
          throw new NotSupportedException("A three-sample JPEG 2000 frame is written from RGB, which the reversible component transform turns into YBR_RCT.");

        var codestream = Jpeg2000Writer.ToCodestreamBytes(new Jpeg2000File {
          Width = file.Width,
          Height = file.Height,
          ComponentCount = file.SamplesPerPixel,
          BitsPerComponent = file.BitsStored,
          PixelData = native.ToArray(),
          HighThroughput = syntax == DicomTransferSyntax.HtJpeg2000Lossless,
        });
        if (file.SamplesPerPixel == 3)
          photometric = DicomPhotometricInterpretation.YbrRct;

        return codestream;
      }
    }
  }

  /// <summary>One frame's samples as unsigned BitsStored-bit patterns, as the JPEG family codes them.</summary>
  private static ushort[] _StoredPatterns(DicomFile file, ReadOnlySpan<byte> native) {
    var bytesPerSample = file.BitsAllocated / 8;
    var count = native.Length / bytesPerSample;
    var mask = (1 << file.BitsStored) - 1;
    var samples = new ushort[count];
    for (var i = 0; i < count; ++i)
      samples[i] = (ushort)((bytesPerSample == 1 ? native[i] : BinaryPrimitives.ReadUInt16LittleEndian(native[(i * 2)..])) & mask);

    return samples;
  }

  private static void _WritePalettes(Encoder dataset, DicomFile file) {
    ushort[]?[] tables = [file.RedPalette, file.GreenPalette, file.BluePalette];
    if (tables[0] is not { Length: > 0 } || tables[1]?.Length != tables[0]!.Length || tables[2]?.Length != tables[0]!.Length)
      throw new ArgumentException("A PALETTE COLOR image needs three Palette Color LUTs of the same length.", nameof(file));

    var entries = tables[0]!.Length;
    if (entries > 65536)
      throw new ArgumentException("A Palette Color LUT has at most 65536 entries.", nameof(file));

    var bits = file.PaletteBits > 8 ? 16 : 8;
    for (var c = 0; c < 3; ++c) {
      dataset.UInt16s(0x0028, (ushort)(0x1101 + c), [(ushort)(entries == 65536 ? 0 : entries), (ushort)file.PaletteFirstMapped, (ushort)bits]);
      var table = tables[c]!;
      var words = new byte[entries * 2];
      for (var i = 0; i < entries; ++i)
        if (dataset.BigEndian)
          BinaryPrimitives.WriteUInt16BigEndian(words.AsSpan(i * 2), table[i]);
        else
          BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(i * 2), table[i]);

      dataset.Bytes(0x0028, (ushort)(0x1201 + c), "OW", words);
    }
  }

  private static string _Decimal(double value) {
    var text = value.ToString("R", CultureInfo.InvariantCulture);
    return text.Length <= 16 ? text : value.ToString("G10", CultureInfo.InvariantCulture);
  }

  private static string _PhotometricToString(DicomPhotometricInterpretation value) => value switch {
    DicomPhotometricInterpretation.Monochrome1 => "MONOCHROME1",
    DicomPhotometricInterpretation.Monochrome2 => "MONOCHROME2",
    DicomPhotometricInterpretation.Rgb => "RGB",
    DicomPhotometricInterpretation.PaletteColor => "PALETTE COLOR",
    DicomPhotometricInterpretation.YbrFull => "YBR_FULL",
    DicomPhotometricInterpretation.YbrIct => "YBR_ICT",
    DicomPhotometricInterpretation.YbrRct => "YBR_RCT",
    _ => "MONOCHROME2",
  };

  /// <summary>Writes data elements in one VR encoding and byte order.</summary>
  private sealed class Encoder(bool implicitVr, bool bigEndian) {
    private readonly MemoryStream _stream = new();

    public bool BigEndian => bigEndian;

    public byte[] ToArray() => _stream.ToArray();

    public void UInt16(ushort group, ushort element, ushort value) => UInt16s(group, element, [value]);

    public void UInt16s(ushort group, ushort element, ushort[] values) {
      var bytes = new byte[values.Length * 2];
      for (var i = 0; i < values.Length; ++i)
        _Write16(bytes.AsSpan(i * 2), values[i]);

      Bytes(group, element, "US", bytes);
    }

    public void UInt32(ushort group, ushort element, uint value) {
      var bytes = new byte[4];
      if (bigEndian)
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);

      Bytes(group, element, "UL", bytes);
    }

    public void Uid(ushort group, ushort element, string uid) {
      var bytes = Encoding.ASCII.GetBytes(uid);
      if ((bytes.Length & 1) != 0)
        Array.Resize(ref bytes, bytes.Length + 1);

      Bytes(group, element, "UI", bytes);
    }

    public void Text(ushort group, ushort element, string vr, string text) {
      if ((text.Length & 1) != 0)
        text += " ";

      Bytes(group, element, vr, Encoding.ASCII.GetBytes(text));
    }

    /// <summary>Native pixel data; big-endian syntaxes swap each OW word (or wider sample) into network order.</summary>
    public void Pixels(string vr, byte[] data, int bitsAllocated) {
      var bytes = data;
      if (bigEndian && vr == "OW") {
        bytes = data[..];
        var unit = bitsAllocated / 8;
        for (var i = 0; i + unit <= bytes.Length; i += unit)
          Array.Reverse(bytes, i, unit);
      }

      if ((bytes.Length & 1) != 0) {
        var padded = new byte[bytes.Length + 1];
        bytes.CopyTo(padded, 0);
        bytes = padded;
      }

      Bytes(0x7FE0, 0x0010, vr, bytes);
    }

    /// <summary>Encapsulated pixel data: a Basic Offset Table (filled for several frames), one fragment a frame, the sequence delimiter.</summary>
    public void Encapsulated(byte[][] frames) {
      _Header(0x7FE0, 0x0010, "OB", 0xFFFFFFFF);
      var table = new byte[frames.Length > 1 ? frames.Length * 4 : 0];
      var offset = 0u;
      for (var i = 0; i < frames.Length && table.Length > 0; ++i) {
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(i * 4), offset);
        offset += 8u + (uint)((frames[i].Length + 1) & ~1);
      }

      _Item(table);
      foreach (var frame in frames)
        _Item(frame);

      _Tag(0xFFFE, 0xE0DD);
      _Raw32(0);
    }

    private void _Item(byte[] data) {
      _Tag(0xFFFE, 0xE000);
      _Raw32((uint)((data.Length + 1) & ~1));
      _stream.Write(data);
      if ((data.Length & 1) != 0)
        _stream.WriteByte(0);
    }

    public void Bytes(ushort group, ushort element, string vr, byte[] value) {
      _Header(group, element, vr, (uint)value.Length);
      _stream.Write(value);
    }

    private void _Header(ushort group, ushort element, string vr, uint length) {
      _Tag(group, element);
      if (implicitVr) {
        _Raw32(length);
        return;
      }

      _stream.Write(Encoding.ASCII.GetBytes(vr));
      if (_LongVrs.Contains(vr)) {
        _stream.WriteByte(0);
        _stream.WriteByte(0);
        _Raw32(length);
        return;
      }

      Span<byte> buffer = stackalloc byte[2];
      _Write16(buffer, (ushort)length);
      _stream.Write(buffer);
    }

    private void _Tag(ushort group, ushort element) {
      Span<byte> buffer = stackalloc byte[4];
      _Write16(buffer, group);
      _Write16(buffer[2..], element);
      _stream.Write(buffer);
    }

    private void _Raw32(uint value) {
      Span<byte> buffer = stackalloc byte[4];
      if (bigEndian)
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);

      _stream.Write(buffer);
    }

    private void _Write16(Span<byte> target, ushort value) {
      if (bigEndian)
        BinaryPrimitives.WriteUInt16BigEndian(target, value);
      else
        BinaryPrimitives.WriteUInt16LittleEndian(target, value);
    }
  }
}
