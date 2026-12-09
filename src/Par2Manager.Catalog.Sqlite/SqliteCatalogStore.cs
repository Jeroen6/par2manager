using System.Globalization;
using Microsoft.Data.Sqlite;
using Par2Manager.Core.Catalog;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Par2;

namespace Par2Manager.Catalog.Sqlite;

public sealed class SqliteCatalogStoreFactory : ICatalogStoreFactory
{
    public ICatalogStore Open(string dbPath, StorageMedia media) => SqliteCatalogStore.Open(dbPath, media);
}

/// <summary>
/// SQLite catalog. On network shares it uses journal_mode=DELETE with an exclusive lock,
/// since WAL needs shared memory and SQLite locking over SMB/NFS is unreliable.
/// </summary>
public sealed class SqliteCatalogStore : ICatalogStore
{
    /// <summary>Microsoft.Data.Sqlite finds this initialisation by reflection, which trimming can remove; calling it
    /// directly keeps the bundled SQLite in a trimmed build.</summary>
    static SqliteCatalogStore() => SQLitePCL.Batteries_V2.Init();

    /// <summary>2: verify.kind (full verify or checked at creation). 3: renamed_file (renames par2 confirmed).</summary>
    public const int SchemaVersion = 3;

    private const string RenamedFileTable = """
        CREATE TABLE IF NOT EXISTS renamed_file (
            set_id    TEXT NOT NULL,
            file_id   TEXT NOT NULL,
            rel_path  TEXT NOT NULL,
            size      INTEGER NOT NULL,
            mtime_utc TEXT NOT NULL,
            PRIMARY KEY (set_id, file_id)
        );
        """;

    private readonly SqliteConnection _db;

    /// <summary>A SQLite connection is not thread-safe; parallel verifies record through this lock.</summary>
    private readonly Lock _gate = new();

    private SqliteCatalogStore(SqliteConnection db) => _db = db;

