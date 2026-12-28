using System;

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

    /// <summary>
    /// SQLite connection string for EF Core. Pooling is off so that disposing a context really
    /// closes the connection: pooled connections would survive disposal and keep the temporary
    /// file locked, which previously forced cleanup to clear every pool in the process and made
    /// unrelated tests race on journal files.
    /// </summary>
    public string ConnString => $"Data Source={DbPath};Foreign Keys=False;Pooling=False";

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
    /// Retries deleting the temporary db file so no leftovers remain.
    /// </summary>
    public void Dispose()
    {
        // Fixture connections are not pooled, so disposing a context releases the file right
        // away; the retry only covers a context a test forgot to dispose and the OS taking a
        // moment to release the handle. Clearing every pool here is deliberately avoided: it is
        // a process-wide side effect that races with other tests using pooled connections.
        for (int i = 0; i < 5; i++)
        {
            try { System.IO.File.Delete(DbPath); break; }
            catch { System.Threading.Thread.Sleep(200); }
        }
    }
}
