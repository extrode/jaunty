using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Interceptors;

namespace Extrode.Jaunty.Tests.Unit.Interceptors;

/// <summary>
/// Unit tests for <see cref="LoggingInterceptor"/>.
/// Tests log levels, slow query detection, parameter masking, and exception handling.
/// </summary>
public class LoggingInterceptorTests
{
    #region Helpers

    private static TestLoggerProvider CreateTestProvider(LogLevel minimumLevel = LogLevel.Information)
    {
        return new TestLoggerProvider(minimumLevel);
    }

    private static ILogger<LoggingInterceptor> CreateLogger(TestLoggerProvider provider)
    {
        return provider;
    }

    private static IDbConnection CreateMockConnection()
    {
        return new TestDbConnection();
    }

    #endregion

    #region Constructor Tests

    [Fact]
    public void Constructor_WithNullLogger_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new LoggingInterceptor(null!));
    }

    [Fact]
    public void Constructor_WithNullConfig_UsesDefaultConfiguration()
    {
        var logger = CreateLogger(CreateTestProvider());
        var interceptor = new LoggingInterceptor(logger, null);

        Assert.NotNull(interceptor);
    }

    [Fact]
    public void Constructor_WithConfig_UsesProvidedConfiguration()
    {
        var logger = CreateLogger(CreateTestProvider());
        var config = new LoggingConfiguration
        {
            MinimumLogLevel = LogLevel.Debug,
            SlowQueryThreshold = TimeSpan.FromMilliseconds(500)
        };

        var interceptor = new LoggingInterceptor(logger, config);

        Assert.NotNull(interceptor);
    }

    #endregion

    #region OnCommandExecutingAsync Tests

    [Fact]
    public async Task OnCommandExecutingAsync_LogsSql_WhenLogSqlIsTrue()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = false };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("Executing SQL Text: SELECT * FROM Users", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_DoesNotLogSql_WhenLogSqlIsFalse()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = false };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        Assert.Empty(provider.Logs);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_LogsParameters_WhenLogParametersIsTrue()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object> { { "id", 42 } };
        var context = new CommandContext(
            "SELECT * FROM Users WHERE Id = @id",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("Parameters:", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_MasksSensitiveParameters()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        config.SensitiveParameterNames.Add("Password");
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object>
        {
            { "name", "John" },
            { "password", "secret123" }
        };
        var context = new CommandContext(
            "INSERT INTO Users (Name, Password) VALUES (@name, @password)",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("***MASKED***", logs[0].Message);
        Assert.DoesNotContain("secret123", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_MasksSensitiveParameters_ForAnonymousTypeParameters()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        config.SensitiveParameterNames.Add("Password");
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new { Name = "John", Password = "secret123" };
        var context = new CommandContext(
            "INSERT INTO Users (Name, Password) VALUES (@Name, @Password)",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("***MASKED***", logs[0].Message);
        Assert.DoesNotContain("secret123", logs[0].Message);
        Assert.Contains("John", logs[0].Message);
    }

    private sealed class UserParameters
    {
        public UserParameters(string name, string password)
        {
            Name = name;
            Password = password;
        }

        public string Name { get; }
        public string Password { get; }
    }

    [Fact]
    public async Task OnCommandExecutingAsync_MasksSensitiveParameters_ForRecordParameters()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        config.SensitiveParameterNames.Add("Password");
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new UserParameters("John", "secret123");
        var context = new CommandContext(
            "INSERT INTO Users (Name, Password) VALUES (@Name, @Password)",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("***MASKED***", logs[0].Message);
        Assert.DoesNotContain("secret123", logs[0].Message);
        Assert.Contains("John", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_RespectsMinimumLogLevel()
    {
        // Arrange
        var provider = CreateTestProvider(LogLevel.Error);
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { MinimumLogLevel = LogLevel.Warning, LogSql = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert - Warning level logs should be filtered out by the logger provider (which only accepts Error+)
        Assert.Empty(provider.Logs);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_SkipsWhenLoggerDisabled()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { MinimumLogLevel = LogLevel.None };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert - no log entry should have been written when logging is disabled
        Assert.Empty(provider.Logs);
    }

    #endregion

    #region OnCommandExecutedAsync Tests

    [Fact]
    public async Task OnCommandExecutedAsync_LogsCompletionWithElapsedTime()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration();
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(150));

        // Act
        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("Completed SQL Text in 150.00ms", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_LogsSlowQueryWarning_WhenExceedsThreshold()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { SlowQueryThreshold = TimeSpan.FromMilliseconds(100) };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(500));

        // Act
        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Equal(LogLevel.Warning, logs[0].Level);
        Assert.Contains("SLOW", logs[0].Message);
        Assert.Contains("100ms threshold", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_DoesNotLogSlowQuery_WhenThresholdIsZero()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { SlowQueryThreshold = TimeSpan.Zero };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromSeconds(5));

        // Act
        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.DoesNotContain("SLOW", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_RespectsMinimumLogLevel()
    {
        // Arrange
        var provider = CreateTestProvider(LogLevel.Error);
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { MinimumLogLevel = LogLevel.Warning };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(50));

        // Act
        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        // Assert - Warning level logs should be filtered out by the logger provider (which only accepts Error+)
        Assert.Empty(provider.Logs);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_LogsSlowQueryWarning_EvenWhenMinimumLogLevelDisablesInformation()
    {
        // Arrange - provider only accepts Warning+ (Information is disabled), and the configured
        // MinimumLogLevel (Information, the default) is itself below what the provider accepts.
        // AUD-R8: an early gate on _config.MinimumLogLevel used to short-circuit before the
        // slow-query-escalates-to-Warning logic ever ran, silently suppressing slow-query warnings
        // whenever the ambient logger was configured more restrictively than MinimumLogLevel.
        var provider = CreateTestProvider(LogLevel.Warning);
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { SlowQueryThreshold = TimeSpan.FromMilliseconds(100) };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(500));

        // Act
        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Equal(LogLevel.Warning, logs[0].Level);
        Assert.Contains("SLOW", logs[0].Message);
    }

    [Theory]
    [InlineData(LogLevel.Error)]
    [InlineData(LogLevel.Critical)]
    public async Task OnCommandExecutedAsync_SlowQuery_IsNeverQuieterThanAnOrdinaryOne(LogLevel minimum)
    {
        var provider = CreateTestProvider(minimum);
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { MinimumLogLevel = minimum, SlowQueryThreshold = TimeSpan.FromMilliseconds(100) };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(500));

        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Equal(minimum, logs[0].Level);
        Assert.Contains("SLOW", logs[0].Message);
    }

    [Theory]
    [InlineData(LogLevel.Trace)]
    [InlineData(LogLevel.Information)]
    [InlineData(LogLevel.Warning)]
    [InlineData(LogLevel.None)]
    public async Task OnCommandExecutedAsync_SlowQuery_WarnsWhenMinimumIsWarningOrBelowOrNone(LogLevel minimum)
    {
        var provider = CreateTestProvider(LogLevel.Trace);
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { MinimumLogLevel = minimum, SlowQueryThreshold = TimeSpan.FromMilliseconds(100) };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(500));

        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Equal(LogLevel.Warning, logs[0].Level);
    }

    #endregion

    #region OnCommandFailedAsync Tests

    [Fact]
    public async Task OnCommandFailedAsync_LogsErrorWithException()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration();
        var interceptor = new LoggingInterceptor(logger, config);
        var exception = new InvalidOperationException("Test exception");
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(50),
            exception);

        // Act
        await interceptor.OnCommandFailedAsync(context, exception, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Equal(LogLevel.Error, logs[0].Level);
        Assert.Contains("Failed executing SQL Text", logs[0].Message);
        Assert.Contains("Test exception", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandFailedAsync_LogsExceptionMessage()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration();
        var interceptor = new LoggingInterceptor(logger, config);
        var exception = new DataException("Database connection failed");
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(10),
            exception);

        // Act
        await interceptor.OnCommandFailedAsync(context, exception, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("Database connection failed", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandFailedAsync_LogParametersOff_WithholdsMessageAndException()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogParameters = false };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var exception = new DataException("The duplicate key value is (alice@example.com).");
        var context = new CommandContext(
            "INSERT INTO Users (Email) VALUES (@Email)",
            new { Email = "alice@example.com" },
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(10),
            exception);

        await interceptor.OnCommandFailedAsync(context, exception, CancellationToken.None);

        var entry = Assert.Single(provider.Logs);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.DoesNotContain("alice@example.com", entry.Message);
        Assert.Contains(typeof(DataException).FullName!, entry.Message);
        Assert.Null(entry.Exception);
    }

    [Fact]
    public void OnCommandFailed_SensitiveParameterBound_WithholdsMessageAndException()
    {
        var provider = CreateTestProvider();
        var interceptor = new LoggingInterceptor(CreateLogger(provider), new LoggingConfiguration());
        var exception = new DataException("The duplicate key value is (s3cr3t).");
        var context = new CommandContext(
            "INSERT INTO Users (Name, ApiKey) VALUES (@Name, @ApiKey)",
            new Dictionary<string, object?> { ["Name"] = "alice", ["ApiKey"] = "s3cr3t" },
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(10),
            exception);

        interceptor.OnCommandFailed(context, exception);

        var entry = Assert.Single(provider.Logs);
        Assert.DoesNotContain("s3cr3t", entry.Message);
        Assert.Null(entry.Exception);
    }

    [Fact]
    public async Task OnCommandFailedAsync_NoSensitiveParameter_LogsMessageAndException()
    {
        var provider = CreateTestProvider();
        var interceptor = new LoggingInterceptor(CreateLogger(provider), new LoggingConfiguration { LogExecutionTime = false });
        var exception = new DataException("The duplicate key value is (alice).");
        var context = new CommandContext(
            "INSERT INTO Users (Name) VALUES (@Name)",
            new { Name = "alice" },
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(10),
            exception);

        await interceptor.OnCommandFailedAsync(context, exception, CancellationToken.None);

        var entry = Assert.Single(provider.Logs);
        Assert.Contains("The duplicate key value is (alice).", entry.Message);
        Assert.Same(exception, entry.Exception);
    }

    #endregion

    #region CommandType Tests

    [Theory]
    [InlineData(CommandType.Text, "SQL Text")]
    [InlineData(CommandType.StoredProcedure, "Stored Procedure")]
    [InlineData(CommandType.TableDirect, "Table Direct")]
    public async Task OnCommandExecutingAsync_LogsCorrectCommandType(CommandType commandType, string expectedType)
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "command text",
            null,
            CreateMockConnection(),
            commandType);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains(expectedType, logs[0].Message);
    }

    #endregion

    #region Parameter Formatting Tests

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsStringParameters_WithQuotes()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object>
        {
            { "name", "John Doe" }
        };
        var context = new CommandContext(
            "SELECT * FROM Users WHERE Name = @name",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("\"John Doe\"", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsNullParameters_AsNULL()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object?>
        {
            { "name", null }
        };
        var context = new CommandContext(
            "SELECT * FROM Users WHERE Name = @name",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("NULL", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsBooleanParameters_AsLowerCase()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object>
        {
            { "active", true }
        };
        var context = new CommandContext(
            "SELECT * FROM Users WHERE Active = @active",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("true", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsDateTimeParameters_AsIso8601()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var testDate = new DateTime(2024, 1, 15, 10, 30, 0);
        var parameters = new System.Collections.Generic.Dictionary<string, object>
        {
            { "date", testDate }
        };
        var context = new CommandContext(
            "SELECT * FROM Users WHERE CreatedAt = @date",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("2024-01-15", logs[0].Message);
    }

    #endregion

    #region Dictionary Parameter Tests

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsDictionaryParameters()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object>
        {
            { "id", 42 },
            { "name", "Test" }
        };
        var context = new CommandContext(
            "SELECT * FROM Users WHERE Id = @id",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("id=42", logs[0].Message);
        Assert.Contains("name=\"Test\"", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_MasksSensitiveParameters_ForProviderPrefixedDictionaryKey()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        config.SensitiveParameterNames.Add("Password");
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object>
        {
            { "@Name", "John" },
            { "@Password", "secret123" }
        };
        var context = new CommandContext(
            "INSERT INTO Users (Name, Password) VALUES (@Name, @Password)",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("***MASKED***", logs[0].Message);
        Assert.DoesNotContain("secret123", logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_MasksSensitiveParameters_ForUnprefixedDictionaryKey()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        config.SensitiveParameterNames.Add("Password");
        var interceptor = new LoggingInterceptor(logger, config);
        var parameters = new System.Collections.Generic.Dictionary<string, object>
        {
            { "Name", "John" },
            { "Password", "secret123" }
        };
        var context = new CommandContext(
            "INSERT INTO Users (Name, Password) VALUES (@Name, @Password)",
            parameters,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        await interceptor.OnCommandExecutingAsync(context, CancellationToken.None);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("***MASKED***", logs[0].Message);
        Assert.DoesNotContain("secret123", logs[0].Message);
    }

    #endregion

    #region LogExecutionTime Tests (AUD-R25)

    // AUD-R25: LogExecutionTime was public, documented and defaulted to true, with zero consumers
    // anywhere in src/ or tests/ - the only occurrence in the repository was its own declaration.
    // The elapsed time was formatted into every completion and failure message regardless, so
    // setting it to false silently did nothing. Its three sibling flags on the same class are all
    // honoured, and AddJauntyLogging's own remarks listed those three by name while omitting this
    // one, which is what made it read as an oversight rather than a deliberate no-op.

    [Fact]
    public async Task OnCommandExecutedAsync_LogExecutionTimeFalse_OmitsTheElapsedTime()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogExecutionTime = false };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var context = new CommandContext(
            "SELECT * FROM Users", null, CreateMockConnection(), CommandType.Text,
            TimeSpan.FromMilliseconds(150));

        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        Assert.Single(provider.Logs);
        Assert.DoesNotContain("150.00ms", provider.Logs[0].Message);
        Assert.Contains("Completed SQL Text", provider.Logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_LogExecutionTimeTrue_KeepsTheElapsedTime()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogExecutionTime = true };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var context = new CommandContext(
            "SELECT * FROM Users", null, CreateMockConnection(), CommandType.Text,
            TimeSpan.FromMilliseconds(150));

        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        Assert.Contains("150.00ms", provider.Logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_LogExecutionTimeFalse_StillWarnsOnASlowQuery()
    {
        // The flag governs whether the measurement appears in the message, not whether a slow query
        // is worth warning about - detection must survive.
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration
        {
            LogExecutionTime = false,
            SlowQueryThreshold = TimeSpan.FromMilliseconds(100),
        };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var context = new CommandContext(
            "SELECT * FROM Users", null, CreateMockConnection(), CommandType.Text,
            TimeSpan.FromMilliseconds(500));

        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        Assert.Equal(LogLevel.Warning, provider.Logs[0].Level);
        Assert.Contains("SLOW", provider.Logs[0].Message);
        Assert.DoesNotContain("500.00ms", provider.Logs[0].Message);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_LogExecutionTimeFalse_WritesTheExactSlowAndOrdinaryMessages()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration
        {
            LogExecutionTime = false,
            SlowQueryThreshold = TimeSpan.FromMilliseconds(100),
        };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);

        await interceptor.OnCommandExecutedAsync(
            new CommandContext("SELECT 1", null, CreateMockConnection(), CommandType.Text, TimeSpan.FromMilliseconds(500)),
            CancellationToken.None);
        await interceptor.OnCommandExecutedAsync(
            new CommandContext("SELECT 1", null, CreateMockConnection(), CommandType.Text, TimeSpan.FromMilliseconds(50)),
            CancellationToken.None);

        Assert.Equal("Completed SQL Text (SLOW - exceeded 100ms threshold)", provider.Logs[0].Message);
        Assert.Equal("Completed SQL Text", provider.Logs[1].Message);
    }

    [Fact]
    public async Task OnCommandFailedAsync_LogExecutionTimeFalse_OmitsTheElapsedTime()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogExecutionTime = false };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var context = new CommandContext(
            "SELECT * FROM Users", null, CreateMockConnection(), CommandType.Text,
            TimeSpan.FromMilliseconds(75));

        await interceptor.OnCommandFailedAsync(context, new InvalidOperationException("boom"), CancellationToken.None);

        Assert.Single(provider.Logs);
        Assert.DoesNotContain("75.00ms", provider.Logs[0].Message);
        Assert.Contains("boom", provider.Logs[0].Message);
    }

    [Fact]
    public async Task OnCommandFailedAsync_LogExecutionTimeFalse_StillReportsTheException()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogExecutionTime = false };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var context = new CommandContext(
            "SELECT * FROM Users", null, CreateMockConnection(), CommandType.Text, TimeSpan.FromMilliseconds(75));
        var exception = new InvalidOperationException("boom");

        await interceptor.OnCommandFailedAsync(context, exception, CancellationToken.None);

        Assert.Equal(LogLevel.Error, provider.Logs[0].Level);
        Assert.Same(exception, provider.Logs[0].Exception);
    }

    [Fact]
    public void LogExecutionTime_DefaultsToTrue()
    {
        Assert.True(new LoggingConfiguration().LogExecutionTime);
    }

    #endregion

    #region Sync Wrapper Tests (round-32 AUD, LoggingInterceptor sync forwarders)

    [Fact]
    public void OnCommandExecuting_LogsSql_WhenLogSqlIsTrue()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration { LogSql = true, LogParameters = false };
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text);

        // Act
        interceptor.OnCommandExecuting(context);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("Executing SQL Text: SELECT * FROM Users", logs[0].Message);
    }

    [Fact]
    public void OnCommandExecuted_LogsCompletionWithElapsedTime()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration();
        var interceptor = new LoggingInterceptor(logger, config);
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(150));

        // Act
        interceptor.OnCommandExecuted(context);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Contains("Completed SQL Text in 150.00ms", logs[0].Message);
    }

    [Fact]
    public void OnCommandFailed_LogsErrorWithException()
    {
        // Arrange
        var provider = CreateTestProvider();
        var logger = CreateLogger(provider);
        var config = new LoggingConfiguration();
        var interceptor = new LoggingInterceptor(logger, config);
        var exception = new InvalidOperationException("Test exception");
        var context = new CommandContext(
            "SELECT * FROM Users",
            null,
            CreateMockConnection(),
            CommandType.Text,
            TimeSpan.FromMilliseconds(50),
            exception);

        // Act
        interceptor.OnCommandFailed(context, exception);

        // Assert
        var logs = provider.Logs;
        Assert.Single(logs);
        Assert.Equal(LogLevel.Error, logs[0].Level);
        Assert.Contains("Failed executing SQL Text", logs[0].Message);
        Assert.Contains("Test exception", logs[0].Message);
    }

    #endregion

    #region Round 38 (AUD-R38-067..069)

    [Fact]
    public async Task OnCommandExecutedAsync_SlowQueryThresholdChangedAfterConstruction_IsHonoured()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { SlowQueryThreshold = TimeSpan.FromMilliseconds(100) };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var context = new CommandContext("SELECT 1", null, CreateMockConnection(), CommandType.Text, TimeSpan.FromMilliseconds(500));

        config.SlowQueryThreshold = TimeSpan.Zero;
        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        config.SlowQueryThreshold = TimeSpan.FromMilliseconds(200);
        await interceptor.OnCommandExecutedAsync(context, CancellationToken.None);

        Assert.Equal(2, provider.Logs.Count);
        Assert.DoesNotContain("SLOW", provider.Logs[0].Message);
        Assert.Contains("SLOW - exceeded 200ms threshold", provider.Logs[1].Message);
    }

    [Fact]
    public async Task OnCommandExecutedAsync_SlowQueryThresholdEnabledAfterConstruction_DetectsSlowQueries()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { SlowQueryThreshold = TimeSpan.Zero };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);

        config.SlowQueryThreshold = TimeSpan.FromMilliseconds(100);
        await interceptor.OnCommandExecutedAsync(
            new CommandContext("SELECT 1", null, CreateMockConnection(), CommandType.Text, TimeSpan.FromMilliseconds(500)), CancellationToken.None);

        Assert.Contains("SLOW", Assert.Single(provider.Logs).Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsExpandoObjectParameters()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        dynamic parameters = new System.Dynamic.ExpandoObject();
        parameters.Id = 42;
        parameters.Password = "secret123";

        await interceptor.OnCommandExecutingAsync(
            new CommandContext("SELECT * FROM Users WHERE Id = @Id AND p = @Password", (object)parameters, CreateMockConnection(), CommandType.Text), CancellationToken.None);

        string message = Assert.Single(provider.Logs).Message;
        Assert.Contains("Id=42", message);
        Assert.Contains("Password=***MASKED***", message);
        Assert.DoesNotContain("secret123", message);
    }

    private sealed class ReadOnlyNamedValues : IReadOnlyDictionary<string, object?>
    {
        private readonly Dictionary<string, object?> _inner = new() { ["Id"] = 7 };

        public object? this[string key] => _inner[key];
        public IEnumerable<string> Keys => _inner.Keys;
        public IEnumerable<object?> Values => _inner.Values;
        public int Count => _inner.Count;
        public bool ContainsKey(string key) => _inner.ContainsKey(key);
        public bool TryGetValue(string key, out object? value) => _inner.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _inner.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsReadOnlyDictionaryEntries()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);

        await interceptor.OnCommandExecutingAsync(
            new CommandContext("SELECT * FROM Users WHERE Id = @Id", new ReadOnlyNamedValues(), CreateMockConnection(), CommandType.Text), CancellationToken.None);

        string message = Assert.Single(provider.Logs).Message;
        Assert.Contains("Id=7", message);
        Assert.DoesNotContain("Count=", message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsNonStringKeyedDictionaryEntries()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var parameters = new System.Collections.Hashtable { [1] = "one" };

        await interceptor.OnCommandExecutingAsync(
            new CommandContext("SELECT 1", parameters, CreateMockConnection(), CommandType.Text), CancellationToken.None);

        Assert.Contains("1=\"one\"", Assert.Single(provider.Logs).Message);
    }

    [Fact]
    public async Task OnCommandExecutingAsync_FormatsDateTimeOffsetAsRoundTrip()
    {
        var provider = CreateTestProvider();
        var config = new LoggingConfiguration { LogSql = true, LogParameters = true };
        var interceptor = new LoggingInterceptor(CreateLogger(provider), config);
        var at = new DateTimeOffset(2026, 10, 1, 12, 30, 45, TimeSpan.FromHours(2));

        await interceptor.OnCommandExecutingAsync(
            new CommandContext("SELECT 1 WHERE t = @At", new { At = at }, CreateMockConnection(), CommandType.Text), CancellationToken.None);

        Assert.Contains("At=2026-10-01T12:30:45.0000000+02:00", Assert.Single(provider.Logs).Message);
    }

    #endregion

    #region Test Helper Classes

    private class TestLoggerProvider : ILoggerProvider, ILogger<LoggingInterceptor>
    {
        private readonly LogLevel _minimumLevel;
        public List<LogEntry> Logs { get; } = new();

        public TestLoggerProvider(LogLevel minimumLevel = LogLevel.Information)
        {
            _minimumLevel = minimumLevel;
        }

        public ILogger CreateLogger(string categoryName)
        {
            return this;
        }

        public void Dispose() { }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= _minimumLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= _minimumLevel)
            {
                Logs.Add(new LogEntry
                {
                    Level = logLevel,
                    EventId = eventId,
                    Message = formatter(state, exception),
                    Exception = exception
                });
            }
        }
    }

    public class LogEntry
    {
        public LogLevel Level { get; set; }
        public EventId EventId { get; set; }
        public string Message { get; set; } = string.Empty;
        public Exception? Exception { get; set; }
    }

    private class TestDbConnection : IDbConnection
    {
        public string ConnectionString { get; set; } = "Data Source=:memory:";
        public int ConnectionTimeout => 15;
        public string Database => "TestDb";
        public string DataSource => "InMemory";
        public IDbTransaction? Transaction { get; set; }
        public ConnectionState State => ConnectionState.Open;

        public IDbCommand CreateCommand() => new TestDbCommand(this);
        public IDbTransaction BeginTransaction() => new TestDbTransaction();
        public IDbTransaction BeginTransaction(IsolationLevel il) => new TestDbTransaction();
        public void ChangeDatabase(string databaseName) { }
        public void Close() { }
        public void Open() { }
        public void Dispose() { }
    }

    private class TestDbCommand : IDbCommand
    {
        private readonly TestDbConnection _connection;

        public TestDbCommand(TestDbConnection connection)
        {
            _connection = connection;
        }

        public string CommandText { get; set; } = string.Empty;
        public int CommandTimeout { get; set; } = 30;
        public CommandType CommandType { get; set; } = CommandType.Text;
        public IDbConnection? Connection { get; set; }
        public IDataParameterCollection Parameters { get; } = new TestParameterCollection();
        public IDbTransaction? Transaction { get; set; }
        public UpdateRowSource UpdatedRowSource { get; set; } = UpdateRowSource.Both;

        public void Cancel() { }
        public int ExecuteNonQuery() => 0;
        public IDataReader ExecuteReader() => new TestDbDataReader();
        public IDataReader ExecuteReader(CommandBehavior behavior) => new TestDbDataReader();
        public object? ExecuteScalar() => null;
        public void Prepare() { }
        public void Dispose() { }

        public IDbDataParameter CreateParameter() => new TestDbParameter();
    }

    private class TestDbParameter : IDbDataParameter
    {
        public DbType DbType { get; set; }
        public ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public bool IsNullable => false;
        public string ParameterName { get; set; } = string.Empty;
        public string SourceColumn { get; set; } = string.Empty;
        public DataRowVersion SourceVersion { get; set; } = DataRowVersion.Current;
        public object? Value { get; set; }
        public byte Precision { get; set; }
        public byte Scale { get; set; }
        public int Size { get; set; }
    }

    private class TestParameterCollection : IDataParameterCollection
    {
        private readonly List<object> _parameters = new();

        public int Count => _parameters.Count;
        public object SyncRoot => this;
        public bool IsSynchronized => false;
        public bool IsReadOnly => false;
        public bool IsFixedSize => false;

        public int Add(object value) { _parameters.Add(value); return _parameters.Count - 1; }
        public bool Contains(object value) => _parameters.Contains(value);
        public bool Contains(string parameterName) => false;
        public void Clear() => _parameters.Clear();
        public int IndexOf(object value) => _parameters.IndexOf(value);
        public int IndexOf(string parameterName) => -1;
        public void Insert(int index, object value) => _parameters.Insert(index, value);
        public void Remove(object value) => _parameters.Remove(value);
        public void RemoveAt(int index) => _parameters.RemoveAt(index);
        public void RemoveAt(string parameterName) { }
        public object this[int index] { get => _parameters[index]; set => _parameters[index] = value; }
        public object this[string parameterName] { get => _parameters[0]; set => _parameters[0] = value; }
        public void CopyTo(Array array, int index) => ((System.Collections.IList)_parameters).CopyTo(array, index);
        public System.Collections.IEnumerator GetEnumerator() => _parameters.GetEnumerator();
    }

    private class TestDbTransaction : IDbTransaction
    {
        public IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        public IDbConnection? Connection { get; set; }
        public void Commit() { }
        public void Rollback() { }
        public void Dispose() { }
    }

    private class TestDbDataReader : IDataReader
    {
        public int Depth => 0;
        public bool IsClosed => false;
        public int RecordsAffected => 0;

        public void Close() { }
        public void Dispose() { }
        public DataTable GetSchemaTable() => new DataTable();
        public bool NextResult() => false;
        public bool Read() => false;
        public int GetOrdinal(string name) => 0;
        public bool GetBoolean(int i) => false;
        public byte GetByte(int i) => 0;
        public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferoffset, int length) => 0;
        public char GetChar(int i) => '\0';
        public long GetChars(int i, long fieldoffset, char[]? buffer, int bufferoffset, int length) => 0;
        public IDataReader GetData(int i) => this;
        public string GetDataTypeName(int i) => string.Empty;
        public DateTime GetDateTime(int i) => DateTime.MinValue;
        public decimal GetDecimal(int i) => 0;
        public double GetDouble(int i) => 0;
        public Type GetFieldType(int i) => typeof(string);
        public float GetFloat(int i) => 0;
        public Guid GetGuid(int i) => Guid.Empty;
        public short GetInt16(int i) => 0;
        public int GetInt32(int i) => 0;
        public long GetInt64(int i) => 0;
        public string GetName(int i) => string.Empty;
        public int FieldCount => 0;
        public string GetString(int i) => string.Empty;
        public object GetValue(int i) => string.Empty;
        public int GetValues(object[] values) => 0;
        public bool IsDBNull(int i) => true;
        public object this[int i] => string.Empty;
        public object this[string name] => string.Empty;
    }

    #endregion
}
