using System.Collections.Immutable;
using System.Globalization;
using System.Threading;
using Dapper;
using DnaX.Data.Migrations;
using DnaX.Hosting;
using Microsoft.Data.Sqlite;
using Monkeysphere.Core;

namespace Monkeysphere.Data;

public static class DomainRegistrySchema
{
    public const string DatabaseName = "MonkeysphereDomains";

    public static DnaXMigrationManifest Manifest { get; } = new(
        currentVersion: 7,
        migrations:
        [
            DnaXMigration.Sql(1, "domain-registry", "Create the Monkeysphere domain registry", """
                CREATE TABLE Domains (
                    Id TEXT NOT NULL PRIMARY KEY,
                    Name TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    IsDefault INTEGER NOT NULL CHECK (IsDefault IN (0, 1)),
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );

                CREATE UNIQUE INDEX IX_Domains_Default
                    ON Domains(IsDefault) WHERE IsDefault = 1;
                """),
            DnaXMigration.Sql(2, "domain-revisions", "Track domain name revisions", """
                ALTER TABLE Domains ADD COLUMN Revision TEXT NOT NULL DEFAULT '';
                UPDATE Domains SET Revision = lower(hex(randomblob(16)));
                CREATE TRIGGER Domains_Revision_Insert AFTER INSERT ON Domains BEGIN
                    UPDATE Domains SET Revision = lower(hex(randomblob(16))) WHERE Id = NEW.Id;
                END;
                CREATE TRIGGER Domains_Revision_Update AFTER UPDATE OF Name ON Domains BEGIN
                    UPDATE Domains SET Revision = lower(hex(randomblob(16))) WHERE Id = NEW.Id;
                END;
                """),
            DnaXMigration.Sql(3, "domain-command-receipts", "Persist domain management receipts and redacted audit", """
                CREATE TABLE DomainCommandReceipts (
                    Surface TEXT NOT NULL,
                    CredentialFingerprint TEXT NOT NULL,
                    Action TEXT NOT NULL,
                    IdempotencyKey TEXT NOT NULL,
                    DomainId TEXT NOT NULL,
                    RequestHash TEXT NOT NULL,
                    ReceiptJson TEXT NULL,
                    RetryUntilUtc TEXT NOT NULL,
                    ForgetAfterUtc TEXT NOT NULL,
                    PRIMARY KEY (Surface, CredentialFingerprint, Action, IdempotencyKey)
                );
                CREATE INDEX IX_DomainCommandReceipts_ForgetAfter ON DomainCommandReceipts (ForgetAfterUtc);
                CREATE TABLE DomainCommandAudit (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    DomainId TEXT NOT NULL,
                    Surface TEXT NOT NULL,
                    Action TEXT NOT NULL,
                    Outcome TEXT NOT NULL,
                    CorrelationId TEXT NOT NULL,
                    OccurredAtUtc TEXT NOT NULL
                );
                """),
            DnaXMigration.Sql(4, "domain-creation-reservations", "Reserve domain creation before initializing storage", """
                CREATE TABLE DomainCreations (
                    DomainId TEXT NOT NULL PRIMARY KEY,
                    Name TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    Surface TEXT NOT NULL,
                    CredentialFingerprint TEXT NOT NULL,
                    Action TEXT NOT NULL,
                    IdempotencyKey TEXT NOT NULL,
                    RequestHash TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UNIQUE (Surface, CredentialFingerprint, Action, IdempotencyKey)
                );
                CREATE TRIGGER DomainCreations_Reserve BEFORE INSERT ON DomainCreations
                WHEN EXISTS (SELECT 1 FROM Domains WHERE Id = NEW.DomainId OR Name = NEW.Name)
                BEGIN SELECT RAISE(ABORT, 'Domain already exists'); END;
                CREATE TRIGGER Domains_Reserved_Insert BEFORE INSERT ON Domains
                WHEN EXISTS (SELECT 1 FROM DomainCreations WHERE Name = NEW.Name AND DomainId <> NEW.Id)
                BEGIN SELECT RAISE(ABORT, 'Domain name is reserved'); END;
                CREATE TRIGGER Domains_Reserved_Rename BEFORE UPDATE OF Name ON Domains
                WHEN EXISTS (SELECT 1 FROM DomainCreations WHERE Name = NEW.Name AND DomainId <> NEW.Id)
                BEGIN SELECT RAISE(ABORT, 'Domain name is reserved'); END;
                """),
            DnaXMigration.Sql(5, "backstage-sessions", "Record time-boxed backstage activations for the whole deployment", """
                CREATE TABLE BackstageSessions (
                    AccountId TEXT NOT NULL PRIMARY KEY,
                    ActivatedAtUtc TEXT NOT NULL,
                    ExpiresAtUtc TEXT NOT NULL
                );
                CREATE INDEX IX_BackstageSessions_Expiry ON BackstageSessions (ExpiresAtUtc);
                """),
            DnaXMigration.Sql(6, "hidden-domains", "Let a domain be observable only from backstage", """
                ALTER TABLE Domains ADD COLUMN IsHidden INTEGER NOT NULL DEFAULT 0
                    CHECK (IsHidden IN (0, 1));

                -- The Default domain is what an invalid or obsolete selection resolves to. Hiding
                -- it would leave an ordinary caller with no domain at all, so storage refuses it
                -- rather than relying on every caller to remember.
                CREATE TRIGGER Domains_Default_NeverHidden_Insert BEFORE INSERT ON Domains
                WHEN NEW.IsDefault = 1 AND NEW.IsHidden = 1
                BEGIN SELECT RAISE(ABORT, 'The Default domain cannot be hidden'); END;
                CREATE TRIGGER Domains_Default_NeverHidden_Update BEFORE UPDATE OF IsHidden ON Domains
                WHEN NEW.IsDefault = 1 AND NEW.IsHidden = 1
                BEGIN SELECT RAISE(ABORT, 'The Default domain cannot be hidden'); END;

                -- Migration 2 bumped the revision on a name change only. Concealment is as much a
                -- change as a rename, and a stale revision would let a concurrent caller reveal a
                -- domain it had never seen hidden.
                DROP TRIGGER Domains_Revision_Update;
                CREATE TRIGGER Domains_Revision_Update AFTER UPDATE OF Name, IsHidden ON Domains BEGIN
                    UPDATE Domains SET Revision = lower(hex(randomblob(16))) WHERE Id = NEW.Id;
                END;
                """),
            DnaXMigration.Sql(7, "tag-catalogue", "Hold the tag catalogue for the whole deployment rather than per domain", """
                -- Tags are the first thing that deliberately spans domains. A tag has to be
                -- recognisable from another domain for typing an existing name to enable it there
                -- rather than mint a second tag, and the registry is the only deployment-wide
                -- store. Records still keep the tag's text in their own domain database, so a
                -- domain remains readable on its own and no cross-database key exists.
                CREATE TABLE Tags (
                    Id TEXT NOT NULL PRIMARY KEY,
                    Name TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    Colour TEXT NOT NULL,
                    Icon TEXT NOT NULL DEFAULT '#',
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    Revision TEXT NOT NULL DEFAULT ''
                );

                -- Which domains offer the tag. Membership is curation, not access control.
                CREATE TABLE TagDomains (
                    TagId TEXT NOT NULL,
                    DomainId TEXT NOT NULL,
                    PRIMARY KEY (TagId, DomainId),
                    FOREIGN KEY (TagId) REFERENCES Tags(Id) ON DELETE CASCADE
                );
                CREATE INDEX IX_TagDomains_Domain ON TagDomains(DomainId, TagId);

                -- Every catalogue edit that has to reach a domain database is queued here,
                -- because no transaction spans those files. 'rename' rewrites the stored text;
                -- 'strip' removes the tag from that domain's records after it loses membership or
                -- the tag is deleted. Without the queue an interrupted strip would leave records
                -- carrying a tag the catalogue has forgotten, with nothing to retry it.
                -- The primary key collapses repeated edits onto the newest intent.
                CREATE TABLE TagOutbox (
                    TagId TEXT NOT NULL,
                    DomainId TEXT NOT NULL,
                    Operation TEXT NOT NULL CHECK (Operation IN ('rename', 'strip')),
                    TargetName TEXT NOT NULL,
                    EnqueuedAtUtc TEXT NOT NULL,
                    LastAttemptAtUtc TEXT NOT NULL DEFAULT '',
                    PRIMARY KEY (TagId, DomainId)
                );

                CREATE TRIGGER Tags_Revision_Insert AFTER INSERT ON Tags BEGIN
                    UPDATE Tags SET Revision = lower(hex(randomblob(16))) WHERE Id = NEW.Id;
                END;
                CREATE TRIGGER Tags_Revision_Update AFTER UPDATE OF Name, Colour, Icon ON Tags BEGIN
                    UPDATE Tags SET Revision = lower(hex(randomblob(16))) WHERE Id = NEW.Id;
                END;
                CREATE TRIGGER TagDomains_Revision_Insert AFTER INSERT ON TagDomains BEGIN
                    UPDATE Tags SET Revision = lower(hex(randomblob(16))) WHERE Id = NEW.TagId;
                END;
                CREATE TRIGGER TagDomains_Revision_Delete AFTER DELETE ON TagDomains BEGIN
                    UPDATE Tags SET Revision = lower(hex(randomblob(16))) WHERE Id = OLD.TagId;
                END;
                """),
        ]);
}

