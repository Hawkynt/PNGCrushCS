using System;
using System.IO;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.VideoGram;

/// <summary>A logical VGPixel operation and its optional three uninterpreted component symbols.</summary>
/// <remarks>
/// The bit reader is used for normalized logical codewords only. Neither packet byte order nor
/// predictor semantics are implied. The caller supplies the table selection and exact bit limit.
/// </remarks>
internal readonly record struct VideoGramToken(int Operation, int? FirstComponent, int? SecondComponent, int? ThirdComponent) {

  internal static VideoGramToken Read(ref MpegBitReader reader, int endBit, int table) {
    if (endBit < reader.BitPosition || endBit - reader.BitPosition > reader.BitsRemaining)
      throw new ArgumentOutOfRangeException(nameof(endBit));

    var operations = _Operations(table);

    // Work on a copy: even a partially read difference must not commit a new bit position.
    var cursor = reader;
    var operation = _Read(operations, ref cursor, endBit);
    var token = operation == 9
      ? new VideoGramToken(operation,
        _Read(VideoGramCodebooks.FirstComponent, ref cursor, endBit),
        _Read(VideoGramCodebooks.OtherComponents, ref cursor, endBit),
        _Read(VideoGramCodebooks.OtherComponents, ref cursor, endBit))
      : new VideoGramToken(operation, null, null, null);

    reader = cursor;
    return token;
  }

  internal void Write(MpegBitWriter writer, int table) {
    ArgumentNullException.ThrowIfNull(writer);
    var operation = _Code(_Operations(table), this.Operation);

    if (this.Operation != 9) {
      if (this.FirstComponent.HasValue || this.SecondComponent.HasValue || this.ThirdComponent.HasValue)
        throw new ArgumentException("Only a VideoGramPiX difference operation carries component symbols.");

      writer.WriteCode(operation);
      return;
    }

    // Validate the entire token before writing any bits to the destination.
    var first = _Code(VideoGramCodebooks.FirstComponent, this.FirstComponent);
    var second = _Code(VideoGramCodebooks.OtherComponents, this.SecondComponent);
    var third = _Code(VideoGramCodebooks.OtherComponents, this.ThirdComponent);
    writer.WriteCode(operation);
    writer.WriteCode(first);
    writer.WriteCode(second);
    writer.WriteCode(third);
  }

  private static MpegVlcTable _Operations(int table) => table switch {
    0 => VideoGramCodebooks.Intra,
    1 => VideoGramCodebooks.Inter,
    2 => VideoGramCodebooks.IntraWithRuns,
    3 => VideoGramCodebooks.InterWithRuns,
    _ => throw new ArgumentOutOfRangeException(nameof(table)),
  };

  private static string _Code(MpegVlcTable table, int? symbol) {
    foreach (var (code, value) in table.Entries)
      if (value == symbol)
        return code;

    throw new ArgumentException($"The VideoGramPiX codebook '{table.Name}' does not define symbol '{symbol}'.");
  }

  private static int _Read(MpegVlcTable table, ref MpegBitReader reader, int endBit) {
    if (reader.BitPosition >= endBit)
      throw new InvalidDataException("A VideoGramPiX logical token ends before its next codeword.");

    var symbol = table.Read(ref reader);
    if (reader.BitPosition > endBit)
      throw new InvalidDataException("A VideoGramPiX logical codeword extends beyond its bit limit.");

    return symbol;
  }
}
