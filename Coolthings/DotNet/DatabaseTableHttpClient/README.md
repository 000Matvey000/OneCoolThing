# DatabaseTableHttpClient

Config-driven .NET console client that reads SQL Server or PostgreSQL data, builds JSON request bodies, sends them to an API (or writes them to a test file), and records every attempt in a tracking table. Optional stored procedures run before and after, so the database can decide what to send and record what was accepted.

## Run

```bash
./run-client.sh ./config/sqlserver.sample.json
./run-client.sh ./config/postgresql.sample.json --test /tmp/payload.json
```

PowerShell:

```powershell
./run-client.ps1 ./config/sqlserver.sample.json
./run-client.ps1 ./config/postgresql.sample.json --test C:\temp\payload.json
./run-client.ps1 --validate-config ./config/postgresql.sample.json
```

`--test <file>` writes the payload(s) to the file instead of sending them, logs them in the tracking table as `TEST_WRITTEN` and skips `postProcess`.

Exit codes: **0** every request was accepted (or there was nothing to send); **1** the run failed; **2** the run finished but at least one request was not accepted (see the tracking table; `postProcess` has still run).

## Commands

```bash
dotnet run -- --help
dotnet run -- --agent-instructions
dotnet run -- --validate-config ./config/postgresql.sample.json
```

## Publish

`dotnet publish -p:PublishProfile=FolderProfile` writes one self-contained `DatabaseTableHttpClient.exe` (no .NET runtime needed on the server) to `bin\publish\`. That exe is all a server needs: the config schema is built into it. Copy `DatabaseTableHttpClient.pdb` along with it if you want line numbers in error logs. File names there are relative to the project (`DatabaseTableHttpClient\Program.cs:line 140`), whatever machine built it.

## Run order

1. `preProcess` (optional): a stored procedure. Its output parameters become `$preProcess.<name>`.
2. The source rows: `database.sourceQuery` (a single read-only `SELECT`/`WITH`, with `database.parameters`) or `database.table`. No rows: nothing is sent and `postProcess` is skipped.
3. The request bodies, by `payload.mode`:
   - `mapping` (default): one document, `{integrationName, generatedAtUtc, recordCount, records: [{header, details}]}`, built from `mapping` and grouped by `grainChecker.headerKeys`.
   - `column`: **one request per row**. The row's `payload.column` holds the whole JSON body, and `payload.keyColumn` identifies it in the tracking table. Every body is checked as JSON before anything is sent. Use this when the database builds the exact shape the API wants (e.g. SQL Server `FOR JSON PATH`).
4. Each request is sent and its outcome is written to the tracking table, one row per request: status `SENT` (2xx) or `ERROR`, the response code and body, `BatchId` and `RecordKey`. A request that fails does not stop the others.
5. `postProcess` (optional): a stored procedure, run whether or not every request was accepted, so it can read the tracking rows of this batch.

The whole run uses one database connection, so a session lock taken in `preProcess` lasts until `postProcess`.

## Config shape

The full JSON Schema is in [`config/config.schema.json`](config/config.schema.json). It is embedded in the build, and a run validates the config against it first, so rebuild after changing it. Comments (`//`) are allowed.

