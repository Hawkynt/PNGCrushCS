using System;
using System.IO;

namespace FileFormat.Lepton;

/// <summary>What a scan walk reports after each block.</summary>
internal enum LeptonScanStatus {
  InProgress,
  RestartIntervalExpired,
  ScanCompleted,
}

/// <summary>Walks the blocks of a scan in coding order, interleaved or not, counting restart intervals.</summary>
/// <remarks>Converted from lepton_jpeg_rust's <c>JpegPositionState</c>.</remarks>
internal sealed class LeptonScanPosition {
  private int _componentInScan;
  private int _subBlock;
  private int _restartWait;

  public int Component { get; private set; }
  public int Mcu { get; private set; }
  public int Position { get; private set; }

  /// <summary>Pending end-of-band run of a progressive AC scan.</summary>
  public int EobRun;

  /// <summary>The previous block's EOB run, to refuse runs a re-encoder would not reproduce.</summary>
  public int PreviousEobRun;

  public LeptonScanPosition(LeptonJpegHeader header, int mcu) {
    this.Component = header.ScanComponents[0];
    var info = header.Components[this.Component];
    this.Mcu = mcu;
    this.Position = mcu * info.H * info.V;
    this._restartWait = header.RestartInterval != 0 ? header.RestartInterval - mcu % header.RestartInterval : 0;
  }

  /// <summary>Restart markers already emitted before the current MCU.</summary>
  public int CumulativeResetMarkers(LeptonJpegHeader header) => this._restartWait != 0 ? this.Mcu / header.RestartInterval : 0;

  public void ResetRestartWait(LeptonJpegHeader header) {
    this._restartWait = header.RestartInterval;
    this.PreviousEobRun = 0;
  }

  public LeptonScanStatus Next(LeptonJpegHeader header) {
    if (header.ScanComponentCount == 1)
      return this._NextNonInterleaved(header);

    var status = LeptonScanStatus.InProgress;
    ++this._subBlock;
    if (this._subBlock >= header.Components[this.Component].BlocksPerMcu) {
      this._subBlock = 0;
      ++this._componentInScan;
      if (this._componentInScan >= header.ScanComponentCount) {
        this._componentInScan = 0;
        this.Component = header.ScanComponents[0];
        ++this.Mcu;
        if (this.Mcu >= header.McuCount)
          status = LeptonScanStatus.ScanCompleted;
        else if (header.RestartInterval > 0 && --this._restartWait == 0)
          status = LeptonScanStatus.RestartIntervalExpired;
      } else
        this.Component = header.ScanComponents[this._componentInScan];
    }

    var info = header.Components[this.Component];
    if (info.V > 1) {
      var mcuRow = this.Mcu / header.McuColumns;
      var mcuColumn = this.Mcu - mcuRow * header.McuColumns;
      var subRow = this._subBlock / info.H;
      var subColumn = this._subBlock - subRow * info.H;
      this.Position = (mcuRow * info.V + subRow) * info.BlockColumns + mcuColumn * info.H + subColumn;
    } else if (info.H > 1)
      this.Position = this.Mcu * info.BlocksPerMcu + this._subBlock;
    else
      this.Position = this.Mcu;

    return status;
  }

  private LeptonScanStatus _NextNonInterleaved(LeptonJpegHeader header) {
    var info = header.Components[this.Component];
    ++this.Position;
    // Skip the padding blocks the MCU grid adds right of and below a non-interleaved component.
    if (info.BlockColumns != info.NonInterleavedColumns && this.Position % info.BlockColumns == info.NonInterleavedColumns)
      this.Position += info.BlockColumns - info.NonInterleavedColumns;
    if (info.BlockRows != info.NonInterleavedRows && this.Position / info.BlockColumns == info.NonInterleavedRows)
      this.Position = info.BlockCount;

    if (header.Progressive == false)
      this.Mcu = this.Position / (info.H * info.V);

    if (this.Position >= info.BlockCount)
      return LeptonScanStatus.ScanCompleted;
    if (header.RestartInterval > 0 && --this._restartWait == 0)
      return LeptonScanStatus.RestartIntervalExpired;
    return LeptonScanStatus.InProgress;
  }

  /// <summary>Skips the blocks of the pending EOB run of a non-interleaved progressive scan.</summary>
  public LeptonScanStatus SkipEobRun(LeptonJpegHeader header) {
    if (this.EobRun == 0)
      return LeptonScanStatus.InProgress;

    if (header.RestartInterval > 0) {
      if (this.EobRun > this._restartWait)
        throw new NotSupportedException("JPEG end-of-band run crosses a restart marker.");
      this._restartWait -= this.EobRun;
    }

    var info = header.Components[this.Component];
    long position = this.Position;
    if (info.BlockColumns != info.NonInterleavedColumns)
      position += (position % info.BlockColumns + this.EobRun) / info.NonInterleavedColumns * (info.BlockColumns - info.NonInterleavedColumns);
    if (info.BlockRows != info.NonInterleavedRows && position / info.BlockColumns >= info.NonInterleavedRows)
      position += (long)(info.BlockRows - info.NonInterleavedRows) * info.BlockColumns;

    position += this.EobRun;
    this.EobRun = 0;
    if (position > info.BlockCount)
      throw new InvalidDataException("JPEG end-of-band run runs past the component.");

    this.Position = (int)position;
    if (position == info.BlockCount)
      return LeptonScanStatus.ScanCompleted;
    return header.RestartInterval > 0 && this._restartWait == 0 ? LeptonScanStatus.RestartIntervalExpired : LeptonScanStatus.InProgress;
  }

  /// <summary>Refuses an EOB run shorter than the table allowed when an empty block follows it.</summary>
  public void CheckOptimalEobRun(bool currentBlockEmpty, LeptonHuffmanCodes codes) {
    if (currentBlockEmpty && this.PreviousEobRun > 0 && this.PreviousEobRun < codes.MaxEobRun - 1)
      throw new NotSupportedException("Lepton cannot reproduce a JPEG whose end-of-band runs are shorter than they could be.");

    this.PreviousEobRun = this.EobRun;
  }
}
