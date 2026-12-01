using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CertOwl.Data;

/// <summary>SQLite journal mode settings.</summary>
public static class SqliteJournalMode
{
    /// <summary>
    /// Switch the database to rollback journal mode (journal_mode=DELETE), without WAL.
    /// EF Core sets WAL when it creates a new SQLite database; on switching, SQLite first merges the data in
    /// the -wal file back into the main database file, after which every commit writes directly to the main file.
    /// This mode persists in the database file, so it must be called after migrations and before serving requests.
    /// </summary>
    /// <exception cref="InvalidOperationException">Switch failed (e.g. another connection is holding the database).</exception>
    public static void UseRollbackJournal(DatabaseFacade database)
    {
        var mode = database.SqlQueryRaw<string>("PRAGMA journal_mode = DELETE").AsEnumerable().FirstOrDefault();
        if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Failed to switch SQLite journal_mode to DELETE; current mode is {mode ?? "unknown"}.");
        }
    }
}
