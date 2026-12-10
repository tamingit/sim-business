using Tx.Core.Data;

namespace Tx.Server;

/// <summary>
/// The IDb every service uses. In the desktop app the user picks the database at run time,
/// so the real connection is swapped in once it's known (and again if it changes).
/// </summary>
public sealed class SwitchableDb : IDb
{
    private volatile IDb? _inner;

    public bool IsConnected => _inner != null;

    public void Swap(IDb? inner)
    {
        var old = _inner;
        _inner = inner;
        if (old is IAsyncDisposable disposable && !ReferenceEquals(old, inner))
        {
            _ = disposable.DisposeAsync().AsTask();
        }
    }

    private IDb Inner => _inner ?? throw new NotConnectedException();

    public Task ExecuteAsync(string sql, Args? args = null, CancellationToken ct = default) => Inner.ExecuteAsync(sql, args, ct);

    public Task<List<string?[]>> QueryAsync(string sql, Args? args = null, CancellationToken ct = default) => Inner.QueryAsync(sql, args, ct);

    public Task RunBatchAsync(SqlBatch batch, CancellationToken ct = default) => Inner.RunBatchAsync(batch, ct);
}

public sealed class NotConnectedException : InvalidOperationException
{
    public NotConnectedException() : base("Connect to a PostgreSQL database first.")
    {
    }
}
