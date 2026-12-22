using System;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ServerServices.Systemic;

/// <summary>
/// T682 (S82 D1): serialises the writes of one external identity. Hosts may already repeat a pair, so no unique index can
/// hold one host per pair; every write that names a pair — create, upsert, bind — looks the pair up and writes it under
/// this lock instead.
/// </summary>
public interface IExternalIdentityLock
{
    /// <summary>
    /// Holds the lock on <paramref name="provider"/>/<paramref name="externalId"/> of <paramref name="resource"/> until the
    /// result is disposed — dispose it before <paramref name="db"/>. Not acquired within the timeout: 409
    /// <c>identity_busy</c>, and nothing was written.
    /// </summary>
    Task<IAsyncDisposable> AcquireAsync(DbContext db, string resource, string provider, string externalId);
}

/// <summary>
/// On MariaDB, a named lock (<c>GET_LOCK</c>) held by the context's own connection, opened here and kept open until the
/// release, so every node of the API shares it; elsewhere (the in-memory provider of the tests) a lock in this process.
/// The name hashes the pair exactly, as the service compares it: another case is another pair. MariaDB's named locks are
/// per server, not per database, so two NetRisk databases on one server may wait on each other's equal pair — briefly.
/// </summary>
public sealed class ExternalIdentityLock(TimeSpan timeout) : IExternalIdentityLock
{
    public const string Hosts = "hosts";

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    public static ExternalIdentityLock Default { get; } = new(DefaultTimeout);

    // MariaDB caps a lock name at 64 characters: "netrisk." + resource + "." + 40 hexadecimal digits.
    private const int MaxResourceLength = 14;

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InProcess = new(StringComparer.Ordinal);

    /// <summary>The lock's name: the resource, then 160 bits of SHA-256 over the exact pair.</summary>
    public static string NameFor(string resource, string provider, string externalId)
    {
        if (resource.Length is 0 or > MaxResourceLength)
            throw new ArgumentOutOfRangeException(nameof(resource), "A resource name has 1 to 14 characters.");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(resource + '\u001f' + provider + '\u001f' + externalId));
        return $"netrisk.{resource}.{Convert.ToHexStringLower(hash)[..40]}";
    }

    public Task<IAsyncDisposable> AcquireAsync(DbContext db, string resource, string provider, string externalId)
    {
        var name = NameFor(resource, provider, externalId);
        return db.Database.IsRelational() ? NamedLockAsync(db, name) : InProcessAsync(name);
    }

    private static SystemicRequestException Busy() =>
        new(409, "identity_busy",
            "Another request is writing this external identity. Repeat the request. Nothing was written.");

    private async Task<IAsyncDisposable> InProcessAsync(string name)
    {
        var gate = InProcess.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(timeout)) throw Busy();
        return new Release(() =>
        {
            gate.Release();
            return Task.CompletedTask;
        });
    }

    private async Task<IAsyncDisposable> NamedLockAsync(DbContext db, string name)
    {
        // GET_LOCK takes whole seconds; never 0, which would not wait at all.
        var seconds = Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds));
        await db.Database.OpenConnectionAsync();
        try
        {
            switch (await ScalarAsync(db, "SELECT GET_LOCK(@name, @seconds)", name, seconds))
            {
                case 1L:
                    return new Release(async () =>
                    {
                        // Released explicitly: the pool keeps the session, and with it the lock, after the close.
                        try
                        {
                            await ScalarAsync(db, "SELECT RELEASE_LOCK(@name)", name, null);
                        }
                        finally
                        {
                            await db.Database.CloseConnectionAsync();
                        }
                    });
                case 0L:
                    throw Busy();
                default:
                    throw new InvalidOperationException($"The database could not take the named lock {name}.");
            }
        }
        catch
        {
            await db.Database.CloseConnectionAsync();
            throw;
        }
    }

    private static async Task<long?> ScalarAsync(DbContext db, string sql, string name, int? seconds)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        Add(command, "@name", name);
        if (seconds is { } value) Add(command, "@seconds", value);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToInt64(result);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class Release(Func<Task> release) : IAsyncDisposable
    {
        private int _released;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) await release();
        }
    }
}