- `integrationName`: integration identifier.
- `database.provider`: `sqlserver` or `postgresql`.
- `database.connectionString`: DB connection string, or `"$env:NAME"` to read it from an environment variable.
- `database.table` or `database.sourceQuery`: source rows (`sourceQuery` must be a single read-only `SELECT`/`WITH` query).
- `database.parameters`: `{ "@name": value }` for the source query. Values can be references (below).
- `database.commandTimeoutSeconds`: for the source query and the procedures (default 300).
- `preProcess` / `postProcess`: `procedure` (`schema.name`), `parameters` (`{ "@name": value }`), `outputParameters` (`{ "name": "<System.Data.DbType>" }`, e.g. `Guid`, `String`, `Int32`) and, for SQL Server, `successReturnCodes` (the RETURN values that let the run go on; default `[0]`).
- `payload`: `mode` (`mapping` | `column`), `column` and `keyColumn` (column mode).
- `mapping.headerFields` / `mapping.detailFields` and `grainChecker.headerKeys`: mapping mode only.
- `http`: `url`, `method` (default POST), `headers` (values can be `"$env:NAME"`), `timeoutSeconds` (default 100), and optional `auth`:
  - `type`: `bearerToken`. The run POSTs `tokenBody` to `tokenUrl`, then sends `Authorization: Bearer <token>` on every request. It signs in before `preProcess`, so bad credentials stop the run before anything is built.
  - `basicAuth`: `username` and `password` (usually `"$env:..."` references), sent as an `Authorization: Basic` header on the token request only.
  - `tokenBody`: the fields, for credentials or e.g. `grant_type`. `tokenBodyFormat`: `json` (default) or `form`.
  - `tokenProperty`: where the token is in the reply (dotted path allowed, e.g. `data.token`). Default: `access_token`, else `token`.
  - `tokenStore`: `{ "table": "schema.table" }` keeps the token between runs, for APIs that limit how often a token may be issued. Without it a new token is fetched every run. The table has one row per `integrationName`, with `IntegrationName`, `RefreshDays`, `Token` (plain text) and `FetchedAt` (UTC); it is created if missing. A run uses the stored token until it is `RefreshDays` old, judged by the database's clock; then it fetches and stores a new one. `RefreshDays` NULL means a new token every run, and a missing row is added that way, so seed the row with the interval you want. Set `Token` to NULL to force a new token on the next run. Credentials are only needed on the runs that refresh.
  - `tokenStore.refreshOn401AfterHours`: when a request gets a 401, the run gets a new token, stores it and sends that request again, provided the stored token is at least this many hours old (database clock) and the run did not fetch it itself. This happens at most once a run; later requests use the new token, and only the resend is recorded. If the store already holds a newer token (another run refreshed it), that one is used instead of fetching. If the token is younger, or the refresh fails, the 401 is recorded like any other error and the stored token is kept. Not set: a 401 is just an error. Use it for APIs that limit refreshes (e.g. `24` for once a day).
- `tracking.table`: the tracking table (`schema.table` or table only). Created if missing; `BatchId` and `RecordKey` are added to an older one.
- `tracking.batchId`: stored on every tracking row and available as `$run.batchId`. Usually `"$preProcess.<output>"`; a new GUID per run when not set.
- `directories`: optional `log/history/error/sent` folders. Defaults to the caller's working directory.

**References.** A string value starting with `$` is looked up: `$env:NAME` reads an environment variable (secrets never go in the config), `$preProcess.<name>` is a captured output parameter, and `$run.batchId` is the run's batch id. Anything else is used as written.

**Files per run.** `log/run_<stamp>.log` is one line per step and per request; credentials are never written. `history/history_<stamp>.json` holds every payload built, and `sent/sent_<stamp>.json` those accepted. In column mode both files are an array of `{recordKey, payload}`.

## Example: database-built messages with pre/post procedures

```jsonc
{
  "integrationName": "ocean-shipments",
  "database": {
    "provider": "sqlserver",
    "connectionString": "Server=myserver;Database=mydb;Integrated Security=true;TrustServerCertificate=True",
    "sourceQuery": "SELECT ref, body_json FROM dbo.outbox WHERE batch_id = @batch_id",
    "parameters": { "@batch_id": "$preProcess.batch_id" }
  },
  "preProcess":  { "procedure": "dbo.usp_build_batch",  "outputParameters": { "batch_id": "Guid" } },
  "postProcess": { "procedure": "dbo.usp_commit_batch", "parameters": { "@batch_id": "$preProcess.batch_id" } },
  "payload": { "mode": "column", "column": "body_json", "keyColumn": "ref" },
  "http": {
    "url": "https://api.example.com/shipments",
    "auth": {
      "type": "bearerToken",
      "tokenUrl": "https://api.example.com/tokens",
      "basicAuth": { "username": "$env:API_USER", "password": "$env:API_PASSWORD" },
      "tokenBody": { "grant_type": "password" },
      "tokenBodyFormat": "form",
      "tokenProperty": "data.token",
      "tokenStore": { "table": "dbo.api_token", "refreshOn401AfterHours": 24 }
    }
  },
  "tracking": { "table": "dbo.send_log", "batchId": "$preProcess.batch_id" }
}
```

The pre/post procedures are tested on SQL Server. On PostgreSQL they are called with Npgsql's stored procedure support, which is untested here, and there is no RETURN value check.

## Docker test setup

`docker-compose.yml` starts:

- SQL Server (1433)
- PostgreSQL (5432)
- API echo server (8080)

```bash
docker compose up -d
```

Seed PostgreSQL automatically with `docker/postgres-init.sql`.

Seed SQL Server manually after startup:

```bash
docker compose exec -T sqlserver /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P 'Your_strong_password123' -d master -i /docker/sqlserver-init.sql
```
