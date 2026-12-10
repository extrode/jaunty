using Microsoft.Data.Sqlite;

using Extrode.Jaunty.Scaffolding.Abstractions;
using Extrode.Jaunty.Scaffolding.CodeGeneration;
using Extrode.Jaunty.Scaffolding.Configuration;
using Extrode.Jaunty.Scaffolding.Schema;

namespace Extrode.Jaunty.Scaffolding.Tests.Integration;

/// <summary>
/// Exact <c>ScaffoldResult</c> errors, explicit-provider versus auto-detected routing, and how an
/// exception chain thrown during generation is flattened into one message.
/// </summary>
public class ScaffolderExactOutcomeTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly string _connectionString;
    private readonly string _outputDir;

    public ScaffolderExactOutcomeTests()
    {
        _connectionString = $"Data Source=ExactOutcome_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _connection = new SqliteConnection(_connectionString);
        _connection.Open();
        _outputDir = Path.Combine(Path.GetTempPath(), $"JauntyExactOutcome_{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_outputDir))
            Directory.Delete(_outputDir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private void Exec(string sql)
    {
        using SqliteCommand cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private ScaffoldOptions Options(DatabaseProvider provider = DatabaseProvider.AutoDetect, string? connectionString = null) =>
        new()
        {
            ConnectionString = connectionString ?? _connectionString,
            Provider = provider,
            OutputDirectory = _outputDir,
            Namespace = "Test.Entities"
        };

    private sealed class ThrowingGenerator(Exception toThrow) : ICodeGenerator
    {
        public string GenerateEntity(TableSchema table, CodeGeneratorOptions options) => throw toThrow;
    }

    private async Task<string?> ErrorFromGeneratorThrowing(Exception ex)
    {
        Exec("CREATE TABLE widgets (id INTEGER PRIMARY KEY)");
        ScaffoldOptions options = Options();
        options.CodeGenerator = new ThrowingGenerator(ex);
        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(options);
        Assert.False(result.Success);
        return result.Error;
    }

    private sealed class ThrowingOnSecondGenerator : ICodeGenerator
    {
        private readonly EntityCodeGenerator _inner = new(new Providers.SQLite.SQLiteTypeMapper());
        private int _calls;

        public string GenerateEntity(TableSchema table, CodeGeneratorOptions options) =>
            ++_calls == 2 ? throw new InvalidOperationException("second table") : _inner.GenerateEntity(table, options);
    }

    [Fact]
    public async Task AGeneratorThrowingOnALaterTable_LeavesNoFileWritten()
    {
        Exec("CREATE TABLE gadgets (id INTEGER PRIMARY KEY)");
        Exec("CREATE TABLE widgets (id INTEGER PRIMARY KEY)");
        ScaffoldOptions options = Options();
        options.CodeGenerator = new ThrowingOnSecondGenerator();

        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(options);

        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(_outputDir, "Gadget.cs")));
        Assert.False(File.Exists(Path.Combine(_outputDir, "Widget.cs")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ListTables_ABlankConnectionString_Throws(string? connectionString)
    {
        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => new Scaffolder().ListTablesAsync(connectionString!, DatabaseProvider.AutoDetect, null));

        Assert.Equal("connectionString", ex.ParamName);
        Assert.StartsWith("Connection string is required.", ex.Message, StringComparison.Ordinal);
    }

    private static Exception Chain(params string[] messages)
    {
        Exception? inner = null;
        for (int i = messages.Length - 1; i >= 0; i--)
            inner = new InvalidOperationException(messages[i], inner);
        return inner!;
    }

    [Fact]
    public async Task AutoDetect_ResolvesASqliteConnectionString()
    {
        Exec("CREATE TABLE widgets (id INTEGER PRIMARY KEY)");

        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(Options());

        Assert.True(result.Success, result.Error);
        Assert.Equal([Path.Combine(_outputDir, "Widget.cs")], result.GeneratedFiles);
    }

    [Fact]
    public async Task AnExplicitProvider_IsUsedEvenWhenDetectionWouldDisagree()
    {
        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(Options(DatabaseProvider.SQLite, "Mode=Memory"));

        Assert.Equal("No tables found matching the specified criteria.", result.Error);
    }

    [Fact]
    public async Task ListTables_WithAnExplicitProvider_SkipsDetection()
    {
        IReadOnlyList<(string Schema, string Table)> tables =
            await new Scaffolder().ListTablesAsync("Mode=Memory", DatabaseProvider.SQLite);

        Assert.Empty(tables);
    }

    [Fact]
    public async Task TwoTablesSingularizingToOneClass_AreBothNamed()
    {
        Exec("CREATE TABLE product (id INTEGER PRIMARY KEY)");
        Exec("CREATE TABLE products (id INTEGER PRIMARY KEY)");

        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(Options());

        Assert.Equal(
            "Multiple tables map to the same generated class name: Product <- [product, products]. " +
            "Exclude one of the tables, or disable Singularize if their names differ only by plural; ClassPrefix/ClassSuffix apply to every table alike and cannot separate them.",
            result.Error);
    }

    private sealed class FixedSchemaReader(params TableSchema[] tables) : ISchemaReader
    {
        public Task<DatabaseSchema> ReadSchemaAsync(string connectionString, SchemaReaderOptions options, CancellationToken cancellationToken = default)
            => Task.FromResult(new DatabaseSchema { DatabaseName = "fixed", Tables = tables });
    }

    private static TableSchema Table(string schema, string name) =>
        new()
        {
            SchemaName = schema,
            TableName = name,
            Columns = [new ColumnSchema { ColumnName = "id", DataType = "INTEGER", OrdinalPosition = 1 }]
        };

    [Fact]
    public async Task TwoTablesOfOneNameInDifferentSchemas_AreQualifiedAndPointedAtIncludeSchemas()
    {
        var scaffolder = new Scaffolder(_ => (new FixedSchemaReader(Table("dbo", "Users"), Table("sales", "Users")), new Providers.SQLite.SQLiteTypeMapper()));

        ScaffoldResult result = await scaffolder.ScaffoldAsync(Options(DatabaseProvider.SQLite));

        Assert.Equal(
            "Multiple tables map to the same generated class name: User <- [dbo.Users, sales.Users]. " +
            "Tables in different schemas can only be separated with IncludeSchemas: ExcludeTables matches the bare table name, so it excludes them all. " +
            "For tables in one schema, exclude one of the tables, or disable Singularize if their names differ only by plural; ClassPrefix/ClassSuffix apply to every table alike and cannot separate them.",
            result.Error);
        Assert.False(Directory.Exists(_outputDir));
    }

    [Fact]
    public async Task ACollisionWithinOneSchema_KeepsTheBareNamesAndTheOneSchemaRemedy()
    {
        var scaffolder = new Scaffolder(_ => (new FixedSchemaReader(Table("dbo", "Product"), Table("dbo", "Products")), new Providers.SQLite.SQLiteTypeMapper()));

        ScaffoldResult result = await scaffolder.ScaffoldAsync(Options(DatabaseProvider.SQLite));

        Assert.Equal(
            "Multiple tables map to the same generated class name: Product <- [Product, Products]. " +
            "Exclude one of the tables, or disable Singularize if their names differ only by plural; ClassPrefix/ClassSuffix apply to every table alike and cannot separate them.",
            result.Error);
    }

    [Fact]
    public async Task AnExistingOutputFile_IsNamedWithTheForceHint()
    {
        Exec("CREATE TABLE widgets (id INTEGER PRIMARY KEY)");
        Directory.CreateDirectory(_outputDir);
        string existing = Path.Combine(_outputDir, "Widget.cs");
        await File.WriteAllTextAsync(existing, "// mine");

        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(Options());

        Assert.Equal($"File(s) already exists: {existing}. Use --force to overwrite.", result.Error);
    }

    [Fact]
    public async Task SeveralCollidingClassNames_AreJoinedWithSemicolons()
    {
        Exec("CREATE TABLE product (id INTEGER PRIMARY KEY)");
        Exec("CREATE TABLE products (id INTEGER PRIMARY KEY)");
        Exec("CREATE TABLE category (id INTEGER PRIMARY KEY)");
        Exec("CREATE TABLE categories (id INTEGER PRIMARY KEY)");

        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(Options());

        Assert.Equal(
            "Multiple tables map to the same generated class name: " +
            "Category <- [categories, category]; Product <- [product, products]. " +
            "Exclude one of the tables, or disable Singularize if their names differ only by plural; ClassPrefix/ClassSuffix apply to every table alike and cannot separate them.",
            result.Error);
    }

    [Fact]
    public async Task SeveralExistingOutputFiles_AreListedCommaSeparated()
    {
        Exec("CREATE TABLE widgets (id INTEGER PRIMARY KEY)");
        Exec("CREATE TABLE gadgets (id INTEGER PRIMARY KEY)");
        Directory.CreateDirectory(_outputDir);
        string gadget = Path.Combine(_outputDir, "Gadget.cs");
        string widget = Path.Combine(_outputDir, "Widget.cs");
        await File.WriteAllTextAsync(gadget, "// mine");
        await File.WriteAllTextAsync(widget, "// mine");

        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(Options());

        Assert.Equal($"File(s) already exists: {gadget}, {widget}. Use --force to overwrite.", result.Error);
    }

    [Fact]
    public async Task NullOptions_AreReportedAsSuch()
    {
        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(null!);

        Assert.Equal("Scaffold options are required. (Parameter 'options')", result.Error);
    }

    [Fact]
    public async Task AnInvalidNamespace_SaysWhatAValidOneIs()
    {
        ScaffoldOptions options = Options();
        options.Namespace = "1bad";

        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(options);

        Assert.Equal(
            "Namespace '1bad' is not a valid C# namespace. It must be a dot-separated sequence of " +
            "identifiers, each starting with a letter or underscore. (Parameter 'options')",
            result.Error);
    }

    [Fact]
    public async Task AnUndefinedProvider_IsNamed()
    {
        ScaffoldResult result = await new Scaffolder().ScaffoldAsync(Options((DatabaseProvider)99));

        Assert.Equal("Unknown provider: 99", result.Error);
    }

    [Fact]
    public async Task AnExceptionChain_IsJoinedOuterToInner()
    {
        Assert.Equal("outer -> middle -> root", await ErrorFromGeneratorThrowing(Chain("outer", "middle", "root")));
    }

    [Fact]
    public async Task ABlankOrAlreadyQuotedInnerMessage_IsNotRepeated()
    {
        Assert.Equal("failed:root -> last", await ErrorFromGeneratorThrowing(Chain("failed:root", " ", "root", "last")));
    }

    [Fact]
    public async Task AnExceptionChain_StopsAfterFiveInnerLevels()
    {
        Assert.Equal("e0 -> e1 -> e2 -> e3 -> e4 -> e5", await ErrorFromGeneratorThrowing(Chain("e0", "e1", "e2", "e3", "e4", "e5", "e6", "e7")));
    }
}