internal static class DomainStoragePaths
{
    internal static string DatabaseRelativePath(Guid domainId) =>
        domainId == MonkeysphereDomains.DefaultId
            ? "monkeysphere.db"
            : Path.Combine("domains", domainId.ToString("N"), "monkeysphere.db");

    internal static string MediaRelativeRoot(Guid domainId) =>
        domainId == MonkeysphereDomains.DefaultId
            ? Path.Combine("media", "records")
            : Path.Combine("domains", domainId.ToString("N"), "media", "records");
}

internal sealed class DomainRegistryConnectionFactory(IDnaXPaths paths)
{
    internal SqliteConnection CreateConnection() => Create(paths.ResolveWritable("domains.db"));

    internal async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        SqliteConnection connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    internal static SqliteConnection Create(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
            ForeignKeys = true,
            DefaultTimeout = 30,
        };
        return new SqliteConnection(builder.ConnectionString);
    }
}

internal sealed class DomainMigrationTarget
{
    private readonly AsyncLocal<string?> _path = new();

    internal string? Path
    {
        get => _path.Value;
        set => _path.Value = value;
    }
}

internal sealed class MonkeysphereMigrationConnectionFactory(
    IDnaXPaths paths,
    DomainMigrationTarget target)
{
    internal SqliteConnection CreateConnection()
    {
        string path = target.Path ?? paths.ResolveWritable(DomainStoragePaths.DatabaseRelativePath(MonkeysphereDomains.DefaultId));
        return DomainRegistryConnectionFactory.Create(path);
    }
}

