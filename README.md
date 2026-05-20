# LogginWithSeq

Complete ASP.NET Core Web API sample using Serilog for structured logging and Seq for local log search, filtering, and diagnostics.

## What Seq Is

Seq is a structured log server from Datalust. It receives events from logging libraries such as Serilog, stores them with searchable properties, and provides a browser UI for filtering by fields such as `CorrelationId`, `RequestPath`, `StatusCode`, and custom application properties.

## Why Use Seq With .NET APIs

Plain text logs are hard to query once an API becomes busy. Seq keeps Serilog properties as structured data, so API failures can be investigated by request path, status code, elapsed time, exception type, correlation ID, product ID, machine name, environment, or any other property added to the log event.

## Project Structure

```text
LogginWithSeq/
├── Controllers/
│   └── ProductsController.cs
├── Middleware/
│   └── RequestResponseLoggingMiddleware.cs
├── Models/
│   └── Product.cs
├── Options/
│   └── RequestResponseLoggingOptions.cs
├── Services/
│   ├── IProductRepository.cs
│   └── InMemoryProductRepository.cs
├── Properties/
│   └── launchSettings.json
├── appsettings.Development.json
├── appsettings.json
├── docker-compose.yml
├── LogginWithSeq.csproj
├── LogginWithSeq.http
├── Program.cs
└── README.md
```

## Create The Project From Scratch

These are the commands used for the project setup:

```powershell
dotnet new webapi --framework net8.0 --use-controllers --no-https
dotnet add package Serilog.AspNetCore
dotnet add package Serilog.Settings.Configuration
dotnet add package Serilog.Sinks.Seq
dotnet add package Serilog.Enrichers.Environment
dotnet add package Serilog.Enrichers.Process
dotnet add package Serilog.Enrichers.Thread
```

## Run Seq

Start Seq locally with Docker Compose:

```powershell
docker compose up -d
```

Seq is exposed on:

```text
Ingestion endpoint: http://localhost:5341
Seq UI:             http://localhost:8081
```

Stop Seq:

```powershell
docker compose down
```

Stop Seq and delete the persisted volume:

```powershell
docker compose down -v
```

## Run The API

```powershell
dotnet restore
dotnet run
```

Swagger is available at the URL printed by `dotnet run`, followed by `/swagger`.

## Test The API And Logs

Use the actual API port printed by `dotnet run`. If the API starts on `http://localhost:5000`, run:

```bash
curl -i http://localhost:5000/api/products
curl -i http://localhost:5000/api/products/1
curl -i "http://localhost:5000/api/products?apiKey=secret-value"
curl -i http://localhost:5000/api/products/error
```

Create a product with sensitive fields included to verify masking:

```bash
curl -i -X POST http://localhost:5000/api/products \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer super-secret-token" \
  -H "X-Correlation-ID: demo-correlation-001" \
  -d "{\"name\":\"Monitor\",\"description\":\"27 inch display\",\"price\":299.99,\"stock\":10,\"password\":\"hidden\",\"accessToken\":\"hidden\"}"
```

Update and delete:

```bash
curl -i -X PUT http://localhost:5000/api/products/1 \
  -H "Content-Type: application/json" \
  -d "{\"name\":\"Mechanical Keyboard Pro\",\"description\":\"Updated keyboard\",\"price\":149.99,\"stock\":20}"

curl -i -X DELETE http://localhost:5000/api/products/1
```

Open `http://localhost:8081` and search for:

```text
CorrelationId = 'demo-correlation-001'
RequestPath = '/api/products'
StatusCode >= 400
@Exception is not null
```

## How Request And Response Logging Works

`RequestResponseLoggingMiddleware` adds or reuses an `X-Correlation-ID` value for each request and writes the same value to the response header.

For every request, it logs structured properties including:

```text
RequestMethod
RequestUrl
RequestPath
RequestHeaders
QueryString
ClientIp
StatusCode
ElapsedMilliseconds
CorrelationId
RequestBody
ResponseBody
```

Request bodies are only read for JSON `POST`, `PUT`, and `PATCH` requests. Response bodies are captured through a limited pass-through stream that forwards bytes to the original response stream while keeping only the configured maximum number of bytes for logging.

The middleware skips static file extensions, multipart form uploads, binary content, image, video, and audio content. It also avoids logging request bodies whose `Content-Length` is larger than the configured maximum. If a streamed body exceeds the limit while being read, the middleware logs that it was truncated and omits the raw partial body because partial JSON cannot be masked reliably.

## Sensitive Data Masking

Sensitive values are configured in `appsettings.json`:

```json
"SensitiveFields": [
  "password",
  "token",
  "authorization",
  "refreshToken",
  "accessToken",
  "secret",
  "apiKey"
]
```

Matching is case-insensitive. The middleware masks matching header names, query string keys, and JSON property names with `***MASKED***`.

## Disable Body Logging In Production

Set this in production configuration or environment-specific settings:

```json
"RequestResponseLogging": {
  "EnableBodyLogging": false
}
```

You can also reduce body size:

```json
"RequestResponseLogging": {
  "MaxBodySizeBytes": 1024
}
```

## Production Logging Best Practices

Use body logging sparingly in production. Prefer disabling it or enabling it only during short diagnostic windows.

Send logs over HTTPS to a secured Seq instance and protect the Seq UI with authentication and network restrictions.

Keep Serilog events structured. Use message templates like `Product {ProductId} was not found` instead of string interpolation.

Never log credentials, tokens, payment data, personal data, or large payloads. Keep the sensitive field list updated for your domain.

Use correlation IDs across API gateways, background jobs, and downstream HTTP clients so one user operation can be traced end to end.

Tune minimum levels. Keep framework logs at `Warning` in production unless investigating a specific issue.

## Troubleshooting

If logs do not appear in Seq, make sure Docker is running and Seq is reachable:

```powershell
docker compose ps
```

Check that `appsettings.json` points Serilog to:

```text
http://localhost:5341
```

If the Seq UI does not load, open:

```text
http://localhost:8081
```

If Docker reports a port conflict, stop the process using port `5341` or `8081`, or change the host port mappings in `docker-compose.yml`.

If request or response bodies are missing, confirm the content type is JSON, body logging is enabled, and the request body is not larger than `MaxBodySizeBytes`.
