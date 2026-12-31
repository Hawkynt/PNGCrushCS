using System;
using static FileFormat.Codecs.Av2.Av2Constants;
using static FileFormat.Codecs.Av2.Av2Math;
using static FileFormat.Codecs.Av2.Av2Tables;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  /// <summary>5.14, Film grain OBU syntax.</summary>
  private void _FilmGrainObu() {
    var subX = 0;
    var subY = 0;
    this._fgmUpdateFlags = this._reader.ReadBits(8);
    this._codedFgmChromaIdc = this._reader.ReadUvlc();
    if (this._codedFgmChromaIdc == ChromaFormat420) {
      subX = 1;
      subY = 1;
    } else if (this._codedFgmChromaIdc == ChromaFormat444) {
      subX = 0;
      subY = 0;
    } else if (this._codedFgmChromaIdc == ChromaFormat422) {
      subX = 1;
      subY = 0;
    } else if (this._codedFgmChromaIdc == ChromaFormat400) {
      subX = 1;
      subY = 1;
    }
    var monochrome = this._codedFgmChromaIdc == ChromaFormat400;
    for (var i = 0; i < MaxFilmGrain; ++i) {
      if ((this._fgmUpdateFlags & (1 << i)) != 0) {
        this._filmGrainPresent[i] = 1;
        this._FilmGrainModel(monochrome, subX, subY);
        this._SaveGrainModel(i);
        this._fgmTLayerId[i] = this._obuTlayerId;
        this._fgmMLayerId[i] = this._obuMlayerId;
        this._fgmChromaIdc[i] = this._codedFgmChromaIdc;
      }
    }
  }
}
