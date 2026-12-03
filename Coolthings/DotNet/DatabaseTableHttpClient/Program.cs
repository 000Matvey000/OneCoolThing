using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Npgsql;

const string HelpFlag = "--help";
const string AgentInstructionsFlag = "--agent-instructions";
const string TestFlag = "--test";
const string ValidateConfigFlag = "--validate-config";

// Exit codes: 0 every request accepted (or nothing to send), 1 the run failed,
// 2 the run finished but at least one request was not accepted (see the
// tracking table). With 2, postProcess has still run.
const int ExitFailed = 1;
const int ExitNotAllAccepted = 2;

var options = new JsonSerializerOptions
{
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true
};

if (args.Length == 0)
{
    PrintMenu();
    return;
}

if (args[0].Equals(HelpFlag, StringComparison.OrdinalIgnoreCase))
{
    PrintHelp();
    return;
}

if (args[0].Equals(AgentInstructionsFlag, StringComparison.OrdinalIgnoreCase))
{
    PrintAgentInstructions();
    return;
}

if (args.Length == 2 && args[0].Equals(ValidateConfigFlag, StringComparison.OrdinalIgnoreCase))
{
    var validateConfigPath = args[1];
    if (!File.Exists(validateConfigPath))
    {
        Console.Error.WriteLine($"Config file not found: {validateConfigPath}");
        Environment.ExitCode = ExitFailed;
        return;
    }

    try
    {
        var configText = await File.ReadAllTextAsync(validateConfigPath);
        ValidateConfigSchema(configText);
        var parsed = JsonSerializer.Deserialize<IntegrationConfig>(configText, options)
                     ?? throw new InvalidOperationException("Config could not be parsed.");
        parsed.Validate();
        Console.WriteLine("Config schema validation passed.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex.Message);
        Environment.ExitCode = ExitFailed;
    }

    return;
}

if (args[0].Equals(ValidateConfigFlag, StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Invalid arguments.");
    PrintHelp();
    Environment.ExitCode = ExitFailed;
    return;
}

string configPath = args[0];
string? testOutputPath = null;
if (args.Length == 3 && args[1].Equals(TestFlag, StringComparison.OrdinalIgnoreCase))
{
    testOutputPath = args[2];
}
else if (args.Length > 1)
{
    Console.Error.WriteLine("Invalid arguments.");
    PrintHelp();
    Environment.ExitCode = ExitFailed;
    return;
}

if (!File.Exists(configPath))
{
    Console.Error.WriteLine($"Config file not found: {configPath}");
    Environment.ExitCode = ExitFailed;
    return;
}

RunLog? log = null;
RuntimeDirectories? runtime = null;
try
{
    var configText = await File.ReadAllTextAsync(configPath);
    ValidateConfigSchema(configText);
    var config = JsonSerializer.Deserialize<IntegrationConfig>(configText, options)
                 ?? throw new InvalidOperationException("Config could not be parsed.");

    config.Validate();

    runtime = RuntimeDirectories.From(config.Directories);
    runtime.EnsureDirectories();

    log = new RunLog(runtime.CreateFilePath(runtime.LogDirectory, "run", ".log"));
    var testMode = !string.IsNullOrWhiteSpace(testOutputPath);
    await log.WriteAsync($"Start integration '{config.IntegrationName}'{(testMode ? " (test: nothing is sent, postProcess is skipped)" : "")}.");

    var variables = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    // One connection for the whole run: a preProcess may hold a session lock
    // until its postProcess, and the tracking rows are written alongside.
    await using var connection = OpenConnection(config.Database);
    await connection.OpenAsync();

    // Sign in (and read any header secrets) before preProcess, so missing or
    // wrong credentials stop the run before anything is built.
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(config.Http.TimeoutSeconds) };
    var headers = config.Http.Headers.ToDictionary(
        h => h.Key, h => ValueResolver.Resolve(h.Value, variables)?.ToString() ?? string.Empty);
    var tokens = testMode || config.Http.Auth is null
        ? null
        : new TokenProvider(client, config.Http.Auth, variables, log, connection, config.Database.Provider, config.IntegrationName);
    var token = tokens is null ? null : await tokens.GetAsync();

    if (config.PreProcess is not null)
    {
        var captured = await ProcedureRunner.ExecuteAsync(connection, config.Database, config.PreProcess, variables, "preProcess", log);
        foreach (var (name, value) in captured)
        {
            variables["preProcess." + name] = value;
        }
    }

    var batchId = config.Tracking.BatchId is { Length: > 0 } batchIdRef
        ? ValueResolver.Resolve(batchIdRef, variables)?.ToString()
        : null;
    if (string.IsNullOrWhiteSpace(batchId))
    {
        batchId = Guid.NewGuid().ToString();
    }

    variables["run.batchId"] = batchId;
    await log.WriteAsync($"Batch id {batchId}.");

    var rows = await LoadRowsAsync(connection, config, variables);
    if (rows.Count == 0)
    {
        await log.WriteAsync("Source query returned no rows; nothing sent and postProcess skipped.");
        Console.WriteLine("No rows found to process.");
        return;
    }

    var messages = MessageBuilder.Build(config, rows, options);
    await log.WriteAsync($"{rows.Count} row(s) read, {messages.Count} request(s) to make.");

    var historyPath = runtime.CreateFilePath(runtime.HistoryDirectory, "history", ".json");
    await File.WriteAllTextAsync(historyPath, MessageBuilder.ToFileJson(config, messages, options));

    var tableName = TrackingTableName.Parse(config.Tracking.Table, config.Database.Provider);
    await TrackingStore.EnsureSchemaAsync(connection, config.Database.Provider, tableName);

    var accepted = new List<OutgoingMessage>();
    var notAccepted = 0;

    if (testMode)
    {
        var fullTestOutputPath = Path.GetFullPath(testOutputPath!);
        var parent = Path.GetDirectoryName(fullTestOutputPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        await File.WriteAllTextAsync(fullTestOutputPath, MessageBuilder.ToFileJson(config, messages, options));
        foreach (var message in messages)
        {
            await TrackingStore.InsertRecordAsync(connection, config.Database.Provider, tableName, config.IntegrationName,
                "TEST_WRITTEN", 0, message.Json, $"Payload written to {fullTestOutputPath}", null, batchId, message.Key);
        }

        await log.WriteAsync($"Test: {messages.Count} payload(s) written to {fullTestOutputPath}.");
    }
    else
    {
        // Uses the current token, which a 401 below may replace.
        async Task<(HttpSendResult Result, string? Error)> SendOnceAsync(string json)
        {
            try
            {
                return (await HttpDispatcher.SendAsync(client, config.Http, headers, token, json), null);
            }
            catch (Exception ex)
            {
                return (new HttpSendResult("ERROR", 0, string.Empty), DescribeException(ex));
            }
        }

        foreach (var message in messages)
        {
            var label = message.Key is null ? "payload" : $"'{message.Key}'";
            var (result, error) = await SendOnceAsync(message.Json);

            // A refused token may be replaced once a run (http.auth.tokenStore.refreshOn401AfterHours);
            // the request then goes again, and only that attempt is recorded.
            if (result.ResponseCode == 401 && tokens is not null && await tokens.RefreshAfter401Async(token) is { } renewed)
            {
                token = renewed;
                await log.WriteAsync($"{label}: 401 with the old token; sending it again with the new one.");
                (result, error) = await SendOnceAsync(message.Json);
            }

            await TrackingStore.InsertRecordAsync(connection, config.Database.Provider, tableName, config.IntegrationName,
                result.Status, result.ResponseCode, message.Json, result.ResponseBody, error, batchId, message.Key);

            if (result.Status == "SENT")
            {
                accepted.Add(message);
                await log.WriteAsync($"{label}: {result.ResponseCode}.");
            }
            else
            {
                notAccepted++;
                await log.WriteAsync($"{label}: NOT accepted, {(result.ResponseCode == 0 ? "no response" : result.ResponseCode.ToString(CultureInfo.InvariantCulture))}. " +
                                     Truncate(error ?? result.ResponseBody, 500));
            }
        }

        if (accepted.Count > 0)
        {
            var sentFilePath = runtime.CreateFilePath(runtime.SentDirectory, "sent", ".json");
            await File.WriteAllTextAsync(sentFilePath, MessageBuilder.ToFileJson(config, accepted, options));
        }
    }

    // postProcess runs whether or not every request was accepted, so the
    // database can record what was. It is skipped in test mode.
    if (config.PostProcess is not null)
    {
        if (testMode)
        {
            await log.WriteAsync("postProcess skipped (test).");
        }
        else
        {
            await ProcedureRunner.ExecuteAsync(connection, config.Database, config.PostProcess, variables, "postProcess", log);
        }
    }

    var summary = testMode
        ? $"Completed: TEST_WRITTEN ({messages.Count} payload(s))"
        : $"Completed: {accepted.Count} accepted, {notAccepted} not accepted of {messages.Count}";
    await log.WriteAsync(summary + ".");
    Console.WriteLine(summary);

    if (notAccepted > 0)
    {
        Console.Error.WriteLine($"{notAccepted} request(s) were not accepted; see the tracking table {config.Tracking.Table}.");
        Environment.ExitCode = ExitNotAllAccepted;
    }
}
catch (Exception ex)
{
    try
    {
        if (log is not null)
        {
            await log.WriteAsync("FAILED: " + ex);
        }

        // the configured error folder once the config was read, else ./error
        var errorDirectories = runtime ?? RuntimeDirectories.Fallback();
        errorDirectories.EnsureDirectories();
        var errorPath = errorDirectories.CreateFilePath(errorDirectories.ErrorDirectory, "error", ".log");
        await File.AppendAllTextAsync(errorPath, $"[{DateTimeOffset.UtcNow:O}] {ex}{Environment.NewLine}");
    }
    catch
    {
        // ignored so original error is still surfaced
    }

    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = ExitFailed;
}

static async Task<List<Dictionary<string, object?>>> LoadRowsAsync(DbConnection connection, IntegrationConfig config,
    IReadOnlyDictionary<string, object?> variables)
{
    var columnNames = config.Payload.IsColumnMode
        ? new[] { config.Payload.KeyColumn!, config.Payload.Column! }
        : config.Mapping!.HeaderFields
            .Select(f => f.Source)
            .Concat(config.Mapping.DetailFields.Select(f => f.Source))
            .Concat(config.GrainChecker!.HeaderKeys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    await using var command = connection.CreateCommand();
    command.CommandText = BuildSourceQuery(config.Database, columnNames);
    command.CommandTimeout = config.Database.CommandTimeoutSeconds;

    foreach (var (name, raw) in config.Database.Parameters)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = ValueResolver.Resolve(raw, variables) ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    var rows = new List<Dictionary<string, object?>>(capacity: 256);

    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }

        rows.Add(row);
    }

    return rows;
}

static string BuildSourceQuery(DatabaseConfig database, string[] columns)
{
    if (!string.IsNullOrWhiteSpace(database.SourceQuery))
    {
        EnsureReadOnlySourceQuery(database.SourceQuery);
        return database.SourceQuery;
    }

    if (string.IsNullOrWhiteSpace(database.Table))
    {
        throw new InvalidOperationException("Database.table is required when database.sourceQuery is not provided.");
    }

    var table = TrackingTableName.Parse(database.Table, database.Provider);
    var projected = string.Join(", ", columns.Select(c => QuoteIdentifier(database.Provider, c)));
    return $"SELECT {projected} FROM {table.ToSqlIdentifier()}";
}

static void EnsureReadOnlySourceQuery(string sourceQuery)
{
    var trimmed = sourceQuery.Trim();
    if (trimmed.EndsWith(';'))
    {
        trimmed = trimmed[..^1].TrimEnd();
    }

    if (trimmed.Contains(';'))
    {
        throw new InvalidOperationException("database.sourceQuery must be a single read-only statement.");
    }

    if (!trimmed.StartsWith("select", StringComparison.OrdinalIgnoreCase) &&
        !trimmed.StartsWith("with", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("database.sourceQuery must start with SELECT or WITH.");
    }

    if (Regex.IsMatch(trimmed, @"\b(insert|update|delete|drop|alter|truncate|merge|create|execute|exec)\b",
            RegexOptions.IgnoreCase))
    {
        throw new InvalidOperationException("database.sourceQuery must be read-only.");
    }
}

static DbConnection OpenConnection(DatabaseConfig database)
{
    var connectionString = ValueResolver.Resolve(database.ConnectionString, new Dictionary<string, object?>())?.ToString();
    return database.Provider.ToLowerInvariant() switch
    {
        "sqlserver" => new SqlConnection(connectionString),
        "postgresql" => new NpgsqlConnection(connectionString),
        _ => throw new InvalidOperationException("database.provider must be either 'sqlserver' or 'postgresql'.")
    };
}

static string QuoteIdentifier(string provider, string identifier)
{
    IdentifierGuard.Validate(identifier, "identifier");
    return provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase)
        ? $"[{identifier}]"
        : $"\"{identifier}\"";
}

static string DescribeException(Exception ex)
{
    var parts = new List<string>();
    for (var current = ex; current is not null; current = current.InnerException)
    {
        parts.Add($"{current.GetType().Name}: {current.Message}");
    }

    return string.Join(" -> ", parts);
}

static string Truncate(string? text, int length) =>
    string.IsNullOrEmpty(text) ? string.Empty : text.Length <= length ? text : text[..length] + "...";

static void ValidateConfigSchema(string configText)
{
    using var configDocument = JsonDocument.Parse(configText, new JsonDocumentOptions
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    });

    // config/config.schema.json is built into the assembly (see the .csproj),
    // so the schema always matches this build and there is no file to deploy.
    using var schemaStream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("config.schema.json")
                             ?? throw new InvalidOperationException("The config schema is missing from this build (embedded resource 'config.schema.json').");
    using var schemaDocument = JsonDocument.Parse(schemaStream);
    var errors = SimpleJsonSchemaValidator.Validate(configDocument.RootElement, schemaDocument.RootElement);
    if (errors.Count == 0)
    {
        return;
    }

    throw new InvalidOperationException("Config schema validation failed:\n" + string.Join('\n', errors));
}

