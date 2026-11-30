using BioSignal.Api.Pipeline;
using Microsoft.Data.Sqlite;

namespace BioSignal.Api.Persistence;

/// <summary>
/// Ölçümleri SQLite'a toplu (batch) yazan düşük seviyeli yazıcı.
/// <para>
/// Satır başına <c>SaveChanges</c> yerine tek bir işlem (transaction) içinde, bir kez hazırlanmış
/// (prepared) komutun parametreleri yeniden kullanılarak yazılır. SQLite'ta her işlem bir fsync demektir;
/// 2000 satırı tek işlemde yazmak, satır başına işleme göre yüzlerce kat hızlıdır.
/// </para>
/// Tek bir arka plan görevine aittir; thread-safe değildir.
/// </summary>
public sealed class SqliteReadingWriter : IDisposable
{
    private readonly SqliteConnection _connection;
    private SqliteCommand? _insert;
    private SqliteParameter _pPatient = null!, _pSensor = null!, _pType = null!, _pValue = null!, _pSeq = null!;
    private SqliteParameter _pProduced = null!, _pReceived = null!, _pProcessed = null!, _pSeed = null!;

    public SqliteReadingWriter(string connectionString)
    {
        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        using var pragma = _connection.CreateCommand();
        pragma.CommandText = "PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
    }

    public int Write(IReadOnlyList<ReadingRow> rows, bool isSeed = false)
    {
        if (rows.Count == 0) return 0;
        using var tx = _connection.BeginTransaction();
        var cmd = Prepare(tx);
        foreach (var r in rows)
        {
            _pPatient.Value = r.PatientId;
            _pSensor.Value = r.SensorId;
            _pType.Value = (int)r.Type;
            _pValue.Value = (double)r.Value;
            _pSeq.Value = r.Sequence;
            _pProduced.Value = (long)r.ProducedAtMs;
            _pReceived.Value = (long)r.ReceivedAtMs;
            _pProcessed.Value = (long)r.ProcessedAtMs;
            _pSeed.Value = isSeed ? 1 : 0;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return rows.Count;
    }

    private SqliteCommand Prepare(SqliteTransaction tx)
    {
        if (_insert is null)
        {
            _insert = _connection.CreateCommand();
            _insert.CommandText =
                "INSERT INTO VitalReadings (PatientId, SensorId, Type, Value, Sequence, ProducedAtMs, ReceivedAtMs, ProcessedAtMs, IsSeed) " +
                "VALUES ($p, $s, $t, $v, $q, $pr, $rc, $pc, $seed)";
            _pPatient = _insert.Parameters.Add("$p", SqliteType.Integer);
            _pSensor = _insert.Parameters.Add("$s", SqliteType.Integer);
            _pType = _insert.Parameters.Add("$t", SqliteType.Integer);
            _pValue = _insert.Parameters.Add("$v", SqliteType.Real);
            _pSeq = _insert.Parameters.Add("$q", SqliteType.Integer);
            _pProduced = _insert.Parameters.Add("$pr", SqliteType.Integer);
            _pReceived = _insert.Parameters.Add("$rc", SqliteType.Integer);
            _pProcessed = _insert.Parameters.Add("$pc", SqliteType.Integer);
            _pSeed = _insert.Parameters.Add("$seed", SqliteType.Integer);
            _insert.Transaction = tx;
            _insert.Prepare();
        }
        _insert.Transaction = tx;
        return _insert;
    }

    public void Dispose()
    {
        _insert?.Dispose();
        _connection.Dispose();
    }
}