internal interface IDomainDatabaseMigrator
{
    Task MigrateAsync(Guid domainId, CancellationToken cancellationToken = default);
    Task<bool> IsCurrentAsync(Guid domainId, CancellationToken cancellationToken = default);
}

internal sealed class DomainDatabaseMigrator(
    IDnaXPaths paths,
    DomainMigrationTarget target,
    IDnaXDatabaseMigrator migrator) : IDomainDatabaseMigrator, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<bool> IsCurrentAsync(Guid domainId, CancellationToken cancellationToken = default)
    {
        string path = paths.ResolveWritable(DomainStoragePaths.DatabaseRelativePath(domainId));
        if (!File.Exists(path)) return false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            target.Path = path;
            var status = await migrator.GetStatusAsync(MonkeysphereDataExtensions.DatabaseName, cancellationToken).ConfigureAwait(false);
            if (status.State != DnaXMigrationState.Current) return false;
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 3,
            }.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await connection.ExecuteAsync(new CommandDefinition(
                "SELECT 1 FROM Records CROSS JOIN RecordTypes CROSS JOIN FieldDefinitions CROSS JOIN FieldValues CROSS JOIN Relationships LIMIT 0;",
                cancellationToken: cancellationToken)).ConfigureAwait(false);
            return true;
        }
        finally
        {
            target.Path = null;
            _gate.Release();
        }
    }

    public async Task MigrateAsync(Guid domainId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            target.Path = paths.ResolveWritable(DomainStoragePaths.DatabaseRelativePath(domainId));
            await migrator.MigrateAsync(MonkeysphereDataExtensions.DatabaseName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            target.Path = null;
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}

internal sealed class DefaultCurrentDomain : ICurrentDomainScope
{
    public Guid Id => MonkeysphereDomains.DefaultId;

    public IDisposable Use(Guid domainId)
    {
        if (domainId != Id)
        {
            throw new DomainValidationException("The requested domain is unavailable in this context.");
        }

        return EmptyScope.Instance;
    }

    // Only the Default domain exists in this context, so maintenance selection is the same check.
    public IDisposable UseForMaintenance(Guid domainId) => Use(domainId);

    private sealed class EmptyScope : IDisposable
    {
        internal static EmptyScope Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}

internal sealed partial class DomainCatalog(
    DomainRegistryConnectionFactory connections,
    IDomainDatabaseMigrator domainDatabases,
    IDnaXPaths paths,
    TimeProvider timeProvider) : IDomainCatalog, IDomainRegistry, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ImmutableArray<MonkeysphereDomain> _domains = [];

    public IReadOnlyList<MonkeysphereDomain> Snapshot => _domains;

    /// <summary>Unfiltered. See <see cref="IDomainRegistry"/> for why infrastructure needs it.</summary>
    public IReadOnlyList<MonkeysphereDomain> All => _domains;

    public MonkeysphereDomain DefaultDomain => _domains.FirstOrDefault(domain => domain.IsDefault)
        ?? throw new InvalidOperationException("The default domain has not been initialized.");

    public bool TryGet(Guid id, out MonkeysphereDomain? domain)
    {
        domain = _domains.FirstOrDefault(item => item.Id == id);
        return domain is not null;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            string now = Timestamp(timeProvider.GetUtcNow());
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT OR IGNORE INTO Domains (Id, Name, IsDefault, CreatedAtUtc, UpdatedAtUtc)
                SELECT @Id, 'Default', 1, @Now, @Now WHERE NOT EXISTS (SELECT 1 FROM Domains WHERE Id = @Id);
                """, new { Id = Key(MonkeysphereDomains.DefaultId), Now = now }, cancellationToken: cancellationToken)).ConfigureAwait(false);
            await RecoverCreationsAsync(connection, cancellationToken).ConfigureAwait(false);
            await RefreshAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MonkeysphereDomain> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        string normalized = MonkeysphereDomains.NormalizeName(name);
        Guid id = Guid.CreateVersion7();
        RecordCommandIdentity identity = new(id, "browser", new string('0', 64), "domains.create", Guid.CreateVersion7(),
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized))));
        RecordCommandReceipt receipt = await CreateReservedAsync(identity, normalized, cancellationToken).ConfigureAwait(false);
        return _domains.Single(domain => domain.Id == receipt.Items[0].Id);
    }
    public async Task<MonkeysphereDomain> RenameAsync(Guid id, string name, string? expectedRevision = null, CancellationToken cancellationToken = default)
    {
        string normalized = MonkeysphereDomains.NormalizeName(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            using SqliteTransaction transaction = connection.BeginTransaction();
            await RenameCoreAsync(connection, transaction, id, normalized, expectedRevision, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);

            ImmutableArray<MonkeysphereDomain> snapshot = await ReadSnapshotAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            _domains = snapshot;
            return snapshot.Single(domain => domain.Id == id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<MonkeysphereDomain> SetHiddenAsync(Guid id, bool hidden, string? expectedRevision = null, CancellationToken cancellationToken = default)
    {
        // Storage refuses to hide the Default domain, but saying so here gives the caller the real
        // reason rather than a raw constraint failure.
        if (hidden && id == MonkeysphereDomains.DefaultId)
        {
            throw new DomainValidationException("The Default domain cannot be hidden.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            using SqliteTransaction transaction = connection.BeginTransaction();
            int changed = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE Domains SET IsHidden = @Hidden, UpdatedAtUtc = @Now
                WHERE Id = @Id AND IsDefault = 0
                  AND (@ExpectedRevision IS NULL OR Revision = @ExpectedRevision);
                """,
                new
                {
                    Id = Key(id),
                    Hidden = hidden ? 1 : 0,
                    Now = Timestamp(timeProvider.GetUtcNow()),
                    ExpectedRevision = expectedRevision,
                },
                transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (changed != 1)
            {
                if (expectedRevision is not null)
                {
                    throw new ConcurrencyConflictException("The domain changed or was removed. Reload it before hiding or revealing it.");
                }

                throw new DomainValidationException("Domain was not found.");
            }

            ImmutableArray<MonkeysphereDomain> snapshot = await ReadSnapshotAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            _domains = snapshot;
            return snapshot.Single(domain => domain.Id == id);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task RenameCoreAsync(SqliteConnection connection, SqliteTransaction transaction,
        Guid id, string normalized, string? expectedRevision, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            int changed = await connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE Domains SET Name = @Name, UpdatedAtUtc = @Now
                    WHERE Id = @Id AND (@ExpectedRevision IS NULL OR Revision = @ExpectedRevision);
                    """, new { Id = Key(id), Name = normalized, Now = Timestamp(now), ExpectedRevision = expectedRevision },
                transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (changed != 1)
            {
                if (expectedRevision is not null) throw new ConcurrencyConflictException("The domain changed or was removed. Reload it before renaming.");
                throw new DomainValidationException("Domain was not found.");
            }
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new DomainValidationException("A domain with that name already exists.", exception);
        }

    }

    private async Task RefreshAsync(SqliteConnection connection, CancellationToken cancellationToken)
        => _domains = await ReadSnapshotAsync(connection, null, cancellationToken).ConfigureAwait(false);

    private static async Task<ImmutableArray<MonkeysphereDomain>> ReadSnapshotAsync(SqliteConnection connection, SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        IEnumerable<DomainRow> rows = await connection.QueryAsync<DomainRow>(new CommandDefinition("""
            SELECT Id, Name, IsDefault, CreatedAtUtc, UpdatedAtUtc, Revision, IsHidden
            FROM Domains
            ORDER BY IsDefault DESC, Name COLLATE NOCASE, Id;
            """, transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(row => new MonkeysphereDomain(
            Guid.ParseExact(row.Id, "D"),
            row.Name,
            row.IsDefault != 0,
            ParseTimestamp(row.CreatedAtUtc),
            ParseTimestamp(row.UpdatedAtUtc), row.Revision, row.IsHidden != 0)).ToImmutableArray();
    }

    private static string Key(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
    private static string Timestamp(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseTimestamp(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private sealed class DomainRow
    {
        public required string Revision { get; init; }
        public required string Id { get; init; }
        public required string Name { get; init; }
        public int IsDefault { get; init; }
        public required string CreatedAtUtc { get; init; }
        public required string UpdatedAtUtc { get; init; }
        public int IsHidden { get; init; }
    }

    public void Dispose() => _gate.Dispose();
}
