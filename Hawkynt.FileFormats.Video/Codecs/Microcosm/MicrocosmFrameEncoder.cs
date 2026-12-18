using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>Whether the Microcosm encoder tries a coding tool: never, always, or both ways.</summary>
internal enum MicrocosmTrial {
  /// <summary>Only without the tool.</summary>
  Off = 1,

  /// <summary>Only with the tool.</summary>
  On = 2,

  /// <summary>Both ways, keeping the smaller; after five frames only the one that has been smaller so far.</summary>
  Automatic = 3,
}

/// <summary>
/// Writes Microcosm frames by the vendor encoder's own decision procedure: colour transform or not,
/// prediction or not, and the storage method of each plane, keeping the smallest result.
/// </summary>
/// <remarks>
/// Written from <c>microcosm-codec-spec.md</c>, section "Encoder decision procedure". The procedure
/// keeps running totals over the first five frames of a sequence and afterwards stops trying the
/// alternative that lost, so an encoder object codes one sequence. The default layout is the one the
/// public sample was written in (frame flags without bits 0 and 3, two zero bytes after the range
/// coder's final byte); the layout of the 1.3 encoder found in the vendor's binaries (flags bits 0 and 3
/// set, three zero bytes, little-endian sixteen-bit raw planes) can be selected. The vendor's demo
/// watermark is never drawn.
/// </remarks>
internal sealed class MicrocosmFrameEncoder {

  private const int _AUTOMATIC_FRAMES = 5;
  private const uint _PLANE_RESERVED = 0;

  private readonly int _width;
  private readonly int _height;
  private readonly int _channels;
  private readonly int _bits;
  private readonly MicrocosmTrial _transform;
  private readonly MicrocosmTrial _prediction;
  private readonly bool _versionOneThree;
  private readonly long[] _frameTotals = new long[2];
  private readonly long[] _planeTotals = new long[2];
  private readonly MicrocosmRangeCoder _coder = new(decoding: false);
  private int _count;

  /// <summary>Builds an encoder for one sequence of pictures of one geometry and sample layout.</summary>
  public MicrocosmFrameEncoder(int width, int height, int channels, int bits, string codecName,
    MicrocosmTrial transform = MicrocosmTrial.Automatic, MicrocosmTrial prediction = MicrocosmTrial.Automatic,
    bool versionOneThree = false) {
    MicrocosmFrameDecoder.CheckGeometry(width, height, codecName);
    if (channels is not (1 or 3 or 4) || bits is not (8 or 16))
      throw new NotSupportedException($"{codecName} codes 1, 3 or 4 channels of 8 or 16 bits; {channels}x{bits} was asked for.");

    this._width = width;
    this._height = height;
    this._channels = channels;
    this._bits = bits;
    this._transform = transform;
    this._prediction = prediction;
    this._versionOneThree = versionOneThree;
  }

