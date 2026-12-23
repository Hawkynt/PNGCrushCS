using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// The coding configuration a Toponoky stream carries after its BITMAPINFOHEADER: path, chroma
/// resampling and the two lossy quantiser steps.
/// </summary>
internal readonly record struct ToponokyConfiguration(bool Lossy, bool Fast, bool Resample, int LumaStep, int ChromaStep) {

  /// <summary>The vendor's stream format: 40-byte header, two version bytes, 20 configuration bytes, zeros.</summary>
  internal const int FORMAT_SIZE = 202;

  private const int _VERSION_OFFSET = BitmapInfoHeader.StructSize;
  private const int _RECORD_OFFSET = _VERSION_OFFSET + 2;
  private const int _RECORD_SIZE = 20;
  private const int _LARGEST_STEP = 255;

  /// <summary>The vendor's default, and what the encoder writes unless slow lossless is requested.</summary>
  public static ToponokyConfiguration FastLossless => new(false, true, false, 1, 1);

  /// <summary>
  /// Reads the configuration record at offset 42 of the stream format. The vendor decoder takes the
  /// path from it alone, so a stream without it cannot be decoded.
  /// </summary>
  public static ToponokyConfiguration Parse(ReadOnlySpan<byte> streamFormat, string codecName) {
    if (streamFormat.Length < _RECORD_OFFSET + _RECORD_SIZE)
      throw new InvalidDataException(
        $"A {codecName} stream format of {streamFormat.Length} byte(s) lacks the coding configuration the codec keeps at bytes "
        + $"{_RECORD_OFFSET} to {_RECORD_OFFSET + _RECORD_SIZE - 1}, after the BITMAPINFOHEADER; the frames cannot be decoded without it.");

    var record = streamFormat.Slice(_RECORD_OFFSET, _RECORD_SIZE);
    var lossy = BinaryPrimitives.ReadUInt32LittleEndian(record);
    var speed = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
    var resample = BinaryPrimitives.ReadUInt32LittleEndian(record[8..]);
    var lumaStep = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
    var chromaStep = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);

    if (lossy > 1 || speed > 1 || resample > 1)
      throw new NotSupportedException(
        $"{codecName} configuration (lossy {lossy}, speed {speed}, resample {resample}) is not one the vendor codec writes; each is 0 or 1.");
    if (lossy == 1 && speed == 0)
      throw new NotSupportedException($"{codecName} configuration selects lossy coding with speed 0, for which the vendor codec has no coder.");
    if (lossy == 1 && (lumaStep is 0 or > _LARGEST_STEP || chromaStep is 0 or > _LARGEST_STEP))
      throw new NotSupportedException(
        $"{codecName} lossy quantiser steps {lumaStep} and {chromaStep} are outside 1 to {_LARGEST_STEP}; the vendor writes 1, 3, 5 or 7.");

    return lossy == 0
      ? new(false, speed == 1, false, 1, 1)
      : new(true, true, resample == 1, (int)lumaStep, (int)chromaStep);
  }

  /// <summary>The 202-byte stream format the vendor encoder reports for this configuration.</summary>
  public byte[] StreamFormat(int width, int height, CodecTag tag) {
    var format = new byte[FORMAT_SIZE];
    new BitmapInfoHeader(
      HeaderSize: FORMAT_SIZE,
      Width: width,
      Height: height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)tag.Value),
      ImageSize: 0,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(format);

    format[_VERSION_OFFSET + 1] = 1;
    var record = format.AsSpan(_RECORD_OFFSET, _RECORD_SIZE);
    BinaryPrimitives.WriteUInt32LittleEndian(record, this.Lossy ? 1u : 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(record[4..], this.Fast ? 1u : 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(record[8..], this.Resample ? 1u : 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(record[12..], (uint)this.LumaStep);
    BinaryPrimitives.WriteUInt32LittleEndian(record[16..], (uint)this.ChromaStep);
    return format;
  }
}