static void PrintMenu()
{
    Console.WriteLine("DatabaseTableHttpClient");
    Console.WriteLine("-----------------------");
    Console.WriteLine("Commands:");
    Console.WriteLine("  DatabaseTableHttpClient <config.json>");
    Console.WriteLine("  DatabaseTableHttpClient <config.json> --test <output.json>");
    Console.WriteLine("  DatabaseTableHttpClient --validate-config <config.json>");
    Console.WriteLine("  DatabaseTableHttpClient --help");
    Console.WriteLine("  DatabaseTableHttpClient --agent-instructions");
}

static void PrintHelp()
{
    Console.WriteLine("Config-driven database table to HTTP client.");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  DatabaseTableHttpClient <config.json>");
    Console.WriteLine("  DatabaseTableHttpClient <config.json> --test <output.json>");
    Console.WriteLine("  DatabaseTableHttpClient --validate-config <config.json>");
    Console.WriteLine();
    Console.WriteLine("Runs an optional preProcess procedure, reads the source rows, builds the request");
    Console.WriteLine("body or bodies (payload.mode 'mapping': one header/detail document; 'column': one");
    Console.WriteLine("request per row from a JSON column), sends them, records each attempt in the");
    Console.WriteLine("tracking table and runs an optional postProcess procedure. --test writes the");
    Console.WriteLine("payloads to a file instead of sending and skips postProcess.");
    Console.WriteLine();
    Console.WriteLine("Exit codes: 0 all accepted (or nothing to send), 1 failed, 2 finished but not all accepted.");
}