  /// <summary>
  /// Codes one picture given as interleaved samples (R, G, B[, A] or Y per pixel, top row first), each
  /// within the sample width.
  /// </summary>
  public byte[] Encode(ReadOnlySpan<ushort> samples) {
    var pixels = this._width * this._height;
    if (samples.Length != pixels * this._channels)
      throw new InvalidDataException($"A Microcosm picture needs {pixels * this._channels} samples; {samples.Length} were given.");

    var automatic = (this._transform == MicrocosmTrial.Automatic || this._prediction == MicrocosmTrial.Automatic)
      && this._count < _AUTOMATIC_FRAMES;
    (byte[] Body, long Total, int Flags, int Variant, long[] Sums)? best = null;
    int[] variants = this._channels > 2 ? [1, 0] : [0];
    foreach (var variant in variants) {
      if (this._transform == MicrocosmTrial.Automatic && this._count >= _AUTOMATIC_FRAMES) {
        if (_LostBefore(this._frameTotals, variant))
          continue;
      } else if (this._transform != MicrocosmTrial.Automatic && (int)this._transform != variant + 1 && this._channels >= 3)
        continue;

      var planes = this._Planes(samples, variant == 1);
      var sums = new long[2];
      var flags = this._versionOneThree ? 9 : 0;
      var blobs = new byte[planes.Length][];
      long total = MicrocosmFrameDecoder.FRAME_HEADER_SIZE;
      for (var p = 0; p < planes.Length; ++p) {
        var (blob, method, predicted) = this._EncodePlane(planes[p], sums);
        blobs[p] = blob;
        total += blob.Length;
        if ((method & 0x8000) != 0)
          flags |= 2;
        if (predicted)
          flags |= 4;
      }

      if (automatic)
        this._frameTotals[variant] += total;
      if (best == null || total < best.Value.Total)
        best = (_Concatenate(blobs, total), total, flags, variant, sums);
    }

    var (body, frameSize, frameFlags, kept, keptSums) = best!.Value;
    BinaryPrimitives.WriteUInt32BigEndian(body, MicrocosmFrameDecoder.FRAME_VERSION);
    BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(4), checked((uint)frameSize));
    body[11] = (byte)frameFlags;
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(14), (ushort)this._channels);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(16), (ushort)this._channels);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(18), (ushort)this._bits);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(20), (ushort)kept);
    if (automatic) {
      this._planeTotals[0] += keptSums[0];
      this._planeTotals[1] += keptSums[1];
      ++this._count;
    }

    return body;
  }

  /// <summary>Whether some other alternative has a nonzero running total below this one's.</summary>
  private static bool _LostBefore(long[] totals, int index) {
    foreach (var total in totals)
      if (total != 0 && total < totals[index])
        return true;
    return false;
  }

  private static byte[] _Concatenate(byte[][] blobs, long total) {
    var frame = new byte[total];
    var at = MicrocosmFrameDecoder.FRAME_HEADER_SIZE;
    foreach (var blob in blobs) {
      blob.CopyTo(frame, at);
      at += blob.Length;
    }

    return frame;
  }

  private ushort[][] _Planes(ReadOnlySpan<ushort> samples, bool transform) {
    var pixels = this._width * this._height;
    var planes = new ushort[this._channels][];
    for (var c = 0; c < this._channels; ++c)
      planes[c] = new ushort[pixels];

    for (var i = 0; i < pixels; ++i) {
      var at = i * this._channels;
      if (this._channels == 1) {
        planes[0][i] = samples[at];
        continue;
      }

      if (transform) {
        var (p0, p1, p2) = MicrocosmPrediction.ForwardColour(samples[at], samples[at + 1], samples[at + 2], this._bits);
        planes[0][i] = (ushort)p0;
        planes[1][i] = (ushort)p1;
        planes[2][i] = (ushort)p2;
      } else {
        planes[0][i] = samples[at];
        planes[1][i] = samples[at + 1];
        planes[2][i] = samples[at + 2];
      }

      if (this._channels == 4)
        planes[3][i] = samples[at + 3];
    }

    return planes;
  }

  /// <summary>Codes one plane: predicted first, then not, each with the storage the procedure picks.</summary>
  private (byte[] Blob, int Method, bool Predicted) _EncodePlane(ushort[] plane, long[] sums) {
    var rawSize = plane.Length * (this._bits / 8);
    var trailingZeros = this._versionOneThree ? 3 : 2;
    (int Size, int Method, bool Predicted, byte[] Table, byte[] Payload)? best = null;
    foreach (var predicted in (ReadOnlySpan<bool>)[true, false]) {
      var index = predicted ? 1 : 0;
      if (this._prediction == MicrocosmTrial.Automatic) {
        if (this._count >= _AUTOMATIC_FRAMES && _LostBefore(this._planeTotals, index))
          continue;
      } else if ((int)this._prediction != index + 1)
        continue;

      var table = predicted ? MicrocosmPrediction.ChooseTable(plane, this._width, this._height, this._bits) : new byte[6];
      var values = predicted ? MicrocosmPrediction.Forward(plane, this._width, this._height, this._bits, table) : plane;
      var estimate = this._prediction == MicrocosmTrial.Automatic ? 0 : this._RunLengthSize(values);
      (int Size, int Method, byte[] Payload)? candidate = null;
      if (estimate < rawSize) {
        var coded = this._coder.Encode(values, this._bits, segmented: true, trailingZeros, rawSize);
        if (coded != null && coded.Length < rawSize)
          candidate = (coded.Length, MicrocosmFrameDecoder.METHOD_RLE_RANGE, coded);
        else if (estimate != 0)
          candidate = (estimate, MicrocosmFrameDecoder.METHOD_RLE_RAW, this._RunLengthPayload(values));
      } else {
        var coded = this._coder.Encode(values, this._bits, segmented: false, trailingZeros, rawSize);
        if (coded != null && coded.Length < rawSize)
          candidate = (coded.Length, MicrocosmFrameDecoder.METHOD_RANGE, coded);
      }

      candidate ??= (rawSize, MicrocosmFrameDecoder.METHOD_RAW, this._RawPayload(values));
      sums[index] += candidate.Value.Size;
      if (best == null || candidate.Value.Size < best.Value.Size)
        best = (candidate.Value.Size, candidate.Value.Method, predicted, table, candidate.Value.Payload);
    }

    var (_, method, keptPredicted, keptTable, payload) = best!.Value;
    var padded = (payload.Length + 3) & ~3;
    var blob = new byte[MicrocosmFrameDecoder.PLANE_HEADER_SIZE + padded];
    BinaryPrimitives.WriteUInt32BigEndian(blob, MicrocosmFrameDecoder.PLANE_VERSION_TABLE);
    BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(4), (uint)blob.Length);
    BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(8), _PLANE_RESERVED);
    BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(12), (ushort)method);
    BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(14), keptPredicted ? (ushort)1 : (ushort)0);
    if (keptPredicted)
      keptTable.CopyTo(blob, 16);
    payload.CopyTo(blob, MicrocosmFrameDecoder.PLANE_HEADER_SIZE);
    return (blob, method, keptPredicted);
  }

  /// <summary>The bytes method 0x8000 would store: two words a run, one plus the count a literal stretch.</summary>
  private int _RunLengthSize(ReadOnlySpan<ushort> values) {
    var words = 0;
    for (var at = 0; at < values.Length;) {
      var length = MicrocosmRangeCoder.NextSegment(values, at, this._bits, out var run);
      words += run ? 2 : 1 + length;
      at += length;
    }

    return words * (this._bits / 8);
  }

  private byte[] _RunLengthPayload(ReadOnlySpan<ushort> values) {
    var words = new ushort[this._RunLengthSize(values) / (this._bits / 8)];
    var runOffset = this._bits == 8 ? 0x7D : 0x7FFD;
    var written = 0;
    for (var at = 0; at < values.Length;) {
      var length = MicrocosmRangeCoder.NextSegment(values, at, this._bits, out var run);
      if (run) {
        words[written++] = (ushort)(length + runOffset);
        words[written++] = values[at];
      } else {
        words[written++] = (ushort)(length - 1);
        values.Slice(at, length).CopyTo(words.AsSpan(written));
        written += length;
      }

      at += length;
    }

    return this._RawPayload(words);
  }

  /// <summary>
  /// Samples as stored by methods 0 and 0x8000: bytes, or sixteen-bit words little-endian in the 1.3
  /// layout (which flags it) and big-endian otherwise.
  /// </summary>
  private byte[] _RawPayload(ReadOnlySpan<ushort> words) {
    if (this._bits == 8) {
      var bytes = new byte[words.Length];
      for (var i = 0; i < words.Length; ++i)
        bytes[i] = (byte)words[i];
      return bytes;
    }

    var data = new byte[words.Length * 2];
    for (var i = 0; i < words.Length; ++i)
      if (this._versionOneThree)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), words[i]);
      else
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), words[i]);
    return data;
  }
}
