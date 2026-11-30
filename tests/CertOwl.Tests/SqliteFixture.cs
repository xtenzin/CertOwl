using System;
using Microsoft.Data.Sqlite;

namespace CertOwl.Tests;

/// <summary>
/// Throwaway SQLite database fixture.
/// Creates a uniquely named db file under the system temp directory on construction,
/// and cleans it up automatically on Dispose. Foreign Keys=False keeps the existing
/// cases working, which deliberately construct dangling foreign key scenarios.
/// </summary>
public sealed class TestSqliteDatabase : IDisposable
{
    /// <summary>Absolute path of the temporary database file.</summary>
    public string DbPath { get; }

    /// <summary>SQLite connection string for EF Core.</summary>
    public string ConnString => $"Data Source={DbPath};Foreign Keys=False";

    /// <summary>
    /// Creates a uniquely named SQLite file under the system temp directory and initializes the connection string.
    /// </summary>
    public TestSqliteDatabase()
    {
        DbPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"certowl-test-{Guid.NewGuid():N}.db");
    }

    /// <summary>
    /// Clears connection pools and retries deleting the temporary db file so no leftovers remain.
    /// </summary>
    public void Dispose()
    {
        // On Windows the SQLite file may be locked by connection pools;
        // clear all pools and retry to make sure cleanup happens.
        SqliteConnection.ClearAllPools();
        for (int i = 0; i < 5; i++)
        {
            try { System.IO.File.Delete(DbPath); break; }
            catch { System.Threading.Thread.Sleep(200); }
        }
    }
}