static void PrintAgentInstructions()
{
    Console.WriteLine("Agent prompt template:");
    Console.WriteLine("1) Describe database provider (sqlserver or postgresql), connection string, and source table/query.");
    Console.WriteLine("2) Choose payload.mode: 'mapping' (header/detail field mappings) or 'column' (each row holds its own JSON body).");
    Console.WriteLine("3) For 'mapping': header and detail mappings (source -> target) and the header grain keys.");
    Console.WriteLine("4) Optional pre/post-processing stored procedures, their parameters and output parameters.");
    Console.WriteLine("5) Provide API URL, method, headers, optional bearer-token auth, and tracking table name.");
    Console.WriteLine("6) Provide output directories for log/history/error/sent or allow defaults.");
}

file sealed class IntegrationConfig
{
    public required string IntegrationName { get; init; }
    public required DatabaseConfig Database { get; init; }
    public ProcedureConfig? PreProcess { get; init; }
    public ProcedureConfig? PostProcess { get; init; }
    public PayloadConfig Payload { get; init; } = new();
    public MappingConfig? Mapping { get; init; }
    public GrainCheckerConfig? GrainChecker { get; init; }
    public required HttpConfig Http { get; init; }
    public required TrackingConfig Tracking { get; init; }
    public DirectoryConfig? Directories { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(IntegrationName))
        {
            throw new InvalidOperationException("integrationName is required.");
        }

        Database.Validate();
        PreProcess?.Validate("preProcess");
        PostProcess?.Validate("postProcess");
        Payload.Validate();

        if (!Payload.IsColumnMode)
        {
            if (Mapping is null || GrainChecker is null)
            {
                throw new InvalidOperationException("mapping and grainChecker are required when payload.mode is 'mapping'.");
            }

            Mapping.Validate();
            GrainChecker.Validate();
        }

        Http.Validate();
        Tracking.Validate();
    }
}

file sealed class DatabaseConfig
{
    public required string Provider { get; init; }
    public required string ConnectionString { get; init; }
    public string? Table { get; init; }
    public string? SourceQuery { get; init; }
    public Dictionary<string, JsonElement> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int CommandTimeoutSeconds { get; init; } = 300;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Provider))
        {
            throw new InvalidOperationException("database.provider is required.");
        }

        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            throw new InvalidOperationException("database.connectionString is required.");
        }

        if (string.IsNullOrWhiteSpace(Table) && string.IsNullOrWhiteSpace(SourceQuery))
        {
            throw new InvalidOperationException("database.table or database.sourceQuery is required.");
        }
    }
}

file sealed class ProcedureConfig
{
    public required string Procedure { get; init; }
    public Dictionary<string, JsonElement> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    // name -> System.Data.DbType name (Guid, String, Int32, DateTime, ...)
    public Dictionary<string, string> OutputParameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    // SQL Server only: the procedure's RETURN value must be one of these (default [0]).
    public List<int> SuccessReturnCodes { get; init; } = [];

    public void Validate(string label)
    {
        if (string.IsNullOrWhiteSpace(Procedure))
        {
            throw new InvalidOperationException($"{label}.procedure is required.");
        }

        foreach (var (name, typeName) in OutputParameters)
        {
            if (!Enum.TryParse<DbType>(typeName, ignoreCase: true, out _))
            {
                throw new InvalidOperationException(
                    $"{label}.outputParameters.{name}: '{typeName}' is not a System.Data.DbType (e.g. Guid, String, Int32).");
            }
        }
    }
}

file sealed class PayloadConfig
{
    // mapping: one document built from mapping/grainChecker (header + details)
    // column:  one request per source row; the row's `column` holds the body
    public string Mode { get; init; } = "mapping";
    public string? Column { get; init; }
    public string? KeyColumn { get; init; }

    public bool IsColumnMode => Mode.Equals("column", StringComparison.OrdinalIgnoreCase);

    public void Validate()
    {
        if (!IsColumnMode && !Mode.Equals("mapping", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("payload.mode must be 'mapping' or 'column'.");
        }

        if (IsColumnMode && (string.IsNullOrWhiteSpace(Column) || string.IsNullOrWhiteSpace(KeyColumn)))
        {
            throw new InvalidOperationException("payload.column and payload.keyColumn are required when payload.mode is 'column'.");
        }
    }
}

file sealed class MappingConfig
{
    public required List<FieldMapping> HeaderFields { get; init; }
    public required List<FieldMapping> DetailFields { get; init; }

    public void Validate()
    {
        if (HeaderFields.Count == 0)
        {
            throw new InvalidOperationException("mapping.headerFields requires at least one entry.");
        }

        foreach (var field in HeaderFields.Concat(DetailFields))
        {
            field.Validate();
        }
    }
}

file sealed class FieldMapping
{
    public required string Source { get; init; }
    public required string Target { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Source) || string.IsNullOrWhiteSpace(Target))
        {
            throw new InvalidOperationException("mapping fields must include source and target.");
        }
    }
}

file sealed class GrainCheckerConfig
{
    public required List<string> HeaderKeys { get; init; }

    public void Validate()
    {
        if (HeaderKeys.Count == 0)
        {
            throw new InvalidOperationException("grainChecker.headerKeys requires at least one key.");
        }
    }
}

file sealed class HttpConfig
{
    public required string Url { get; init; }
    public string Method { get; init; } = "POST";
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public AuthConfig? Auth { get; init; }
    public int TimeoutSeconds { get; init; } = 100;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            throw new InvalidOperationException("http.url is required.");
        }

        if (!Uri.TryCreate(Url, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException("http.url must be absolute.");
        }

        Auth?.Validate();
    }
}

