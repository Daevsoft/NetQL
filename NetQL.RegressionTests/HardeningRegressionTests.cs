using System.ComponentModel.DataAnnotations.Schema;
using System.Data;
using Daevsoft;
using Daevsoft.Lib;
using Microsoft.Data.Sqlite;


[TestClass]
public class HardeningRegressionTests
{
    private static NetQL Open()
    {
        var db = new NetQL(new SqliteConnection("Data Source=:memory:"), Provider.SQLite);
        db.IsKeepAlive(true);
        db.Query("CREATE TABLE items (id INTEGER PRIMARY KEY, org INTEGER NOT NULL, name TEXT NULL)").ExecuteNonQuery();
        db.Query("INSERT INTO items VALUES (1, 1, 'a'), (2, 1, 'b'), (3, 2, 'a'), (4, 2, 'b')").ExecuteNonQuery();
        return db;
    }

    private static long Count(NetQL db) => db.Query("SELECT COUNT(*) FROM items").ReadSingle<long>();

    [TestMethod]
    public void RawPredicateWithOrCannotEscapeATenantFilterOnReads()
    {
        using var db = Open();
        var ids = db.Select("id", "items").Where("org", 1).WhereRaw("name = 'a' OR name = 'b'").Asc("id").ReadAsArray<int>();
        CollectionAssert.AreEqual(new[] { 1, 2 }, ids.ToArray());
    }

    [TestMethod]
    public void RawPredicateWithOrCannotEscapeATenantFilterOnWrites()
    {
        using var db = Open();
        int deleted = db.Delete("items").Where("org", 1).WhereRaw("name = 'a' OR name = 'b'").ExecuteNonQuery();
        Assert.AreEqual(2, deleted);
        Assert.AreEqual(2L, Count(db));
    }

    [TestMethod]
    public void OrRawPredicateIsGroupedAsOneOperand()
    {
        using var db = Open();
        var sql = db.Select("items").Where("org", 1).OrWhereRaw("name = 'a' AND id = 3").GenerateQuery();
        StringAssert.EndsWith(sql, " OR (name = 'a' AND id = 3)");
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(" ")]
    public void BlankRawPredicatesAreRejected(string? predicate)
    {
        using var db = Open();
        Assert.ThrowsExactly<ArgumentException>(() => db.Select("items").WhereRaw(predicate!));
        Assert.ThrowsExactly<ArgumentException>(() => db.Select("items").OrWhereRaw(predicate!));
        Assert.ThrowsExactly<ArgumentException>(() => db.Delete("items").WhereRaw(predicate!));
    }

    [TestMethod]
    public void FailedStatementPoisonsTheOwnedTransactionUntilRollback()
    {
        using var db = Open();
        db.Transaction();
        db.Insert("items").AddValue("id", 10).AddValue("org", 1).ExecuteNonQuery();
        Assert.ThrowsExactly<SqliteException>(() => db.Insert("items").AddValue("id", 10).AddValue("org", 1).ExecuteNonQuery());

        // The first insert is gone; letting this one autocommit would persist half a unit of work.
        Assert.ThrowsExactly<InvalidOperationException>(() => db.Insert("items").AddValue("id", 11).AddValue("org", 1).ExecuteNonQuery());
        Assert.ThrowsExactly<InvalidOperationException>(() => db.Commit());
        Assert.ThrowsExactly<InvalidOperationException>(() => db.Query("INSERT INTO items VALUES (11, 1, 'x') RETURNING id").ReadSingle<int>());
        Assert.AreEqual(4L, Count(db), "Reads stay available for diagnosis.");

        db.Rollback();
        Assert.AreEqual(4L, Count(db));
        db.Transaction();
        db.Insert("items").AddValue("id", 12).AddValue("org", 1).ExecuteNonQuery();
        db.Commit();
        Assert.AreEqual(5L, Count(db));
    }

