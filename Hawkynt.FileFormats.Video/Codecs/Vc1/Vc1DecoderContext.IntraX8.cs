using FileFormat.Codecs.Mpeg4;
using FileFormat.Codecs.Wmv2;

namespace FileFormat.Codecs.Vc1;

internal sealed partial class Vc1DecoderContext {

  /// <summary>
  /// Decodes an X8-coded intra picture (WMV3 with RES_X8 and X8INTRA set): the IntraX8 picture WMV2 calls a
  /// J-frame, called as FFmpeg's <c>vc1_decode_blocks</c> calls <c>ff_intrax8_decode_picture</c>.
  /// </summary>
  private void DecodeIntraX8Picture() {
    var picture = this.CurPic!;
    var reader = new Mpeg4BitReader(this.Gb.Bytes);
    var consumed = this.Gb.BitsCount;
    while (consumed > 0) {
      var step = consumed > 24 ? 24 : consumed;
      reader.ReadBits(step);
      consumed -= step;
    }

    new IntraX8Decoder(
        picture.Data[0], 0, picture.Linesize[0], picture.Data[1], picture.Data[2], 0, picture.Linesize[1],
        this.MbWidth, this.MbHeight, (2 * this.Pq) + this.Halfpq, this.Pquantizer == 0 ? this.Pq : 0, this.LoopFilter != 0)
      .Decode(ref reader);
  }
}