file sealed class AuthConfig
{
    // bearerToken: POST tokenBody to tokenUrl (once per run, or only when due
    // with a tokenStore), then send "Authorization: Bearer <token>" on every request.
    public string Type { get; init; } = "bearerToken";
    public required string TokenUrl { get; init; }
    public BasicAuthConfig? BasicAuth { get; init; }          // sent on the token request only
    public Dictionary<string, string> TokenBody { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string TokenBodyFormat { get; init; } = "json";   // json | form
    public string? TokenProperty { get; init; }               // default: access_token, else token
    public TokenStoreConfig? TokenStore { get; init; }

    public void Validate()
    {
        if (BasicAuth is not null && (string.IsNullOrWhiteSpace(BasicAuth.Username) || string.IsNullOrWhiteSpace(BasicAuth.Password)))
        {
            throw new InvalidOperationException("http.auth.basicAuth needs username and password.");
        }

        if (TokenStore is not null && string.IsNullOrWhiteSpace(TokenStore.Table))
        {
            throw new InvalidOperationException("http.auth.tokenStore.table is required.");
        }

        if (TokenStore?.RefreshOn401AfterHours < 0)
        {
            throw new InvalidOperationException("http.auth.tokenStore.refreshOn401AfterHours must be 0 or more.");
        }

        if (!Type.Equals("bearerToken", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("http.auth.type must be 'bearerToken'.");
        }

        if (!Uri.TryCreate(TokenUrl, UriKind.Absolute, out _))
        {
            throw new InvalidOperationException("http.auth.tokenUrl must be absolute.");
        }

        if (!TokenBodyFormat.Equals("json", StringComparison.OrdinalIgnoreCase) &&
            !TokenBodyFormat.Equals("form", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("http.auth.tokenBodyFormat must be 'json' or 'form'.");
        }
    }
}

file sealed class BasicAuthConfig
{
    public required string Username { get; init; }
    public required string Password { get; init; }
}

file sealed class TokenStoreConfig
{
    // One row per integrationName: RefreshDays (NULL = get a new token every
    // run), the token and when it was fetched. Created if missing.
    public required string Table { get; init; }

    // On a 401, replace the stored token (once a run) if it is at least this
    // many hours old. Not set: a 401 is recorded like any other error.
    public int? RefreshOn401AfterHours { get; init; }
}

file sealed class TrackingConfig
{
    public required string Table { get; init; }

    // Stored on every tracking row (BatchId) and available as $run.batchId.
    // Usually "$preProcess.<output>"; a new GUID per run when not set.
    public string? BatchId { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Table))
        {
            throw new InvalidOperationException("tracking.table is required.");
        }
    }
}

file sealed class DirectoryConfig
{
    public string? LogDirectory { get; init; }
    public string? HistoryDirectory { get; init; }
    public string? ErrorDirectory { get; init; }
    public string? SentDirectory { get; init; }
}

file sealed class RuntimeDirectories
{
    public required string LogDirectory { get; init; }
    public required string HistoryDirectory { get; init; }
    public required string ErrorDirectory { get; init; }
    public required string SentDirectory { get; init; }

    public static RuntimeDirectories From(DirectoryConfig? config)
    {
        var cwd = Directory.GetCurrentDirectory();
        return new RuntimeDirectories
        {
            LogDirectory = Resolve(config?.LogDirectory, cwd, "log"),
            HistoryDirectory = Resolve(config?.HistoryDirectory, cwd, "history"),
            ErrorDirectory = Resolve(config?.ErrorDirectory, cwd, "error"),
            SentDirectory = Resolve(config?.SentDirectory, cwd, "sent")
        };
    }

    public static RuntimeDirectories Fallback()
    {
        var cwd = Directory.GetCurrentDirectory();
        return new RuntimeDirectories
        {
            LogDirectory = Path.Combine(cwd, "log"),
            HistoryDirectory = Path.Combine(cwd, "history"),
            ErrorDirectory = Path.Combine(cwd, "error"),
            SentDirectory = Path.Combine(cwd, "sent")
        };
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(HistoryDirectory);
        Directory.CreateDirectory(ErrorDirectory);
        Directory.CreateDirectory(SentDirectory);
    }

    public string CreateFilePath(string directory, string prefix, string extension)
    {
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        return Path.Combine(directory, $"{prefix}_{stamp}{extension}");
    }

    private static string Resolve(string? configuredPath, string cwd, string fallbackFolder)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return Path.Combine(cwd, fallbackFolder);
        }

        return Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.GetFullPath(Path.Combine(cwd, configuredPath));
    }
}

file sealed class RunLog(string path)
{
    public Task WriteAsync(string line) =>
        File.AppendAllTextAsync(path, $"[{DateTimeOffset.UtcNow:O}] {line}{Environment.NewLine}");
}

/// <summary>
/// Config values that start with '$' are references: "$env:NAME" reads an
/// environment variable (for secrets: they never live in the config), and
/// "$preProcess.x" / "$run.batchId" read values captured earlier in the run.
/// Anything else is used as written.
/// </summary>
file static class ValueResolver
{
    public static object? Resolve(object? raw, IReadOnlyDictionary<string, object?> variables)
    {
        if (raw is JsonElement json)
        {
            raw = json.ValueKind switch
            {
                JsonValueKind.String => json.GetString(),
                // boxed separately: "? l : GetDouble()" alone would make every number a double
                JsonValueKind.Number => json.TryGetInt64(out var l) ? (object)l : json.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => json.ToString()
            };
        }

        if (raw is not string text || !text.StartsWith('$'))
        {
            return raw;
        }

        if (text.StartsWith("$env:", StringComparison.OrdinalIgnoreCase))
        {
            var name = text[5..];
            return Environment.GetEnvironmentVariable(name)
                   ?? throw new InvalidOperationException($"The config reads environment variable '{name}', which is not set.");
        }

        var key = text[1..];
        if (!variables.TryGetValue(key, out var value))
        {
            throw new InvalidOperationException(
                $"The config references '{text}' but no such value was captured. Available: " +
                (variables.Count == 0 ? "(none)" : string.Join(", ", variables.Keys.Select(k => "$" + k))));
        }

        return value;
    }
}

