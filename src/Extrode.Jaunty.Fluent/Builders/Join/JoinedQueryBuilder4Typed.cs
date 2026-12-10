using System.Data;

using Extrode.Jaunty.Core;

namespace Extrode.Jaunty.Fluent;

// The typed and mapper terminals of the two-table query, which the root builder already
// implements over every join this query holds.
internal sealed partial class JoinedQuery4Builder<T1, T2, T3, T4>
{
    public List<T> Select<T>() where T : new() => _parent._parent.Select<T>();

    public List<T> Select<T>(Func<IDataReader, T> mapper) => _parent._parent.Select<T>(mapper);

    public T SelectFirst<T>() where T : new() => _parent._parent.SelectFirst<T>();

    public T SelectFirst<T>(Func<IDataReader, T> mapper) => _parent._parent.SelectFirst<T>(mapper);

    public T? SelectFirstOrDefault<T>() where T : new() => _parent._parent.SelectFirstOrDefault<T>();

    public T? SelectFirstOrDefault<T>(Func<IDataReader, T> mapper) => _parent._parent.SelectFirstOrDefault<T>(mapper);

    public Task<List<T>> SelectAsync<T>(CancellationToken cancellationToken = default) where T : new() => _parent._parent.SelectAsync<T>(cancellationToken);

    public Task<List<T>> SelectAsync<T>(Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectAsync<T>(mapper, cancellationToken);

    public Task<T> SelectFirstAsync<T>(CancellationToken cancellationToken = default) where T : new() => _parent._parent.SelectFirstAsync<T>(cancellationToken);

    public Task<T> SelectFirstAsync<T>(Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectFirstAsync<T>(mapper, cancellationToken);

    public Task<T?> SelectFirstOrDefaultAsync<T>(CancellationToken cancellationToken = default) where T : new() => _parent._parent.SelectFirstOrDefaultAsync<T>(cancellationToken);

    public Task<T?> SelectFirstOrDefaultAsync<T>(Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectFirstOrDefaultAsync<T>(mapper, cancellationToken);

    public List<T> SelectPartial<T>(string columns, Func<IDataReader, T> mapper) => _parent._parent.SelectPartial<T>(columns, mapper);

    public List<T> SelectPartial<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options) => _parent._parent.SelectPartial<T>(columns, mapper, options);

    public T SelectPartialFirst<T>(string columns, Func<IDataReader, T> mapper) => _parent._parent.SelectPartialFirst<T>(columns, mapper);

    public T SelectPartialFirst<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options) => _parent._parent.SelectPartialFirst<T>(columns, mapper, options);

    public T? SelectPartialFirstOrDefault<T>(string columns, Func<IDataReader, T> mapper) => _parent._parent.SelectPartialFirstOrDefault<T>(columns, mapper);

    public T? SelectPartialFirstOrDefault<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options) => _parent._parent.SelectPartialFirstOrDefault<T>(columns, mapper, options);

    public T SelectPartialSingle<T>(string columns, Func<IDataReader, T> mapper) => _parent._parent.SelectPartialSingle<T>(columns, mapper);

    public T SelectPartialSingle<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options) => _parent._parent.SelectPartialSingle<T>(columns, mapper, options);

    public T? SelectPartialSingleOrDefault<T>(string columns, Func<IDataReader, T> mapper) => _parent._parent.SelectPartialSingleOrDefault<T>(columns, mapper);

    public T? SelectPartialSingleOrDefault<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options) => _parent._parent.SelectPartialSingleOrDefault<T>(columns, mapper, options);

    public Task<List<T>> SelectPartialAsync<T>(string columns, Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialAsync<T>(columns, mapper, cancellationToken);

    public Task<List<T>> SelectPartialAsync<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialAsync<T>(columns, mapper, options, cancellationToken);

    public Task<T> SelectPartialFirstAsync<T>(string columns, Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialFirstAsync<T>(columns, mapper, cancellationToken);

    public Task<T> SelectPartialFirstAsync<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialFirstAsync<T>(columns, mapper, options, cancellationToken);

    public Task<T?> SelectPartialFirstOrDefaultAsync<T>(string columns, Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialFirstOrDefaultAsync<T>(columns, mapper, cancellationToken);

    public Task<T?> SelectPartialFirstOrDefaultAsync<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialFirstOrDefaultAsync<T>(columns, mapper, options, cancellationToken);

    public Task<T> SelectPartialSingleAsync<T>(string columns, Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialSingleAsync<T>(columns, mapper, cancellationToken);

    public Task<T> SelectPartialSingleAsync<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialSingleAsync<T>(columns, mapper, options, cancellationToken);

    public Task<T?> SelectPartialSingleOrDefaultAsync<T>(string columns, Func<IDataReader, T> mapper, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialSingleOrDefaultAsync<T>(columns, mapper, cancellationToken);

    public Task<T?> SelectPartialSingleOrDefaultAsync<T>(string columns, Func<IDataReader, T> mapper, CommandOptions options, CancellationToken cancellationToken = default) => _parent._parent.SelectPartialSingleOrDefaultAsync<T>(columns, mapper, options, cancellationToken);
}
