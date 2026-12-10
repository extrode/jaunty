using System.Data;
using System.Data.Common;

using Extrode.Jaunty.Core;

namespace Extrode.Jaunty;

public static partial class Jaunty
{
    /// <summary>
    /// Asynchronously inserts an entity into the database and returns the generated identity value.
    /// </summary>
    /// <typeparam name="T">The entity type to insert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the insert against. Must be a <see cref="DbConnection"/>.</param>
    /// <param name="entity">The entity instance to insert. All writable properties are mapped to columns.</param>
    /// <param name="cancellationToken">
    /// A token to cancel the asynchronous operation. Defaults to <see cref="CancellationToken.None"/>.
    /// </param>
    /// <returns>
    /// A task containing the generated identity value (primary key) for identity columns, 
    /// or <c>1</c> for non-identity inserts.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A property marked <c>[DatabaseGenerated(DatabaseGeneratedOption.Identity)]</c> is treated as
    /// the identity column: it is left out of the INSERT and its generated value is returned.
    /// A property named <c>Id</c> or <c>{TypeName}Id</c> without that attribute is treated as an
    /// identity <strong>on the source-generated path only</strong>. The reflection path infers it as
    /// the key but not as an identity, so it sends the property's value on INSERT and this method
    /// returns <c>1</c> (rows affected). Mark the property with the attribute to get the same
    /// behaviour on both paths; see <see cref="Insert{T}(IDbConnection, T)"/>.
    /// </para>
    /// <para>
    /// The generated value is written back to the entity only for entities implementing <c>IEntity</c>
    /// or <c>IEntity&lt;T&gt;</c> with a numeric key. For other entities, use the returned value.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// public class Product
    /// {
    ///     [Key]
    ///     [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    ///     public int Id { get; set; }
    ///     public string Name { get; set; }
    ///     public decimal Price { get; set; }
    /// }
    /// 
    /// // Insert a new product
    /// var product = new Product { Name = "Widget", Price = 19.99m };
    /// long id = await connection.InsertAsync(product);
    /// 
    /// // The generated identity value is returned
    /// Console.WriteLine($"Inserted product with ID: {id}");
    /// </code>
    /// </example>
    /// <seealso cref="Insert{T}(IDbConnection, T)"/>
    /// <seealso cref="InsertAsync{T}(IDbConnection, T, CommandOptions, CancellationToken)"/>
    public static ValueTask<long> InsertAsync<T>(this IDbConnection connection, T entity, CancellationToken cancellationToken = default) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entity);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entity is null) throw new ArgumentNullException(nameof(entity));
#endif
        return connection is not DbConnection dbConnection
            ? throw new InvalidOperationException("Async connection requires a DbConnection or its subclass")
            : InsertCoreAsync(dbConnection, entity, default, cancellationToken);
    }

    /// <summary>
    /// Asynchronously inserts an entity into the database with command options and returns the generated identity value.
    /// </summary>
    /// <typeparam name="T">The entity type to insert. Must be a class with a parameterless constructor.</typeparam>
    /// <param name="connection">The database connection to execute the insert against. Must be a <see cref="DbConnection"/>.</param>
    /// <param name="entity">The entity instance to insert.</param>
    /// <param name="options">
    /// Command options for configuring the insert execution. Use 
    /// <see cref="CommandOptions{T}.WithTransaction(IDbTransaction)"/> for transactions or
    /// <see cref="CommandOptions{T}.WithTimeout(int)"/> for command timeout.
    /// </param>
    /// <param name="cancellationToken">
    /// A token to cancel the asynchronous operation. Defaults to <see cref="CancellationToken.None"/>.
    /// </param>
    /// <returns>
    /// A task containing the generated identity value, or <c>1</c> for non-identity inserts.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Use this overload when you need to execute the insert within a transaction or with a specific timeout.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// // Insert with transaction
    /// using var tx = connection.BeginTransaction();
    /// var product = new Product { Name = "Widget", Price = 19.99m };
    /// var id = await connection.InsertAsync(product, CommandOptions.WithTransaction(tx));
    /// tx.Commit();
    /// 
    /// // Insert with timeout
    /// var product = new Product { Name = "Widget", Price = 19.99m };
    /// var id = await connection.InsertAsync(
    ///     product, 
    ///     CommandOptions.WithTimeout(30));
    /// </code>
    /// </example>
    /// <seealso cref="CommandOptions{T}"/>
    /// <seealso cref="InsertAsync{T}(IDbConnection, T, CancellationToken)"/>
    public static ValueTask<long> InsertAsync<T>(this IDbConnection connection, T entity, CommandOptions options, CancellationToken cancellationToken = default) where T : new()
    {
#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entity);
#else
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (entity is null) throw new ArgumentNullException(nameof(entity));
#endif
        return connection is not DbConnection dbConnection
            ? throw new InvalidOperationException("Async connection requires a DbConnection or its subclass")
            : InsertCoreAsync(dbConnection, entity, options, cancellationToken);
    }
}