file static class ProcedureRunner
{
    /// <summary>
    /// Runs a configured stored procedure and returns its output parameters.
    /// On SQL Server its RETURN value must be in successReturnCodes; any
    /// result sets it returns are logged (first row of each) and discarded.
    /// </summary>
    public static async Task<Dictionary<string, object?>> ExecuteAsync(DbConnection connection, DatabaseConfig database,
        ProcedureConfig procedure, IReadOnlyDictionary<string, object?> variables, string label, RunLog log)
    {
        var isSqlServer = database.Provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase);

        await using var command = connection.CreateCommand();
        command.CommandText = TrackingTableName.Parse(procedure.Procedure, database.Provider).ToSqlIdentifier();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandTimeout = database.CommandTimeoutSeconds;

        DbParameter? returnValue = null;
        if (isSqlServer)
        {
            returnValue = command.CreateParameter();
            returnValue.ParameterName = "@RETURN_VALUE";
            returnValue.DbType = DbType.Int32;
            returnValue.Direction = ParameterDirection.ReturnValue;
            command.Parameters.Add(returnValue);
        }

        foreach (var (name, raw) in procedure.Parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = ParameterName(name, isSqlServer);
            parameter.Value = ValueResolver.Resolve(raw, variables) ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        var outputs = new Dictionary<string, DbParameter>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, typeName) in procedure.OutputParameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = ParameterName(name, isSqlServer);
            parameter.DbType = Enum.Parse<DbType>(typeName, ignoreCase: true);
            parameter.Direction = ParameterDirection.InputOutput;
            parameter.Value = DBNull.Value;
            if (parameter.DbType is DbType.String or DbType.AnsiString or DbType.StringFixedLength or DbType.AnsiStringFixedLength)
            {
                parameter.Size = 4000;
            }

            command.Parameters.Add(parameter);
            outputs[name.TrimStart('@')] = parameter;
        }

        await log.WriteAsync($"{label}: executing {procedure.Procedure} ...");

        await using (var reader = await command.ExecuteReaderAsync())
        {
            var set = 0;
            do
            {
                var rows = 0;
                while (await reader.ReadAsync())
                {
                    if (rows == 0)
                    {
                        var values = Enumerable.Range(0, reader.FieldCount)
                            .Select(i => $"{reader.GetName(i)}={(reader.IsDBNull(i) ? "(null)" : reader.GetValue(i))}");
                        await log.WriteAsync($"{label}: result set {set}: {string.Join(", ", values)}");
                    }

                    rows++;
                }

                set++;
            } while (await reader.NextResultAsync());
        }

        if (returnValue is not null)
        {
            var code = returnValue.Value is int i ? i : -1;
            var allowed = procedure.SuccessReturnCodes.Count > 0 ? procedure.SuccessReturnCodes : [0];
            if (!allowed.Contains(code))
            {
                throw new InvalidOperationException(
                    $"{label}: {procedure.Procedure} returned {code}; expected one of [{string.Join(", ", allowed)}].");
            }
        }

        var captured = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, parameter) in outputs)
        {
            captured[name] = parameter.Value == DBNull.Value ? null : parameter.Value;
        }

        await log.WriteAsync($"{label}: {procedure.Procedure} done" +
                             (captured.Count == 0 ? "." : $" ({string.Join(", ", captured.Select(c => $"{c.Key}={c.Value ?? "(null)"}"))})."));
        return captured;
    }

    // SqlClient wants "@name"; Npgsql matches a procedure's own names without it.
    private static string ParameterName(string name, bool isSqlServer) =>
        isSqlServer ? (name.StartsWith('@') ? name : "@" + name) : name.TrimStart('@');
}

file static class GrainChecker
{
    public static void Validate(IReadOnlyList<Dictionary<string, object?>> rows, IntegrationConfig config)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            foreach (var key in config.GrainChecker!.HeaderKeys)
            {
                if (!rows[i].TryGetValue(key, out var value) || value is null || string.IsNullOrWhiteSpace(value.ToString()))
                {
                    throw new InvalidOperationException($"Grain check failed at row {i}: missing header key '{key}'.");
                }
            }
        }
    }
}

file sealed record OutgoingMessage(string? Key, string Json);

file static class MessageBuilder
{
    public static List<OutgoingMessage> Build(IntegrationConfig config, IReadOnlyList<Dictionary<string, object?>> rows,
        JsonSerializerOptions options)
    {
        if (!config.Payload.IsColumnMode)
        {
            GrainChecker.Validate(rows, config);
            return [new OutgoingMessage(null, JsonSerializer.Serialize(PayloadBuilder.Build(config, rows), options))];
        }

        // Every body is checked before anything is sent: a bad one means the
        // query is wrong, and a half-sent run is harder to reason about.
        var messages = new List<OutgoingMessage>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].TryGetValue(config.Payload.KeyColumn!, out var key);
            rows[i].TryGetValue(config.Payload.Column!, out var body);

            var keyText = key?.ToString();
            if (string.IsNullOrWhiteSpace(keyText))
            {
                throw new InvalidOperationException($"Row {i} has no value in payload.keyColumn '{config.Payload.KeyColumn}'.");
            }

            if (body is not string json || string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidOperationException($"Row '{keyText}' has no JSON in payload.column '{config.Payload.Column}'.");
            }

            try
            {
                using var _ = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"Row '{keyText}': payload.column '{config.Payload.Column}' is not valid JSON ({ex.Message}).");
            }

            messages.Add(new OutgoingMessage(keyText, json));
        }

        return messages;
    }

    /// <summary>The history/test/sent file: the payload itself, or for column mode an array of {recordKey, payload}.</summary>
    public static string ToFileJson(IntegrationConfig config, IReadOnlyList<OutgoingMessage> messages, JsonSerializerOptions options)
    {
        if (!config.Payload.IsColumnMode)
        {
            return messages.Count == 0 ? "[]" : messages[0].Json;
        }

        var array = new JsonArray(messages
            .Select(m => (JsonNode)new JsonObject { ["recordKey"] = m.Key, ["payload"] = JsonNode.Parse(m.Json) })
            .ToArray());
        return array.ToJsonString(options);
    }
}

file static class PayloadBuilder
{
    public static object Build(IntegrationConfig config, IReadOnlyList<Dictionary<string, object?>> rows)
    {
        var grouped = rows.GroupBy(r => MakeKey(r, config.GrainChecker!.HeaderKeys), StringComparer.OrdinalIgnoreCase);

        var records = grouped.Select(group =>
        {
            var first = group.First();
            var header = MapFields(config.Mapping!.HeaderFields, first);
            var details = group.Select(row => MapFields(config.Mapping.DetailFields, row)).ToList();

            return new
            {
                header,
                details
            };
        }).ToList();

        return new
        {
            integrationName = config.IntegrationName,
            generatedAtUtc = DateTimeOffset.UtcNow,
            recordCount = records.Count,
            records
        };
    }

    private static Dictionary<string, object?> MapFields(IEnumerable<FieldMapping> mappings,
        IReadOnlyDictionary<string, object?> row)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in mappings)
        {
            row.TryGetValue(mapping.Source, out var value);
            result[mapping.Target] = value;
        }

        return result;
    }

    private static string MakeKey(IReadOnlyDictionary<string, object?> row, IEnumerable<string> keyColumns)
    {
        return string.Join("|", keyColumns.Select(c => row.TryGetValue(c, out var v) ? v?.ToString() ?? string.Empty : string.Empty));
    }
}

