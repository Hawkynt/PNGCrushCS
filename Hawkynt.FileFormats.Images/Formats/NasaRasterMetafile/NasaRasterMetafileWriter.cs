using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.NasaRasterMetafile;

/// <summary>Writes NASA raster metafiles, after NASA-TM-102588 (1989), Appendix A and the skeleton writer of Appendix B.</summary>
public static class NasaRasterMetafileWriter {

  private const int _MAX_RUN = 0xFFF;

  public static byte[] ToBytes(NasaRasterMetafileFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Images.Count == 0)
      throw new ArgumentException("A raster metafile has at least one image.", nameof(file));

    var output = new _Output(file.IsBigEndian);
    foreach (var image in file.Images)
      _Image(output, image);

    return output.ToArray();
  }

  private static void _Image(_Output output, NasaRasterImage image) {
    var count = NasaRasterImage.CheckedArea(image.Width, image.Height);
    var channels = image.Channels.Count;
    if (channels is < 1 or > NasaRasterMetafileReader.MaxChannels)
      throw new ArgumentException($"An image has 1 to {NasaRasterMetafileReader.MaxChannels} channels.", nameof(image));

    // The header record: the 32-bit header opcode, then the words of A.1, the rest reserved.
    var header = new uint[NasaRasterMetafileReader.HeaderWords];
    header[1] = (uint)image.Width;
    header[2] = (uint)image.Height;
    header[3] = image.IsColorTable ? 1u : 0;
    header[4] = image.IsColor ? 1u : 0;
    header[5] = (uint)image.BitsPerEntry;
    header[6] = (uint)channels;
    header[7] = (uint)image.DataBits;
    for (var c = 0; c < channels; ++c)
      header[8 + c] = c < image.Background.Count ? (uint)image.Background[c] : 0;

    output.Word(NasaRasterMetafileReader.HeaderOpcode);
    output.Word(0);
    for (var i = 1; i < header.Length; ++i)
      output.Long(header[i]);

    if (image.ColorTable.Count > 0) {
      foreach (var value in image.ColorTable)
        output.Data(0xB, value);

      output.EndRecord();
    }

    for (var c = 0; c < channels; ++c) {
      var pixels = image.Channels[c];
      if (pixels.Length < count)
        throw new ArgumentException($"Channel {c} holds fewer than its {count} pixels.", nameof(image));

      var runTag = image.IsColorTable ? 0x3 : 0x2;
      output.Word(0x4000);
      for (var y = 0; y < image.Height; ++y) {
        var row = pixels.AsSpan(y * image.Width, image.Width);
        for (var x = 0; x < row.Length;) {
          var run = 1;
          while (x + run < row.Length && row[x + run] == row[x] && run < _MAX_RUN)
            ++run;

          if (run == 1)
            output.Data(0x1, row[x]);
          else {
            output.Data(0x0, run);
            output.Data(runTag, row[x]);
          }

          x += run;
        }

        output.Word(0x6000);
      }

      output.Word(0x7000);
      output.EndRecord();
    }
  }

  /// <summary>Words in the file's byte order, padded to whole records with NOP.</summary>
  private sealed class _Output(bool isBigEndian) {

    private readonly MemoryStream _stream = new();

    public void Word(ushort value) {
      Span<byte> bytes = stackalloc byte[2];
      if (isBigEndian)
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
      else
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);

      this._stream.Write(bytes);
    }

    public void Long(uint value) {
      Span<byte> bytes = stackalloc byte[4];
      if (isBigEndian)
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);

      this._stream.Write(bytes);
    }

    /// <summary>An opcode with its data; data above twelve bits is led by a continuation with the high twelve.</summary>
    public void Data(int tag, int value) {
      if (value is < 0 or > 0xFFFFFF)
        throw new ArgumentOutOfRangeException(nameof(value), "Raster metafile data has at most 24 bits.");

      if (value > 0xFFF)
        this.Word((ushort)(0xC000 | value >> 12));

      this.Word((ushort)(tag << 12 | value & 0xFFF));
    }

    public void EndRecord() {
      while (this._stream.Length % NasaRasterMetafileReader.RecordSize != 0)
        this.Word(NasaRasterMetafileReader.NoOperation);
    }

    public byte[] ToArray() {
      this.EndRecord();
      return this._stream.ToArray();
    }
  }
}
