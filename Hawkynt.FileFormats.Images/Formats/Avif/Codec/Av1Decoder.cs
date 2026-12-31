using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Avif.Codec;

/// <summary>A picture the decoder put out, with the headers that say how to interpret it.</summary>
/// <param name="Sequence">The sequence header the frame was decoded with.</param>
/// <param name="Frame">The header of the frame.</param>
/// <param name="Picture">The samples after super-resolution, all filters and film grain.</param>
internal sealed record Av1DecodeResult(Av1SequenceHeader Sequence, Av1FrameHeader Frame, Av1DecodedFrame Picture);

/// <summary>
/// The decoding process of AV1 section 7 over a stream of OBUs. It keeps the sequence header and the
/// eight reference slots between calls, so the temporal units of a film are passed in one after another.
/// </summary>
/// <remarks>
/// Operating point zero is decoded: it holds every layer of a scalable stream. Of the frames a scalable
/// temporal unit shows, the one of the highest spatial layer is put out.
/// </remarks>
internal sealed class Av1Decoder {

  /// <summary>The largest picture taken, in luma samples: 16384 by 16384.</summary>
  private const long _MAX_SAMPLES = 1L << 28;

  private readonly Av1ReferenceFrame?[] _slots = new Av1ReferenceFrame?[Av1Constants.NumRefFrames];
  private Av1SequenceHeader? _sequence;
  private _CodedFrame? _current;

  /// <summary>Whether film grain is added to the pictures put out.</summary>
  public bool ApplyFilmGrain { get; init; } = true;

  /// <summary>Whether every shown frame of a scalable stream is put out instead of the best layer of
  /// each temporal unit.</summary>
  public bool OutputAllLayers { get; init; }

  /// <summary>The last sequence header seen.</summary>
  public Av1SequenceHeader? Sequence => this._sequence;

  /// <summary>Decodes whole OBUs, usually one temporal unit, and returns the pictures they show in
  /// output order.</summary>
  /// <exception cref="InvalidDataException">The stream is damaged. The decoder can go on with a later
  /// key frame.</exception>
  public IReadOnlyList<Av1DecodeResult> Decode(byte[] data, int offset, int length) {
    ArgumentNullException.ThrowIfNull(data);
    var output = new List<Av1DecodeResult>();
    var layers = new List<(int SpatialId, Av1DecodeResult Result)>();
    try {
      var end = offset + length;
      while (offset < end) {
        var obu = Av1ObuParser.ParseSingleObu(data, offset, end - offset);
        if (obu.TotalSize > end - offset)
          throw new InvalidDataException("AV1: an OBU runs past the end of the data.");

        if (obu.Type == Av1ObuType.TemporalDelimiter)
          _Flush(output, layers);
        this._DecodeObu(data, obu, output, layers);
        offset += obu.TotalSize;
      }

      if (this._current is not null)
        throw new InvalidDataException("AV1: the data ends inside a frame.");
    } catch (Exception exception) when (exception is InvalidOperationException or IndexOutOfRangeException or ArgumentException or OverflowException) {
      throw new InvalidDataException("AV1: the stream is damaged. " + exception.Message, exception);
    } finally {
      this._current = null;
    }

    _Flush(output, layers);
    return output;
  }

  private static void _Flush(List<Av1DecodeResult> output, List<(int SpatialId, Av1DecodeResult Result)> layers) {
    if (layers.Count == 0)
      return;

    var best = layers[0];
    foreach (var layer in layers)
      if (layer.SpatialId >= best.SpatialId)
        best = layer;
    output.Add(best.Result);
    layers.Clear();
  }