/// <summary>
/// The run's bearer token. Neither the credentials nor the token are ever logged.
/// </summary>
file sealed class TokenProvider(HttpClient client, AuthConfig auth, IReadOnlyDictionary<string, object?> variables,
    RunLog log, DbConnection connection, string provider, string integrationName)
{
    // Set once this run has fetched a token, or has decided after a 401 not
    // to: either way it fetches no more.
    private bool _settled;

    /// <summary>
    /// Without a tokenStore a new token is fetched every run. With one, the
    /// stored token is used until it is RefreshDays old (judged by the
    /// database's clock); then, or when RefreshDays is NULL or there is no
    /// token yet, a new one is fetched and stored.
    /// </summary>
    public async Task<string> GetAsync()
    {
        if (auth.TokenStore is null)
        {
            _settled = true;
            return await FetchAsync();
        }

        var table = TrackingTableName.Parse(auth.TokenStore.Table, provider);
        await TokenStore.EnsureSchemaAsync(connection, provider, table);

        var stored = await TokenStore.ReadAsync(connection, provider, table, integrationName);
        if (stored is { IsFresh: true, Token: { Length: > 0 } current })
        {
            await log.WriteAsync($"Using the token stored in {auth.TokenStore.Table} (fetched {stored.FetchedAt:yyyy-MM-dd HH:mm} UTC; " +
                                 $"refreshed every {stored.RefreshDays} day(s)).");
            return current;
        }

        await log.WriteAsync(stored switch
        {
            null => $"No row for '{integrationName}' in {auth.TokenStore.Table}: getting a token (the row is added with RefreshDays NULL, so every run gets one until RefreshDays is set).",
            { RefreshDays: null or < 1 } => $"RefreshDays is not set for '{integrationName}' in {auth.TokenStore.Table}: getting a new token.",
            { Token: null or "" } => $"No token stored yet for '{integrationName}': getting one.",
            _ => $"The stored token is {stored.RefreshDays} day(s) old or more (fetched {stored.FetchedAt:yyyy-MM-dd HH:mm} UTC): getting a new one."
        });

        _settled = true;
        var token = await FetchAsync();
        await TokenStore.SaveAsync(connection, provider, table, integrationName, token);
        await log.WriteAsync($"New token stored in {auth.TokenStore.Table}.");
        return token;
    }

    /// <summary>
    /// After a 401: the token to send the request again with, or null to leave
    /// it failed. Only with tokenStore.refreshOn401AfterHours, and decided once
    /// a run: if the store holds a newer token than <paramref name="current"/>
    /// (another run refreshed it) that one is used; otherwise a token this run
    /// did not fetch itself, and that is at least that many hours old by the
    /// database's clock, is replaced and stored. A failed refresh keeps the
    /// stored token.
    /// </summary>
    public async Task<string?> RefreshAfter401Async(string? current)
    {
        if (_settled || auth.TokenStore?.RefreshOn401AfterHours is not { } minHours)
        {
            return null;
        }

        _settled = true;
        var table = TrackingTableName.Parse(auth.TokenStore.Table, provider);
        var stored = await TokenStore.ReadAsync(connection, provider, table, integrationName);
        if (stored?.Token is { Length: > 0 } newer && newer != current)
        {
            await log.WriteAsync($"401: {auth.TokenStore.Table} holds a newer token than the one this run started with; using it.");
            return newer;
        }

        if (stored?.AgeMinutes is { } age && age < minHours * 60)
        {
            await log.WriteAsync($"401, but the token is only {age / 60.0:0.#} hour(s) old and http.auth.tokenStore.refreshOn401AfterHours " +
                                 $"is {minHours}, so it is not replaced this run. The first 401 once it is {minHours} hour(s) old will replace it.");
            return null;
        }

        await log.WriteAsync($"401: the stored token (fetched {stored?.FetchedAt:yyyy-MM-dd HH:mm} UTC) was refused; getting a new one.");
        string token;
        try
        {
            token = await FetchAsync();
        }
        catch (Exception ex)
        {
            await log.WriteAsync($"Getting a new token failed, so the stored one is kept and the remaining requests use it: {ex.Message}");
            return null;
        }

        await TokenStore.SaveAsync(connection, provider, table, integrationName, token);
        await log.WriteAsync($"New token stored in {auth.TokenStore.Table}.");
        return token;
    }

    private async Task<string> FetchAsync()
    {
        var fields = auth.TokenBody.ToDictionary(
            f => f.Key, f => ValueResolver.Resolve(f.Value, variables)?.ToString() ?? string.Empty);

        HttpContent content = auth.TokenBodyFormat.Equals("form", StringComparison.OrdinalIgnoreCase)
            ? new FormUrlEncodedContent(fields)
            : new StringContent(JsonSerializer.Serialize(fields), Encoding.UTF8, "application/json");

        using var request = new HttpRequestMessage(HttpMethod.Post, auth.TokenUrl) { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (auth.BasicAuth is not null)
        {
            var user = ValueResolver.Resolve(auth.BasicAuth.Username, variables)?.ToString() ?? string.Empty;
            var password = ValueResolver.Resolve(auth.BasicAuth.Password, variables)?.ToString() ?? string.Empty;
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        }

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Token request to {auth.TokenUrl} failed with {(int)response.StatusCode}: {(body.Length > 500 ? body[..500] : body)}");
        }

        using var document = JsonDocument.Parse(body);
        var names = auth.TokenProperty is { Length: > 0 } configured ? [configured] : new[] { "access_token", "token" };
        foreach (var name in names)
        {
            var element = document.RootElement;
            var found = true;
            foreach (var part in name.Split('.'))
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out element))
                {
                    found = false;
                    break;
                }
            }

            if (found && element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } token)
            {
                await log.WriteAsync($"Signed in at {auth.TokenUrl}.");
                return token;
            }
        }

        throw new InvalidOperationException(
            $"The token response from {auth.TokenUrl} has no '{string.Join("' or '", names)}' property. Set http.auth.tokenProperty.");
    }
}

file sealed record StoredToken(int? RefreshDays, string? Token, DateTime? FetchedAt, bool IsFresh, int? AgeMinutes);

