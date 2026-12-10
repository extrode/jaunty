using System.Data;
using System.Text;
using Microsoft.Extensions.Logging;

using Extrode.Jaunty.Configuration;
using Extrode.Jaunty.Internals.Parameters;

namespace Extrode.Jaunty.Interceptors;

/// <summary>
/// An <see cref="ICommandInterceptor"/> that logs command execution using <see cref="ILogger"/>.
/// </summary>
/// <remarks>
/// <para>
/// This interceptor provides comprehensive logging for Extrode.Jaunty command execution including:
/// </para>
/// <list type="bullet">
/// <item><description>SQL command text (configurable)</description></item>
/// <item><description>Parameter values (with sensitive data masking)</description></item>
/// <item><description>Execution duration</description></item>
/// <item><description>Slow query detection and warning</description></item>
/// <item><description>Exception details on failure</description></item>
/// </list>
/// <para>
/// Sensitive parameter names are automatically masked based on <see cref="LoggingConfiguration.SensitiveParameterNames"/>.
/// </para>
/// </remarks>
public sealed class LoggingInterceptor : ISyncCommandInterceptor
{
    private readonly ILogger<LoggingInterceptor> _logger;
    private readonly LoggingConfiguration _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoggingInterceptor"/> class.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    /// <param name="config">Logging configuration options.</param>
    public LoggingInterceptor(ILogger<LoggingInterceptor> logger, LoggingConfiguration? config = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _config = config ?? new LoggingConfiguration();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LoggingInterceptor"/> class with default configuration.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    public LoggingInterceptor(ILogger<LoggingInterceptor> logger)
        : this(logger, null)
    {
    }

    /// <inheritdoc/>
    public ValueTask OnCommandExecutingAsync(CommandContext context, CancellationToken cancellationToken)
    {
        if (!_logger.IsEnabled(_config.MinimumLogLevel))
            return new ValueTask();

        if (_config.LogSql)
        {
            var parametersMessage = _config.LogParameters && context.Parameters is not null
                ? FormatParameters(context.Parameters)
                : string.Empty;

            _logger.Log(
                _config.MinimumLogLevel,
                "Executing {CommandType}: {CommandText}{Parameters}",
                GetCommandTypeDescription(context.CommandType),
                context.CommandText,
                string.IsNullOrEmpty(parametersMessage) ? string.Empty : " Parameters: " + parametersMessage);
        }

        return new ValueTask();
    }

    /// <inheritdoc/>
    public ValueTask OnCommandExecutedAsync(CommandContext context, CancellationToken cancellationToken)
    {
        // AUD-R38-067: read live like every other flag; the configuration is a DI singleton that
        // may be changed after this interceptor was built.
        TimeSpan threshold = _config.SlowQueryThreshold;
        var isSlow = threshold > TimeSpan.Zero && context.Elapsed > threshold;
        var level = isSlow ? SlowQueryLevel(_config.MinimumLogLevel) : _config.MinimumLogLevel;

        if (!IsEnabledAtLevel(level))
            return new ValueTask();

        // AUD-R25: LogExecutionTime was declared, defaulted to true and documented, but had no
        // consumer anywhere - the elapsed time was formatted in regardless, so setting it to false
        // did nothing. Its three sibling flags (LogSql, LogParameters, SlowQueryThreshold) are all
        // honoured. Slow-query *detection* deliberately still works when it is off: the flag governs
        // whether the measurement appears in the message, not whether a slow query is worth warning
        // about, and the threshold quoted in that warning is configuration rather than a measurement.
        if (_config.LogExecutionTime)
        {
            _logger.Log(
                level,
                "Completed {CommandType} in {ElapsedMilliseconds:F2}ms{SlowQueryIndicator}",
                GetCommandTypeDescription(context.CommandType),
                context.Elapsed.TotalMilliseconds,
                isSlow ? $" (SLOW - exceeded {threshold.TotalMilliseconds}ms threshold)" : "");
        }
        else
        {
            _logger.Log(
                level,
                "Completed {CommandType}{SlowQueryIndicator}",
                GetCommandTypeDescription(context.CommandType),
                isSlow ? $" (SLOW - exceeded {threshold.TotalMilliseconds}ms threshold)" : "");
        }

        return new ValueTask();
    }

    /// <summary>
    /// AUD-R38-011: a slow query always went out at Warning, so with MinimumLogLevel at Error or
    /// Critical - every ordinary completion written at that level, the host filtering below it -
    /// the slow ones were the only completions the host dropped. A slow query is never quieter
    /// than an ordinary one now; None still means ordinary entries are off, and slow ones still
    /// warn.
    /// </summary>
    private static LogLevel SlowQueryLevel(LogLevel minimum) =>
        minimum > LogLevel.Warning && minimum != LogLevel.None ? minimum : LogLevel.Warning;

    /// <inheritdoc/>
    /// <remarks>
    /// AUD-R43 F01-2: some providers put a bound value in the error message - SQL Server's
    /// duplicate-key errors 2601 and 2627 end with "The duplicate key value is (...)" - and loggers
    /// render an attached exception with its message. So when <see cref="LoggingConfiguration.LogParameters"/>
    /// is off, or the command binds a parameter <see cref="LoggingConfiguration.IsSensitiveParameter"/>
    /// would mask, the entry carries the exception's type name in place of its message and does not
    /// attach the exception object. Otherwise the message and the exception are logged as before.
    /// </remarks>
    public ValueTask OnCommandFailedAsync(CommandContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (!IsEnabledAtLevel(LogLevel.Error))
            return new ValueTask();

        bool withhold = !_config.LogParameters
            || (context.Parameters is not null && HasSensitiveParameter(context.Parameters));

        Exception? attached = withhold ? null : exception;
        string errorMessage = withhold
            ? exception.GetType().FullName + " (message withheld: it may contain parameter values)"
            : exception.Message;

        if (_config.LogExecutionTime)
        {
            _logger.LogError(
                attached,
                "Failed executing {CommandType} after {ElapsedMilliseconds:F2}ms: {ErrorMessage}",
                GetCommandTypeDescription(context.CommandType),
                context.Elapsed.TotalMilliseconds,
                errorMessage);
        }
        else
        {
            _logger.LogError(
                attached,
                "Failed executing {CommandType}: {ErrorMessage}",
                GetCommandTypeDescription(context.CommandType),
                errorMessage);
        }

        return new ValueTask();
    }

    private bool IsEnabledAtLevel(LogLevel level) => _logger.IsEnabled(level);

    private static string GetCommandTypeDescription(CommandType commandType) => commandType switch
    {
        CommandType.Text => "SQL Text",
        CommandType.StoredProcedure => "Stored Procedure",
        CommandType.TableDirect => "Table Direct",
        _ => commandType.ToString()
    };


    private bool HasSensitiveParameter(object parameters)
    {
        IDictionary<string, object?>? named = ParameterBinder.AsNamedValues(parameters);
        if (named is not null)
        {
            foreach (KeyValuePair<string, object?> entry in named)
            {
                if (_config.IsSensitiveParameter(entry.Key))
                    return true;
            }

            return false;
        }

        if (parameters is System.Collections.IDictionary dict)
        {
            foreach (System.Collections.DictionaryEntry entry in dict)
            {
                if (_config.IsSensitiveParameter(entry.Key?.ToString()))
                    return true;
            }

            return false;
        }

        foreach (ParameterMetadata parameter in ParameterCache.Get(parameters.GetType()))
        {
            if (_config.IsSensitiveParameter(parameter.Name))
                return true;
        }

        return false;
    }

    private string FormatParameters(object parameters)
    {
        var sb = new StringBuilder();

        // AUD-R38-068: the binder's own notion of a named-value dictionary, so an ExpandoObject or
        // an IReadOnlyDictionary logs its entries rather than nothing or its Count/Keys/Values.
        IDictionary<string, object?>? named = ParameterBinder.AsNamedValues(parameters);
        if (named is not null)
        {
            var first = true;
            foreach (KeyValuePair<string, object?> entry in named)
            {
                if (!first) sb.Append(", ");
                first = false;

                sb.Append(entry.Key).Append("=").Append(FormatParameterValue(entry.Key, entry.Value));
            }
        }
        else if (parameters is System.Collections.IDictionary dict)
        {
            var first = true;
            foreach (System.Collections.DictionaryEntry entry in dict)
            {
                if (!first) sb.Append(", ");
                first = false;

                var name = entry.Key?.ToString() ?? "(unknown)";
                var value = FormatParameterValue(name, entry.Value);
                sb.Append(name).Append("=").Append(value);
            }
        }
        else
        {
            // The same metadata core binds the parameters from, rather than a second reflection
            // pass over the same type. That removes this file's last reflection site, and with it
            // the IL2070 suppression that stood in for a preservation mechanism it did not have.
            //
            // It also makes the log agree with the command. The old scan took every public instance
            // property, so it logged members ParameterCache skips - and called GetValue on a
            // set-only property, which throws. ParameterCache.Get already excludes indexers and
            // set-only properties, for reasons recorded on BuildMetadata.
            ParameterMetadata[] metadata = ParameterCache.Get(parameters.GetType());

            var first = true;
            foreach (ParameterMetadata parameter in metadata)
            {
                if (!first) sb.Append(", ");
                first = false;

                var value = FormatParameterValue(parameter.Name, parameter.Getter(parameters));
                sb.Append(parameter.Name).Append("=").Append(value);
            }
        }

        return sb.ToString();
    }

    private string FormatParameterValue(string paramName, object? value)
    {
        if (value is null || value == DBNull.Value)
            return "NULL";

        // AUD-R26: this was two exact-equality lookups, one raw and one prefix-stripped, so the
        // seeded "Password" masked a parameter called exactly Password and not NewPassword,
        // PasswordHash or password_hash. The configuration now owns the definition of "sensitive"
        // and handles the prefix, separators and whole-word matching in one place.
        if (_config.IsSensitiveParameter(paramName))
            return _config.MaskedValueFormat;

        return value switch
        {
            string s => $"\"{s}\"",
            DateTime dt => dt.ToString("O"),
            DateTimeOffset dto => dto.ToString("O"),
            bool b => b.ToString().ToLowerInvariant(),
            _ => value.ToString() ?? "NULL"
        };
    }

    /// <inheritdoc/>
    public void OnCommandExecuting(CommandContext context)
        => OnCommandExecutingAsync(context, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public void OnCommandExecuted(CommandContext context)
        => OnCommandExecutedAsync(context, CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public void OnCommandFailed(CommandContext context, Exception exception)
        => OnCommandFailedAsync(context, exception, CancellationToken.None).GetAwaiter().GetResult();
}