  private void _DecodeObu(
    byte[] data, Av1Obu obu, List<Av1DecodeResult> output, List<(int SpatialId, Av1DecodeResult Result)> layers) {
    switch (obu.Type) {
      case Av1ObuType.TemporalDelimiter:
        this._current = null;
        return;

      case Av1ObuType.SequenceHeader:
        this._sequence = Av1SequenceHeader.Parse(data, obu.PayloadOffset, obu.PayloadSize);
        return;

      case Av1ObuType.FrameHeader or Av1ObuType.Frame or Av1ObuType.TileGroup or Av1ObuType.RedundantFrameHeader:
        break;

      default:
        return;
    }

    var seq = this._sequence ?? throw new InvalidDataException("AV1: a frame comes before any sequence header.");
    var operatingPoint = seq.OperatingPointIdc[0];
    if (operatingPoint != 0 && obu.HasExtension
        && ((operatingPoint >> obu.TemporalId & 1) == 0 || (operatingPoint >> (obu.SpatialId + 8) & 1) == 0))
      return;

    var tiles = obu.PayloadOffset;
    var tilesLength = obu.PayloadSize;
    if (obu.Type != Av1ObuType.TileGroup) {
      // Within a frame a second header only repeats the first.
      if (this._current is not null) {
        if (obu.Type == Av1ObuType.Frame)
          throw new InvalidDataException("AV1: a frame starts before the tiles of the last one are complete.");
        return;
      }

      if (obu.Type == Av1ObuType.RedundantFrameHeader)
        return;

      var fh = Av1FrameHeader.Parse(data, obu.PayloadOffset, obu.PayloadSize, seq, this._slots, obu.TemporalId, obu.SpatialId);
      if (fh.ShowExistingFrame) {
        this._ShowExisting(fh, obu.SpatialId, output, layers);
        return;
      }

      this._current = this._BeginFrame(seq, fh, obu.SpatialId);
      if (obu.Type == Av1ObuType.FrameHeader)
        return;

      tiles += fh.TileDataOffset;
      tilesLength -= fh.TileDataOffset;
    }

    if (this._current is not { } current)
      throw new InvalidDataException("AV1: a tile group comes before any frame header.");
    if (!current.DecodeTileGroup(data, tiles, tilesLength))
      return;

    this._current = null;
    var frame = current.Finish(seq);
    for (var i = 0; i < this._slots.Length; ++i)
      if ((frame.Header.RefreshFrameFlags >> i & 1) != 0)
        this._slots[i] = frame;
    if (frame.Header.ShowFrame)
      this._Show(frame, current.SpatialId, output, layers);
  }

  private void _ShowExisting(
    Av1FrameHeader fh, int spatialId, List<Av1DecodeResult> output, List<(int SpatialId, Av1DecodeResult Result)> layers) {
    var shown = this._slots[fh.FrameToShow] ?? throw new InvalidDataException("AV1: the frame to show was never decoded.");
    if (shown.Header.FrameType == Av1FrameType.Key)
      Array.Fill(this._slots, shown);
    this._Show(shown, spatialId, output, layers);
  }

  private void _Show(
    Av1ReferenceFrame frame, int spatialId, List<Av1DecodeResult> output, List<(int SpatialId, Av1DecodeResult Result)> layers) {
    var picture = this.ApplyFilmGrain && frame.Header.FilmGrain is { } grain
      ? Av1FilmGrain.Apply(frame.Picture, frame.Sequence, grain)
      : frame.Picture;
    var result = new Av1DecodeResult(frame.Sequence, frame.Header, picture);
    if (this.OutputAllLayers || frame.Sequence.OperatingPointIdc[0] == 0)
      output.Add(result);
    else
      layers.Add((spatialId, result));
  }

  private _CodedFrame _BeginFrame(Av1SequenceHeader seq, Av1FrameHeader fh, int spatialId) {
    if ((long)fh.UpscaledWidth * fh.FrameHeight > _MAX_SAMPLES)
      throw new InvalidDataException($"AV1: a picture of {fh.UpscaledWidth} by {fh.FrameHeight} samples is too large.");

    // AV1 7.20: a reference that never arrived is replaced by a picture of the announced order hint.
    foreach (var (slot, orderHint) in fh.LostReferences) {
      var lost = Av1FrameHeader.ForLostFrame(seq, orderHint);
      if ((long)lost.UpscaledWidth * lost.FrameHeight > _MAX_SAMPLES)
        throw new InvalidDataException("AV1: a lost reference is too large to be replaced.");

      var picture = new Av1DecodedFrame(seq, lost.UpscaledWidth, lost.FrameHeight);
      foreach (var plane in picture.Planes)
        Array.Fill(plane, (short)(1 << (seq.BitDepth - 1)));
      this._slots[slot] = new(seq, lost, picture, Av1CdfContext.CreateDefault(0), null, null);
    }

    var previous = fh.PrimaryRefFrame == Av1Constants.PrimaryRefNone
      ? null
      : this._slots[fh.RefFrameIndices[fh.PrimaryRefFrame]]
        ?? throw new InvalidDataException("AV1: the primary reference frame is missing.");
    return new(this._slots, seq, fh, previous, spatialId);
  }

  /// <summary>A frame whose tiles are being decoded.</summary>
  private sealed class _CodedFrame {