file static class TokenStore
{
    public static async Task EnsureSchemaAsync(DbConnection connection, string provider, TrackingTableName table)
    {
        var script = provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase)
            ? $@"
IF NOT EXISTS (
    SELECT 1
    FROM sys.tables t
    INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
    WHERE s.name = '{table.Schema}' AND t.name = '{table.Table}'
)
    EXEC('CREATE TABLE {table.ToSqlIdentifier()} (
        IntegrationName NVARCHAR(200) NOT NULL PRIMARY KEY,
        RefreshDays INT NULL,
        Token NVARCHAR(MAX) NULL,
        FetchedAt DATETIME2 NULL
    )');"
            : $@"
CREATE SCHEMA IF NOT EXISTS ""{table.Schema}"";
CREATE TABLE IF NOT EXISTS {table.ToSqlIdentifier()} (
    integration_name VARCHAR(200) PRIMARY KEY,
    refresh_days INTEGER NULL,
    token TEXT NULL,
    fetched_at TIMESTAMPTZ NULL
);";

        await using var command = connection.CreateCommand();
        command.CommandText = script;
        await command.ExecuteNonQueryAsync();
    }

    // IsFresh and AgeMinutes are decided by the database's clock, the same
    // clock that stamped FetchedAt.
    public static async Task<StoredToken?> ReadAsync(DbConnection connection, string provider, TrackingTableName table, string integrationName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase)
            ? $@"SELECT RefreshDays, Token, FetchedAt,
                        CASE WHEN RefreshDays >= 1 AND FetchedAt > DATEADD(day, -RefreshDays, SYSUTCDATETIME()) THEN 1 ELSE 0 END,
                        DATEDIFF(minute, FetchedAt, SYSUTCDATETIME())
                 FROM {table.ToSqlIdentifier()} WHERE IntegrationName = @name"
            : $@"SELECT refresh_days, token, fetched_at,
                        CASE WHEN refresh_days >= 1 AND fetched_at > NOW() - make_interval(days => refresh_days) THEN 1 ELSE 0 END,
                        CAST(FLOOR(EXTRACT(EPOCH FROM NOW() - fetched_at) / 60) AS INTEGER)
                 FROM {table.ToSqlIdentifier()} WHERE integration_name = @name";
        AddParameter(command, "@name", integrationName);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new StoredToken(
            reader.IsDBNull(0) ? null : Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : Convert.ToDateTime(reader.GetValue(2), CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture) == 1,
            reader.IsDBNull(4) ? null : Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture));
    }

    // Updates the integration's row, or adds it with RefreshDays NULL.
    public static async Task SaveAsync(DbConnection connection, string provider, TrackingTableName table, string integrationName, string token)
    {
        var isSqlServer = provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase);
        var now = isSqlServer ? "SYSUTCDATETIME()" : "NOW()";

        await using var update = connection.CreateCommand();
        update.CommandText = isSqlServer
            ? $"UPDATE {table.ToSqlIdentifier()} SET Token = @token, FetchedAt = {now} WHERE IntegrationName = @name"
            : $"UPDATE {table.ToSqlIdentifier()} SET token = @token, fetched_at = {now} WHERE integration_name = @name";
        AddParameter(update, "@token", token);
        AddParameter(update, "@name", integrationName);
        if (await update.ExecuteNonQueryAsync() > 0)
        {
            return;
        }

        await using var insert = connection.CreateCommand();
        insert.CommandText = isSqlServer
            ? $"INSERT INTO {table.ToSqlIdentifier()} (IntegrationName, RefreshDays, Token, FetchedAt) VALUES (@name, NULL, @token, {now})"
            : $"INSERT INTO {table.ToSqlIdentifier()} (integration_name, refresh_days, token, fetched_at) VALUES (@name, NULL, @token, {now})";
        AddParameter(insert, "@token", token);
        AddParameter(insert, "@name", integrationName);
        await insert.ExecuteNonQueryAsync();
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}

file static class HttpDispatcher
{
    public static async Task<HttpSendResult> SendAsync(HttpClient client, HttpConfig config,
        IReadOnlyDictionary<string, string> headers, string? token, string payloadJson)
    {
        using var request = new HttpRequestMessage(new HttpMethod(config.Method), config.Url)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };

        foreach (var (key, value) in headers)
        {
            if (!request.Headers.TryAddWithoutValidation(key, value))
            {
                request.Content.Headers.TryAddWithoutValidation(key, value);
            }
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return new HttpSendResult(response.IsSuccessStatusCode ? "SENT" : "ERROR", (int)response.StatusCode, body);
    }
}

file sealed record HttpSendResult(string Status, int ResponseCode, string ResponseBody);

file static class TrackingStore
{
    public static async Task EnsureSchemaAsync(DbConnection connection, string provider, TrackingTableName tableName)
    {
        // BatchId and RecordKey came later: added to an older table if missing.
        var script = provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase)
            ? $@"
IF NOT EXISTS (
    SELECT 1
    FROM sys.tables t
    INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
    WHERE s.name = '{tableName.Schema}' AND t.name = '{tableName.Table}'
)
BEGIN
    EXEC('CREATE TABLE {tableName.ToSqlIdentifier()} (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        IntegrationName NVARCHAR(200) NOT NULL,
        AttemptedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Status NVARCHAR(30) NOT NULL,
        ResponseCode INT NULL,
        PayloadJson NVARCHAR(MAX) NOT NULL,
        ResponseBody NVARCHAR(MAX) NULL,
        ErrorMessage NVARCHAR(MAX) NULL,
        BatchId NVARCHAR(100) NULL,
        RecordKey NVARCHAR(400) NULL
    )')
END
IF COL_LENGTH('{tableName.Schema}.{tableName.Table}', 'BatchId') IS NULL
    EXEC('ALTER TABLE {tableName.ToSqlIdentifier()} ADD BatchId NVARCHAR(100) NULL');
IF COL_LENGTH('{tableName.Schema}.{tableName.Table}', 'RecordKey') IS NULL
    EXEC('ALTER TABLE {tableName.ToSqlIdentifier()} ADD RecordKey NVARCHAR(400) NULL');"
            : $@"
CREATE SCHEMA IF NOT EXISTS ""{tableName.Schema}"";
CREATE TABLE IF NOT EXISTS {tableName.ToSqlIdentifier()} (
    id BIGSERIAL PRIMARY KEY,
    integration_name VARCHAR(200) NOT NULL,
    attempted_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    status VARCHAR(30) NOT NULL,
    response_code INTEGER NULL,
    payload_json TEXT NOT NULL,
    response_body TEXT NULL,
    error_message TEXT NULL,
    batch_id VARCHAR(100) NULL,
    record_key VARCHAR(400) NULL
);
ALTER TABLE {tableName.ToSqlIdentifier()} ADD COLUMN IF NOT EXISTS batch_id VARCHAR(100) NULL;
ALTER TABLE {tableName.ToSqlIdentifier()} ADD COLUMN IF NOT EXISTS record_key VARCHAR(400) NULL;";

        await using var command = connection.CreateCommand();
        command.CommandText = script;
        await command.ExecuteNonQueryAsync();
    }

    public static async Task InsertRecordAsync(DbConnection connection, string provider, TrackingTableName table,
        string integrationName, string status, int responseCode, string payloadJson, string? responseBody,
        string? errorMessage, string? batchId, string? recordKey)
    {
        var isSqlServer = provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase);
        var columnNames = isSqlServer
            ? "IntegrationName, Status, ResponseCode, PayloadJson, ResponseBody, ErrorMessage, BatchId, RecordKey"
            : "integration_name, status, response_code, payload_json, response_body, error_message, batch_id, record_key";

        await using var command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO {table.ToSqlIdentifier()} ({columnNames}) VALUES (@integrationName, @status, @responseCode, @payloadJson, @responseBody, @errorMessage, @batchId, @recordKey)";
        AddParameter(command, "@integrationName", integrationName);
        AddParameter(command, "@status", status);
        AddParameter(command, "@responseCode", responseCode);
        AddParameter(command, "@payloadJson", payloadJson);
        AddParameter(command, "@responseBody", responseBody);
        AddParameter(command, "@errorMessage", errorMessage);
        AddParameter(command, "@batchId", batchId);
        AddParameter(command, "@recordKey", recordKey);

        await command.ExecuteNonQueryAsync();
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}