    public static SqliteCatalogStore Open(string dbPath, StorageMedia media)
    {
        bool existed = File.Exists(dbPath);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false, // release the file on Dispose, so backup and recovery can move it
        }.ToString());
        try
        {
            db.Open();
            if (existed)
            {
                string check;
                try { check = Scalar<string>(db, "PRAGMA quick_check;") ?? "no result"; }
                catch (SqliteException ex) { throw new CatalogCorruptException(dbPath, ex.Message); }
                if (check != "ok") throw new CatalogCorruptException(dbPath, check);
            }

            if (media == StorageMedia.Network)
            {
                Exec(db, "PRAGMA locking_mode=EXCLUSIVE;");
                Exec(db, "PRAGMA journal_mode=DELETE;");
                Exec(db, "PRAGMA synchronous=FULL;");
            }
            else
            {
                Exec(db, "PRAGMA journal_mode=WAL;");
                Exec(db, "PRAGMA synchronous=NORMAL;");
            }
            Exec(db, "PRAGMA foreign_keys=ON;");

            var store = new SqliteCatalogStore(db);
            store.Migrate(dbPath);
            return store;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private void Migrate(string dbPath)
    {
        Exec(_db, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
        var version = Scalar<string>(_db, "SELECT value FROM meta WHERE key='schema_version';");
        if (version is null)
        {
            using var tx = _db.BeginTransaction();
            Exec(_db, """
                CREATE TABLE par_set (
                    set_id          TEXT PRIMARY KEY,
                    index_file      TEXT NOT NULL,
                    base_path       TEXT NOT NULL,
                    strategy        TEXT NOT NULL,
                    slice_size      INTEGER NOT NULL,
                    source_blocks   INTEGER NOT NULL,
                    recovery_blocks INTEGER NOT NULL,
                    data_bytes      INTEGER NOT NULL,
                    par2_bytes      INTEGER NOT NULL,
                    created_utc     TEXT NOT NULL,
                    creator         TEXT,
                    damaged_packets INTEGER NOT NULL
                );
                CREATE TABLE par_file (
                    set_id   TEXT NOT NULL REFERENCES par_set(set_id) ON DELETE CASCADE,
                    rel_path TEXT NOT NULL,
                    PRIMARY KEY (set_id, rel_path)
                );
                CREATE TABLE set_file (
                    set_id        TEXT NOT NULL REFERENCES par_set(set_id) ON DELETE CASCADE,
                    file_id       TEXT NOT NULL,
                    name          TEXT NOT NULL,
                    length        INTEGER NOT NULL,
                    resolved_path TEXT,
                    status        TEXT NOT NULL,
                    PRIMARY KEY (set_id, file_id)
                );
                CREATE INDEX ix_set_file_path ON set_file(resolved_path);
                CREATE TABLE fs_file (
                    rel_path  TEXT PRIMARY KEY,
                    size      INTEGER NOT NULL,
                    mtime_utc TEXT NOT NULL,
                    excluded  INTEGER NOT NULL
                );
                CREATE TABLE verify (
                    id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                    set_id             TEXT NOT NULL,
                    started_utc        TEXT NOT NULL,
                    finished_utc       TEXT NOT NULL,
                    outcome            TEXT NOT NULL,
                    damaged_blocks     INTEGER NOT NULL,
                    recovery_available INTEGER NOT NULL,
                    damaged_files      TEXT NOT NULL,
                    kind               TEXT NOT NULL DEFAULT 'Full'
                );
                CREATE INDEX ix_verify_set ON verify(set_id, finished_utc);
                """, tx);
            Exec(_db, RenamedFileTable, tx);
            Exec(_db, $"INSERT INTO meta(key, value) VALUES ('schema_version', '{SchemaVersion}');", tx);
            tx.Commit();
        }
        else if (version is "1" or "2")
        {
            using var tx = _db.BeginTransaction();
            // Version 1 had no kind: every record was a full verify.
            if (version == "1") Exec(_db, "ALTER TABLE verify ADD COLUMN kind TEXT NOT NULL DEFAULT 'Full';", tx);
            Exec(_db, RenamedFileTable, tx);
            Exec(_db, $"UPDATE meta SET value = '{SchemaVersion}' WHERE key = 'schema_version';", tx);
            tx.Commit();
        }
        else if (version != SchemaVersion.ToString(CultureInfo.InvariantCulture))
        {
            throw new CatalogCorruptException(dbPath, $"unknown schema version {version}");
        }
    }

    public DateTime? LastIndexedUtc
    {
        get
        {
            lock (_gate)
            {
                var v = Scalar<string>(_db, "SELECT value FROM meta WHERE key='last_indexed_utc';");
                return v is null ? null : ParseUtc(v);
            }
        }
    }

    public void SaveIndex(RootIndex index, DateTime utc)
    {
        lock (_gate) SaveIndexLocked(index, utc);
    }

    private void SaveIndexLocked(RootIndex index, DateTime utc)
    {
        using var tx = _db.BeginTransaction();
        // Verify history is kept: it references sets by ID, not by row.
        Exec(_db, "DELETE FROM set_file; DELETE FROM par_file; DELETE FROM par_set; DELETE FROM fs_file;", tx);

        using (var cmd = Command(tx, """
            INSERT INTO par_set VALUES ($id, $index, $base, $strategy, $slice, $src, $rec, $data, $par2, $created, $creator, $damaged);
            """))
        {
            foreach (var s in index.Sets)
            {
                Set(cmd, "$id", s.RecoverySetId.ToString());
                Set(cmd, "$index", s.Par2Files[0]);
                Set(cmd, "$base", s.BasePath);
                Set(cmd, "$strategy", s.Strategy.ToString());
                Set(cmd, "$slice", s.SliceSize);
                Set(cmd, "$src", s.SourceBlocks);
                Set(cmd, "$rec", s.RecoveryBlocks);
                Set(cmd, "$data", s.DataBytes);
                Set(cmd, "$par2", s.Par2Bytes);
                Set(cmd, "$created", FormatUtc(s.CreatedUtcApprox));
                Set(cmd, "$creator", s.Creator);
                Set(cmd, "$damaged", s.DamagedPackets);
                cmd.ExecuteNonQuery();
            }
        }

        using (var cmd = Command(tx, "INSERT OR IGNORE INTO par_file VALUES ($id, $path);"))
            foreach (var s in index.Sets)
                foreach (var p in s.Par2Files)
                {
                    Set(cmd, "$id", s.RecoverySetId.ToString());
                    Set(cmd, "$path", p);
                    cmd.ExecuteNonQuery();
                }

        using (var cmd = Command(tx, "INSERT OR IGNORE INTO set_file VALUES ($id, $fid, $name, $len, $path, $status);"))
            foreach (var s in index.Sets)
                foreach (var m in s.Members)
                {
                    Set(cmd, "$id", s.RecoverySetId.ToString());
                    Set(cmd, "$fid", m.FileId.ToString());
                    Set(cmd, "$name", m.Name);
                    Set(cmd, "$len", m.Length);
                    Set(cmd, "$path", m.ResolvedRelPath);
                    Set(cmd, "$status", m.Status.ToString());
                    cmd.ExecuteNonQuery();
                }

        using (var cmd = Command(tx, "INSERT INTO fs_file VALUES ($path, $size, $mtime, $excluded);"))
            foreach (var f in index.Files.Values)
            {
                Set(cmd, "$path", f.RelPath);
                Set(cmd, "$size", f.Size);
                Set(cmd, "$mtime", FormatUtc(f.LastWriteUtc));
                Set(cmd, "$excluded", index.Excluded.Contains(f.RelPath) ? 1 : 0);
                cmd.ExecuteNonQuery();
            }

        Exec(_db, $"INSERT OR REPLACE INTO meta(key, value) VALUES ('last_indexed_utc', '{FormatUtc(utc)}');", tx);
        tx.Commit();
    }

    public void RecordVerify(VerifyRecord r)
    {
        lock (_gate) RecordVerifyLocked(r);
    }

    private void RecordVerifyLocked(VerifyRecord r)
    {
        using var cmd = Command(null, """
            INSERT INTO verify(set_id, started_utc, finished_utc, outcome, damaged_blocks, recovery_available, damaged_files, kind)
            VALUES ($id, $start, $end, $outcome, $dmg, $avail, $files, $kind);
            """);
        Set(cmd, "$id", r.SetId.ToString());
        Set(cmd, "$start", FormatUtc(r.StartedUtc));
        Set(cmd, "$end", FormatUtc(r.FinishedUtc));
        Set(cmd, "$outcome", r.Outcome.ToString());
        Set(cmd, "$dmg", r.DamagedBlocks);
        Set(cmd, "$avail", r.RecoveryBlocksAvailable);
        Set(cmd, "$files", string.Join('\n', r.DamagedFiles));
        Set(cmd, "$kind", r.Kind.ToString());
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyDictionary<Par2Id, VerifyRecord> LatestVerifies()
    {
        lock (_gate) return LatestVerifiesLocked();
    }

    private IReadOnlyDictionary<Par2Id, VerifyRecord> LatestVerifiesLocked()
    {
        // Ties on finished_utc are broken by insertion order.
        using var cmd = Command(null, """
            SELECT v.* FROM verify v
            WHERE v.id = (SELECT id FROM verify w WHERE w.set_id = v.set_id ORDER BY finished_utc DESC, id DESC LIMIT 1);
            """);
        return ReadVerifies(cmd).ToDictionary(v => v.SetId);
    }

    public IReadOnlyList<VerifyRecord> VerifyHistory(Par2Id setId)
    {
        lock (_gate) return VerifyHistoryLocked(setId);
    }

    private IReadOnlyList<VerifyRecord> VerifyHistoryLocked(Par2Id setId)
    {
        using var cmd = Command(null, "SELECT * FROM verify WHERE set_id = $id ORDER BY finished_utc, id;");
        Set(cmd, "$id", setId.ToString());
        return ReadVerifies(cmd);
    }

    public IReadOnlyList<ConfirmedRename> Renames()
    {
        lock (_gate)
        {
            using var cmd = Command(null, "SELECT set_id, file_id, rel_path, size, mtime_utc FROM renamed_file ORDER BY rel_path;");
            var list = new List<ConfirmedRename>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new ConfirmedRename(
                    Par2Id.FromBytes(Convert.FromHexString(r.GetString(0))),
                    Par2Id.FromBytes(Convert.FromHexString(r.GetString(1))),
                    r.GetString(2), r.GetInt64(3), ParseUtc(r.GetString(4))));
            return list;
        }
    }

    public void ReplaceRenames(IReadOnlyList<ConfirmedRename> renames)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            Exec(_db, "DELETE FROM renamed_file;", tx);
            using (var cmd = Command(tx, "INSERT OR REPLACE INTO renamed_file VALUES ($set, $file, $path, $size, $mtime);"))
                foreach (var x in renames)
                {
                    Set(cmd, "$set", x.SetId.ToString());
                    Set(cmd, "$file", x.FileId.ToString());
                    Set(cmd, "$path", x.RelPath);
                    Set(cmd, "$size", x.Size);
                    Set(cmd, "$mtime", FormatUtc(x.LastWriteUtc));
                    cmd.ExecuteNonQuery();
                }
            tx.Commit();
        }
    }

    public void BackupTo(string path)
    {
        lock (_gate) BackupToLocked(path);
    }

    private void BackupToLocked(string path)
    {
        var tmp = path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tmp, Pooling = false }.ToString()))
        {
            dest.Open();
            _db.BackupDatabase(dest);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public void Dispose()
    {
        lock (_gate) _db.Dispose();
    }

    private static List<VerifyRecord> ReadVerifies(SqliteCommand cmd)
    {
        var list = new List<VerifyRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var files = r.GetString(r.GetOrdinal("damaged_files"));
            list.Add(new VerifyRecord(
                Par2Id.FromBytes(Convert.FromHexString(r.GetString(r.GetOrdinal("set_id")))),
                ParseUtc(r.GetString(r.GetOrdinal("started_utc"))),
                ParseUtc(r.GetString(r.GetOrdinal("finished_utc"))),
                Enum.Parse<VerifyOutcome>(r.GetString(r.GetOrdinal("outcome"))),
                r.GetInt32(r.GetOrdinal("damaged_blocks")),
                r.GetInt32(r.GetOrdinal("recovery_available")),
                files.Length == 0 ? [] : files.Split('\n'),
                Enum.TryParse<VerifyKind>(r.GetString(r.GetOrdinal("kind")), out var kind) ? kind : VerifyKind.Full));
        }
        return list;
    }

    private SqliteCommand Command(SqliteTransaction? tx, string sql)
    {
        var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    private static void Set(SqliteCommand cmd, string name, object? value)
    {
        if (cmd.Parameters.Contains(name)) cmd.Parameters[name].Value = value ?? DBNull.Value;
        else cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static void Exec(SqliteConnection db, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static T? Scalar<T>(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        var v = cmd.ExecuteScalar();
        return v is null or DBNull ? default : (T)Convert.ChangeType(v, typeof(T), CultureInfo.InvariantCulture);
    }

    // ISO 8601 with fixed width, so text order equals time order in SQL.
    private static string FormatUtc(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);

    private static DateTime ParseUtc(string s) =>
        DateTime.ParseExact(s, "yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
}