    private readonly Av1FrameState _state;
    private readonly Av1TileDecoder _tiles;
    private Av1CdfContext _cdfs;
    private int _nextTile;

    public _CodedFrame(
      Av1ReferenceFrame?[] slots, Av1SequenceHeader seq, Av1FrameHeader fh, Av1ReferenceFrame? previous, int spatialId) {
      this.SpatialId = spatialId;
      this._cdfs = previous?.Cdfs ?? Av1CdfContext.CreateDefault(fh.BaseQIndex);
      this._state = new(seq, fh) {
        PreviousSegmentIds = fh.SegmentationEnabled && previous is not null
          && previous.Header.MiCols == fh.MiCols && previous.Header.MiRows == fh.MiRows
            ? previous.SegmentIds
            : null,
        MotionField = fh.UseRefFrameMvs ? Av1MotionField.Estimate(seq, fh, slots) : null,
      };
      if (!fh.IsIntraFrame)
        for (var i = 0; i < Av1Constants.RefsPerFrame; ++i)
          if (slots[fh.RefFrameIndices[i]] is { } reference
              && reference.Sequence.BitDepth == seq.BitDepth
              && reference.Sequence.NumPlanes == seq.NumPlanes
              && reference.Sequence.SubsamplingX == seq.SubsamplingX
              && reference.Sequence.SubsamplingY == seq.SubsamplingY)
            this._state.References[Av1Constants.LastFrame + i] = new(reference.Picture, fh);
      this._tiles = new(this._state, this._cdfs);
    }

    public int SpatialId { get; }

    /// <summary>AV1 5.11.1 tile_group_obu(). Returns whether the frame has all its tiles.</summary>
    public bool DecodeTileGroup(byte[] data, int offset, int length) {
      var fh = this._state.Header;
      var numTiles = fh.TileRows * fh.TileCols;
      var reader = new Av1BitReader(data, offset, length);
      var first = 0;
      var last = numTiles - 1;
      if (numTiles > 1 && reader.ReadBool()) {
        var bits = fh.TileColsLog2 + fh.TileRowsLog2;
        first = (int)reader.ReadBits(bits);
        last = (int)reader.ReadBits(bits);
      }

      if (first != this._nextTile || last < first || last >= numTiles)
        throw new InvalidDataException("AV1: the tile groups of a frame are not in order.");

      reader.ByteAlign();
      var current = reader.ByteOffset;
      var end = offset + length;
      for (var tile = first; tile <= last; ++tile) {
        long size = end - current;
        if (tile != last) {
          if (size < fh.TileSizeBytes)
            throw new InvalidDataException("AV1: a tile group ends inside a tile size.");

          size = 1;
          for (var i = 0; i < fh.TileSizeBytes; ++i)
            size += (long)data[current++] << (i * 8);
        }

        if (size <= 0 || size > end - current)
          throw new InvalidDataException("AV1: a tile runs past the end of its tile group.");

        this._tiles.DecodeTile(data, current, (int)size, tile % fh.TileCols, tile / fh.TileCols);
        if (!fh.DisableFrameEndUpdateCdf && tile == fh.ContextUpdateTileId)
          this._cdfs = this._tiles.TileCdf;
        current += (int)size;
      }

      this._nextTile = last + 1;
      return this._nextTile == numTiles;
    }

    /// <summary>AV1 7.4: the filters behind the tiles, and what later frames need of this one.</summary>
    public Av1ReferenceFrame Finish(Av1SequenceHeader seq) {
      var fh = this._state.Header;
      Av1Deblocking.Apply(this._state);

      var picture = this._state.Picture;
      var deblocked = fh.UsesLr ? picture.Clone() : null;
      Av1CdefFilter.Apply(this._state);
      if (fh.UseSuperRes) {
        picture = Av1SuperResolution.Apply(picture, seq, fh.UpscaledWidth);
        if (deblocked is not null)
          deblocked = Av1SuperResolution.Apply(deblocked, seq, fh.UpscaledWidth);
      }

      if (deblocked is not null)
        Av1LoopRestoration.Apply(picture, deblocked, fh, this._state.Restoration!);

      return new(
        seq, fh, picture, this._cdfs.CloneWithClearedCounters(),
        fh.SegmentationEnabled && !fh.SegmentationUpdateMap ? this._state.PreviousSegmentIds : this._state.SegmentIds,
        Av1MotionField.Save(this._state));
    }
  }
}