file sealed class TrackingTableName
{
    public required string Schema { get; init; }
    public required string Table { get; init; }
    public required string Provider { get; init; }

    public static TrackingTableName Parse(string input, string provider)
    {
        var defaultSchema = provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase) ? "dbo" : "public";
        var parts = input.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var schema = parts.Length == 2 ? parts[0] : defaultSchema;
        var table = parts.Length == 2 ? parts[1] : parts.Length == 1 ? parts[0] : throw new InvalidOperationException($"Invalid table name: {input}");

        IdentifierGuard.Validate(schema, "schema");
        IdentifierGuard.Validate(table, "table");

        return new TrackingTableName
        {
            Schema = schema,
            Table = table,
            Provider = provider
        };
    }

    public string ToSqlIdentifier()
    {
        return Provider.Equals("sqlserver", StringComparison.OrdinalIgnoreCase)
            ? $"[{Schema}].[{Table}]"
            : $"\"{Schema}\".\"{Table}\"";
    }
}

file static class IdentifierGuard
{
    public static void Validate(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
        {
            throw new InvalidOperationException($"Invalid {label}: only letters, digits, and underscore are allowed.");
        }
    }
}

file static class SimpleJsonSchemaValidator
{
    public static List<string> Validate(JsonElement instance, JsonElement schema)
    {
        var errors = new List<string>();
        ValidateInternal(instance, schema, "$", schema, errors);
        return errors;
    }

    private static void ValidateInternal(JsonElement instance, JsonElement schema, string path, JsonElement rootSchema, List<string> errors)
    {
        if (TryResolveReference(ref schema, rootSchema, errors, path))
        {
            ValidateInternal(instance, schema, path, rootSchema, errors);
            return;
        }

        if (schema.TryGetProperty("anyOf", out var anyOfElement) && anyOfElement.ValueKind == JsonValueKind.Array)
        {
            ValidateAnyOf(instance, anyOfElement, path, rootSchema, errors);
        }

        if (schema.TryGetProperty("enum", out var enumElement) && enumElement.ValueKind == JsonValueKind.Array)
        {
            var matchesEnum = enumElement.EnumerateArray().Any(v => v.ValueKind == instance.ValueKind && v.ToString() == instance.ToString());
            if (!matchesEnum)
            {
                errors.Add($"{path}: value '{instance}' is not one of the allowed enum values.");
            }
        }

        if (schema.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String)
        {
            var expectedType = typeElement.GetString();
            if (!MatchesType(instance, expectedType))
            {
                errors.Add($"{path}: expected type '{expectedType}', got '{instance.ValueKind}'.");
                return;
            }
        }

        if (schema.TryGetProperty("minLength", out var minLengthElement) &&
            minLengthElement.ValueKind == JsonValueKind.Number &&
            instance.ValueKind == JsonValueKind.String)
        {
            var minLength = minLengthElement.GetInt32();
            if ((instance.GetString() ?? string.Empty).Length < minLength)
            {
                errors.Add($"{path}: string length must be >= {minLength}.");
            }
        }

        if (instance.ValueKind == JsonValueKind.Object)
        {
            ValidateObject(instance, schema, path, rootSchema, errors);
        }
        else if (instance.ValueKind == JsonValueKind.Array)
        {
            ValidateArray(instance, schema, path, rootSchema, errors);
        }
    }

    private static void ValidateAnyOf(JsonElement instance, JsonElement anyOfElement, string path, JsonElement rootSchema, List<string> errors)
    {
        foreach (var option in anyOfElement.EnumerateArray())
        {
            var optionErrors = new List<string>();
            ValidateInternal(instance, option, path, rootSchema, optionErrors);
            if (optionErrors.Count == 0)
            {
                return;
            }
        }

        errors.Add($"{path}: value does not satisfy anyOf constraints.");
    }

    private static void ValidateObject(JsonElement instance, JsonElement schema, string path, JsonElement rootSchema, List<string> errors)
    {
        if (schema.TryGetProperty("required", out var requiredElement) && requiredElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var propertyName in requiredElement.EnumerateArray().Select(e => e.GetString()).Where(n => !string.IsNullOrWhiteSpace(n)))
            {
                if (!instance.TryGetProperty(propertyName!, out _))
                {
                    errors.Add($"{path}: missing required property '{propertyName}'.");
                }
            }
        }

        var knownProperties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (schema.TryGetProperty("properties", out var propertiesElement) && propertiesElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in propertiesElement.EnumerateObject())
            {
                knownProperties[prop.Name] = prop.Value;
            }
        }

        JsonElement additionalPropertiesElement = default;
        var hasAdditionalProperties = schema.TryGetProperty("additionalProperties", out additionalPropertiesElement);
        var additionalPropertiesAllowed = !hasAdditionalProperties ||
                                         additionalPropertiesElement.ValueKind != JsonValueKind.False;

        foreach (var property in instance.EnumerateObject())
        {
            if (knownProperties.TryGetValue(property.Name, out var propertySchema))
            {
                ValidateInternal(property.Value, propertySchema, $"{path}.{property.Name}", rootSchema, errors);
                continue;
            }

            if (!additionalPropertiesAllowed)
            {
                errors.Add($"{path}: additional property '{property.Name}' is not allowed.");
                continue;
            }

            if (hasAdditionalProperties && additionalPropertiesElement.ValueKind == JsonValueKind.Object)
            {
                ValidateInternal(property.Value, additionalPropertiesElement, $"{path}.{property.Name}", rootSchema, errors);
            }
        }
    }

    private static void ValidateArray(JsonElement instance, JsonElement schema, string path, JsonElement rootSchema, List<string> errors)
    {
        if (schema.TryGetProperty("minItems", out var minItemsElement) && minItemsElement.ValueKind == JsonValueKind.Number)
        {
            var minItems = minItemsElement.GetInt32();
            if (instance.GetArrayLength() < minItems)
            {
                errors.Add($"{path}: array length must be >= {minItems}.");
            }
        }

        if (!schema.TryGetProperty("items", out var itemsElement))
        {
            return;
        }

        var i = 0;
        foreach (var item in instance.EnumerateArray())
        {
            ValidateInternal(item, itemsElement, $"{path}[{i}]", rootSchema, errors);
            i++;
        }
    }

    private static bool TryResolveReference(ref JsonElement schema, JsonElement rootSchema, List<string> errors, string path)
    {
        if (!schema.TryGetProperty("$ref", out var refElement) || refElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var reference = refElement.GetString();
        if (string.IsNullOrWhiteSpace(reference) || !reference.StartsWith("#/", StringComparison.Ordinal))
        {
            errors.Add($"{path}: unsupported $ref '{reference}'.");
            return false;
        }

        JsonElement current = rootSchema;
        var parts = reference[2..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (!current.TryGetProperty(part, out var next))
            {
                errors.Add($"{path}: unresolved $ref '{reference}'.");
                return false;
            }

            current = next;
        }

        schema = current;
        return true;
    }

    private static bool MatchesType(JsonElement instance, string? expectedType)
    {
        return expectedType switch
        {
            "object" => instance.ValueKind == JsonValueKind.Object,
            "array" => instance.ValueKind == JsonValueKind.Array,
            "string" => instance.ValueKind == JsonValueKind.String,
            "number" => instance.ValueKind == JsonValueKind.Number,
            "integer" => instance.ValueKind == JsonValueKind.Number && instance.TryGetInt64(out _),
            "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "null" => instance.ValueKind == JsonValueKind.Null,
            _ => true
        };
    }
}
