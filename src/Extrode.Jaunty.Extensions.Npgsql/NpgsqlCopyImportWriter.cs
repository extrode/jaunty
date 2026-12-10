using System.Data;
using Extrode.Jaunty.Import;
using Npgsql;

namespace Extrode.Jaunty.Extensions.Npgsql;

/// <summary>
/// An <see cref="ICopyImportWriter"/> over Npgsql's client-side
/// <c>COPY ... FROM STDIN</c> writer.
/// </summary>
internal sealed class NpgsqlCopyImportWriter : ICopyImportWriter, IAsyncDisposable
{
    private readonly NpgsqlCopyTextWriter _writer;

    private NpgsqlCopyImportWriter(NpgsqlCopyTextWriter writer) => _writer = writer;

    /// <summary>
    /// Opens a copy writer if <paramref name="connection"/> is an <see cref="NpgsqlConnection"/>,
    /// otherwise returns <see langword="null"/> so another factory can handle it.
    /// </summary>
    public static ICopyImportWriter? Open(IDbConnection connection, string copyCommand)
    {
        if (connection is not NpgsqlConnection npgsql)
            return null;

        // Npgsql 8.x declares this as TextWriter and 10.x as NpgsqlCopyTextWriter; the runtime type
        // is NpgsqlCopyTextWriter on both, so the cast is real on one TFM and identity on the other.
        var writer = (NpgsqlCopyTextWriter)npgsql.BeginTextImport(copyCommand);
        return new NpgsqlCopyImportWriter(writer);
    }

    /// <summary>
    /// AUD-R42 F02: the asynchronous form of <see cref="Open"/>. Waiting for the server to accept the
    /// COPY no longer blocks a thread, and <paramref name="cancellationToken"/> cancels that wait.
    /// </summary>
    public static async ValueTask<ICopyImportWriter?> OpenAsync(IDbConnection connection, string copyCommand, CancellationToken cancellationToken)
    {
        if (connection is not NpgsqlConnection npgsql)
            return null;

        // See Open for the cast.
        var writer = (NpgsqlCopyTextWriter)await npgsql.BeginTextImportAsync(copyCommand, cancellationToken).ConfigureAwait(false);
        return new NpgsqlCopyImportWriter(writer);
    }

    public TextWriter Writer => _writer;

    public void Cancel() => _writer.Cancel();

    public async ValueTask CancelAsync() => await _writer.CancelAsync().ConfigureAwait(false);

    public void Dispose() => _writer.Dispose();

    /// <summary>
    /// AUD-R38-012: completes the copy without blocking - the final flush, CopyDone and the wait for
    /// the server's CommandComplete. Npgsql 8.x on netstandard2.0 has no asynchronous disposal on
    /// the text writer, so that build completes synchronously.
    /// </summary>
    public ValueTask DisposeAsync()
    {
#if NETSTANDARD2_0
        _writer.Dispose();
        return default;
#else
        return _writer.DisposeAsync();
#endif
    }
}