    [TestMethod]
    public async Task FailedAsyncStatementPoisonsTheOwnedTransactionUntilRollback()
    {
        await using var db = Open();
        db.Transaction();
        await db.Insert("items").AddValue("id", 10).AddValue("org", 1).ExecuteAsync();
        await Assert.ThrowsExactlyAsync<SqliteException>(() => db.Insert("items").AddValue("id", 10).AddValue("org", 1).ExecuteAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => db.Insert("items").AddValue("id", 11).AddValue("org", 1).ExecuteAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => db.CommitAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => db.BulkCopyAsync("items", new[] { new { id = 12, org = 1 } }));
        await db.RollbackAsync();
        Assert.AreEqual(4L, Count(db));
    }

    [TestMethod]
    public void NullMembershipListOnWritesIsRejectedInsteadOfMatchingEveryRow()
    {
        using var db = Open();
        Assert.ThrowsExactly<ArgumentNullException>(() => db.Delete("items").WhereNotIn<int>("id", (int[])null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => db.Delete("items").OrWhereIn<int>("id", (int[])null!));
        Assert.AreEqual(4L, Count(db));
    }

    [TestMethod]
    public void EmptyFilterObjectIsRejectedInsteadOfMatchingEveryRow()
    {
        using var db = Open();
        Assert.ThrowsExactly<ArgumentException>(() => db.Delete("items").Where(new { }));
        Assert.ThrowsExactly<ArgumentException>(() => db.Select("items").Where(new { }));
        Assert.AreEqual(4L, Count(db));
    }

    [TestMethod]
    [DataRow("IS NOT NULL OR id =")]
    [DataRow("= 1 OR 1 =")]
    [DataRow("= 1; DROP TABLE items; --")]
    [DataRow("--")]
    [DataRow("/*")]
    [DataRow("")]
    public void OperatorsOutsideTheSupportedGrammarAreRejected(string valueOperator)
    {
        using var db = Open();
        Assert.ThrowsExactly<ArgumentException>(() => db.Select("items").Where("id", valueOperator, (object)1));
        Assert.ThrowsExactly<ArgumentException>(() => db.Select("items").OrWhere("id", valueOperator, (object)1));
        Assert.ThrowsExactly<ArgumentException>(() => db.Select("items").Where("id", valueOperator, s => s.Select("id", "items")));
        Assert.ThrowsExactly<ArgumentException>(() => db.Delete("items").Where("id", valueOperator, 1));
        Assert.ThrowsExactly<ArgumentException>(() => db.Delete("items").OrWhere("id", valueOperator, 1));
    }

    [TestMethod]
    [DataRow("=")]
    [DataRow(">=")]
    [DataRow(" <> ")]
    [DataRow("like")]
    [DataRow("NOT  LIKE")]
    [DataRow("ILIKE")]
    [DataRow("is not distinct from")]
    [DataRow("SIMILAR TO")]
    [DataRow("@>")]
    [DataRow("~*")]
    [DataRow("->>")]
    [DataRow("> ALL")]
    [DataRow("= ANY")]
    [DataRow("BETWEEN")]
    public void CommonProviderOperatorsStillWork(string valueOperator)
    {
        using var db = Open();
        StringAssert.Contains(db.Select("items").Where("id", valueOperator, (object)1).GenerateQuery(), valueOperator.Trim());
    }

    [TestMethod]
    public void FunctionArgumentsAreNotSplitIntoSeparateColumns()
    {
        using var db = Open();
        Assert.AreEqual("SELECT COALESCE(name, 'x,y') AS label,\"id\" FROM \"items\" ORDER BY COALESCE(name, 'z') DESC,\"id\" DESC",
            db.Select("COALESCE(name, 'x,y') AS label, id", "items").Desc("COALESCE(name, 'z'), id").GenerateQuery());
        Assert.AreEqual(4, db.Select("COALESCE(name, 'x,y') AS label, id", "items").Desc(Str.Raw("COALESCE(name, 'z')")).ReadAsList<Label>().Count);
    }

    [TestMethod]
    public void BulkCopyFallbackStaysBelowTheSqliteParameterLimit()
    {
        using var db = new NetQL(new SqliteConnection("Data Source=:memory:"), Provider.SQLite);
        db.IsKeepAlive(true);
        db.Query("CREATE TABLE wide (a INT, b INT, c INT, d INT, e INT, f INT, g INT, h INT)").ExecuteNonQuery();
        var rows = Enumerable.Range(0, 5000).Select(i => new { a = i, b = i, c = i, d = i, e = i, f = i, g = i, h = i }).ToArray();
        Assert.AreEqual(5000L, db.BulkCopy("wide", rows));
        Assert.AreEqual(5000L, db.Query("SELECT COUNT(*) FROM wide").ReadSingle<long>());
    }

    [TestMethod]
    public void DateOnlyAndTimeOnlyRoundTrip()
    {
        using var db = new NetQL(new SqliteConnection("Data Source=:memory:"), Provider.SQLite);
        db.IsKeepAlive(true);
        db.Query("CREATE TABLE cal (day TEXT, at TEXT, gone TEXT)").ExecuteNonQuery();
        var day = new DateOnly(2026, 12, 24);
        var at = new TimeOnly(8, 30, 15);
        db.Insert("cal").AddValue("day", day).AddValue("at", at).ExecuteNonQuery();
        var row = db.Select("cal").Where("day", day).ReadAs<CalendarRow>();
        Assert.AreEqual(day, row.Day);
        Assert.AreEqual(at, row.At);
        Assert.IsNull(row.Gone);
    }

    [TestMethod]
    public void DateOnlyConvertsBetweenProviderRepresentations()
    {
        var table = new DataTable();
        table.Columns.Add("d", typeof(DateOnly));
        table.Columns.Add("t", typeof(TimeOnly));
        table.Columns.Add("dt", typeof(DateTime));
        table.Columns.Add("ts", typeof(TimeSpan));
        table.Rows.Add(new DateOnly(2026, 12, 24), new TimeOnly(8, 30), new DateTime(2026, 12, 25, 1, 2, 3), new TimeSpan(9, 0, 0));
        using var source = table.CreateDataReader();
        Assert.IsTrue(source.Read());
        var reader = new ReaderUtil<IDataReader>((IDataReader)source);
        Assert.AreEqual(new DateTime(2026, 12, 24), reader.GetValue<DateTime>("d"));
        Assert.AreEqual(new TimeSpan(8, 30, 0), reader.GetValue<TimeSpan>("t"));
        Assert.AreEqual(new DateOnly(2026, 12, 25), reader.GetValue<DateOnly>("dt"));
        Assert.AreEqual(new TimeOnly(9, 0), reader.GetValue<TimeOnly?>("ts"));
    }

    [TestMethod]
    public async Task ReflectiveDriverCallsAwaitEveryTaskShapeAndKeepTheDriverException()
    {
        var helper = typeof(DbUtils).Assembly.GetType("Daevsoft.Lib.BulkCopyReflection")!;
        var call = helper.GetMethod("CallAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var driver = new FakeDriver();
        foreach (var name in new[] { nameof(FakeDriver.Plain), nameof(FakeDriver.Value), nameof(FakeDriver.ValueOf) })
            await (Task)call.Invoke(null, new object[] { typeof(FakeDriver).GetMethod(name)!, driver, Array.Empty<object>() })!;
        Assert.AreEqual(3, driver.Completed);

        var wrapped = Assert.ThrowsExactly<System.Reflection.TargetInvocationException>(() =>
            call.Invoke(null, new object[] { typeof(FakeDriver).GetMethod(nameof(FakeDriver.Fails))!, driver, Array.Empty<object>() }));
        Assert.IsInstanceOfType<DataException>(wrapped.InnerException, "Only this test's own reflection may wrap the driver error.");
    }

    public sealed class FakeDriver
    {
        public int Completed;
        public async Task Plain() { await Task.Delay(5); Completed++; }
        public async ValueTask Value() { await Task.Delay(5); Completed++; }
        public async ValueTask<ulong> ValueOf() { await Task.Delay(5); Completed++; return 1; }
        public Task Fails() => throw new DataException("driver");
    }

    private sealed class Label
    {
        [Column("label")] public string Text { get; set; } = "";
        public int Id { get; set; }
    }

    private sealed class CalendarRow
    {
        public DateOnly Day { get; set; }
        public TimeOnly At { get; set; }
        public DateOnly? Gone { get; set; }
    }
}
