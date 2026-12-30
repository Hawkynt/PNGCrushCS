using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace FileFormat.ClipStudio.Tests;

[TestFixture]
public sealed class SqliteTests {

  private static readonly object?[] _Values = [
    null, 0L, 1L, -1L, 127L, -128L, 128L, 32767L, -32769L, 8388607L, 8388608L, -8388609L, 2147483648L, 140737488355327L, 140737488355328L, long.MinValue, long.MaxValue,
    0.5, -1e300, "", "Zeichen 漫画", new byte[0], new byte[] { 1, 0, 255 }
  ];

  [Test]
  [Category("Unit")]
  public void EveryKindOfValue_ComesBack() {
    var writer = new SqliteWriter();
    writer.AddTable("CREATE TABLE A(_PW_ID INTEGER PRIMARY KEY AUTOINCREMENT, V NULL DEFAULT NULL)");
    foreach (var value in _Values)
      writer.AddRow("A", ("V", value));
    var rows = new SqliteDatabase(writer.ToBytes()).Read("A");

    Assert.That(rows.Select(static r => r["V"]), Is.EqualTo(_Values));
    Assert.That(rows.Select(static r => r["_PW_ID"]), Is.EqualTo(Enumerable.Range(1, _Values.Length).Select(static i => (long)i)));
    Assert.That(rows[0]["Nothing"], Is.Null);
  }

  // Around what fits on a page of its own, and what fills further ones to the last byte.
  [TestCase(4050)]
  [TestCase(4055)]
  [TestCase(4060)]
  [TestCase(4061)]
  [TestCase(4062)]
  [TestCase(8180)]
  [TestCase(8187)]
  [TestCase(8188)]
  [TestCase(100_000)]
  [Category("Unit")]
  public void LongValues_GoOnToFurtherPages(int length) {
    var bytes = new byte[length];
    new Random(length).NextBytes(bytes);
    var writer = new SqliteWriter();
    writer.AddTable("CREATE TABLE A(X INTEGER, V BLOB)");
    for (var i = 0; i < 3; ++i)
      writer.AddRow("A", ("X", (long)i), ("V", bytes));
    var rows = new SqliteDatabase(writer.ToBytes()).Read("A");

    Assert.That(rows.Select(static r => r.Integer("X")), Is.EqualTo(new long[] { 0, 1, 2 }));
    Assert.That(rows.All(r => r.Bytes("V")!.SequenceEqual(bytes)), Is.True);
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(500)]
  [TestCase(200_000)]
  [Category("Unit")]
  public void ManyRows_ComeBackInTheirOrder(int count) {
    var writer = new SqliteWriter();
    writer.AddTable("CREATE TABLE A(_PW_ID INTEGER PRIMARY KEY AUTOINCREMENT, MainId INTEGER)");
    writer.AddIndex("CREATE INDEX 'idxA' on A(MainId)");
    for (var i = 0; i < count; ++i)
      writer.AddRow("A", ("MainId", (long)i * 7919 % 100_003));
    var rows = new SqliteDatabase(writer.ToBytes()).Read("A");

    Assert.That(rows, Has.Count.EqualTo(count));
    Assert.That(Enumerable.Range(0, count).All(i => rows[i].Integer("MainId") == (long)i * 7919 % 100_003 && rows[i].Integer("_PW_ID") == i + 1), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void DamagedDatabases_AreRefused() {
    var writer = new SqliteWriter();
    writer.AddTable("CREATE TABLE A(V TEXT)");
    for (var i = 0; i < 2000; ++i)
      writer.AddRow("A", ("V", "Row " + i));
    var data = writer.ToBytes();

    Assert.Multiple(() => {
      Assert.That(() => new SqliteDatabase(new byte[100]), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => new SqliteDatabase(data.AsMemory(0, 5000)).Read("A"), Throws.TypeOf<InvalidDataException>());

      // The root of the table names itself as its last child.
      var root = Enumerable.Range(1, data.Length / 4096 - 1).Last(p => data[p * 4096] == 5);
      data[root * 4096 + 11] = (byte)(root + 1);
      Assert.That(() => new SqliteDatabase(data).Read("A"), Throws.TypeOf<InvalidDataException>());
    });
  }
}
