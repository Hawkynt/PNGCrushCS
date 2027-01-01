namespace FileFormat.Codecs.H265;

/// <summary>
/// The fields of the slice header extension that let the picture order count of all layers start anew — clause
/// F.7.4.7.1.
/// </summary>
/// <param name="Kind">
/// <c>poc_reset_idc</c>: 0 none, 1 the high bits, 2 the whole count, 3 as the first picture of the period said.
/// </param>
/// <param name="Period"><c>poc_reset_period_id</c>.</param>
/// <param name="IsFull"><c>full_poc_reset_flag</c>, which says for kind 3 which of the two the period began with.</param>
/// <param name="Lsb"><c>poc_lsb_val</c>: the low bits of the picture the period began with.</param>
/// <param name="MsbCycle"><c>poc_msb_cycle_val</c>: the high bits themselves, or <c>null</c> where they are derived.</param>
internal readonly record struct H265OrderCountReset(int Kind, int Period, bool IsFull, int Lsb, int? MsbCycle) {

  internal static H265OrderCountReset Parse(
    ref H265BitReader reader, bool hasResets, int lsbBits, bool countsAligned, bool needsMsb) {
    var kind = hasResets ? reader.ReadBits(2) : 0;
    var period = kind != 0 ? reader.ReadBits(6) : 0;
    var isFull = kind == 3 && reader.ReadFlag();
    var lsb = kind == 3 ? reader.ReadBits(lsbBits) : 0;
    var hasMsb = needsMsb || (countsAligned && reader.ReadFlag());
    return new(kind, period, isFull, lsb, hasMsb ? reader.ReadUnsignedExpGolomb() : null);
  }
}
