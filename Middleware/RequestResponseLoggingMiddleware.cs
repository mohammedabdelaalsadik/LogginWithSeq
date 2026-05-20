using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using LogginWithSeq.Options;
using Microsoft.Extensions.Options;
using Serilog.Context;

namespace LogginWithSeq.Middleware;

public sealed class RequestResponseLoggingMiddleware
{
    private static readonly HashSet<string> JsonContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/json",
        "application/problem+json",
        "application/vnd.api+json"
    };

    private static readonly string[] StaticFileExtensions =
    [
        ".css", ".js", ".map", ".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico",
        ".woff", ".woff2", ".ttf", ".eot", ".pdf", ".zip", ".rar", ".7z"
    ];

    private readonly RequestDelegate _next;
    private readonly ILogger<RequestResponseLoggingMiddleware> _logger;
    private readonly RequestResponseLoggingOptions _options;

    public RequestResponseLoggingMiddleware(
        RequestDelegate next,
        ILogger<RequestResponseLoggingMiddleware> logger,
        IOptions<RequestResponseLoggingOptions> options)
    {
        _next = next;
        _logger = logger;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var cancellationToken = context.RequestAborted;
        var correlationId = GetOrCreateCorrelationId(context);
        context.Response.Headers[_options.CorrelationIdHeaderName] = correlationId;

        using (LogContext.PushProperty("CorrelationId", correlationId))
        {
            var stopwatch = Stopwatch.StartNew();
            var requestBody = await ReadRequestBodyAsync(context.Request, cancellationToken);
            var originalResponseBody = context.Response.Body;
            await using var responseCapture = new LimitedResponseBodyCaptureStream(
                originalResponseBody,
                Math.Max(0, _options.MaxBodySizeBytes));

            if (ShouldCaptureResponse(context.Request))
            {
                context.Response.Body = responseCapture;
            }

            try
            {
                await _next(context);
                stopwatch.Stop();

                var responseBody = await ReadResponseBodyAsync(context.Response, responseCapture, cancellationToken);

                LogRequestResponse(context, correlationId, stopwatch.ElapsedMilliseconds, requestBody, responseBody, null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                stopwatch.Stop();
                LogRequestResponse(context, correlationId, stopwatch.ElapsedMilliseconds, requestBody, null, exception);

                if (!context.Response.HasStarted)
                {
                    context.Response.Body = originalResponseBody;
                    context.Response.Clear();
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    context.Response.ContentType = "application/problem+json";

                    var problem = new
                    {
                        title = "An unexpected error occurred.",
                        status = StatusCodes.Status500InternalServerError,
                        correlationId
                    };

                    await context.Response.WriteAsJsonAsync(problem, cancellationToken);
                }

                return;
            }
            finally
            {
                context.Response.Body = originalResponseBody;
            }
        }
    }

    private string GetOrCreateCorrelationId(HttpContext context)
    {
        var headerName = _options.CorrelationIdHeaderName;
        var correlationId = context.Request.Headers.TryGetValue(headerName, out var existing)
            ? existing.FirstOrDefault()
            : null;

        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = Guid.NewGuid().ToString("N");
            context.Request.Headers[headerName] = correlationId;
        }

        context.Items["CorrelationId"] = correlationId;
        return correlationId;
    }

    private async Task<object?> ReadRequestBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!_options.EnableBodyLogging || !ShouldCaptureRequest(request))
        {
            return null;
        }

        request.EnableBuffering();

        var body = await ReadLimitedTextAsync(request.Body, _options.MaxBodySizeBytes, cancellationToken);
        request.Body.Position = 0;

        return MaskJsonIfPossible(body.Text, body.Truncated);
    }

    private async Task<object?> ReadResponseBodyAsync(
        HttpResponse response,
        LimitedResponseBodyCaptureStream responseCapture,
        CancellationToken cancellationToken)
    {
        if (!_options.EnableBodyLogging || !IsJsonContentType(response.ContentType) || responseCapture.BytesCaptured == 0)
        {
            return null;
        }

        await responseCapture.FlushAsync(cancellationToken);
        var body = responseCapture.GetCapturedText(Encoding.UTF8);

        return MaskJsonIfPossible(body, responseCapture.Truncated);
    }

    private void LogRequestResponse(
        HttpContext context,
        string correlationId,
        long elapsedMilliseconds,
        object? requestBody,
        object? responseBody,
        Exception? exception)
    {
        var request = context.Request;
        var response = context.Response;

        var logProperties = new
        {
            CorrelationId = correlationId,
            RequestMethod = request.Method,
            RequestUrl = BuildRequestUrl(request),
            RequestPath = request.Path.Value,
            RequestHeaders = MaskDictionary(request.Headers.ToDictionary(
                header => header.Key,
                header => string.Join(",", header.Value.ToArray()))),
            QueryString = MaskDictionary(request.Query.ToDictionary(
                query => query.Key,
                query => string.Join(",", query.Value.ToArray()))),
            ClientIp = context.Connection.RemoteIpAddress?.ToString(),
            StatusCode = response.StatusCode,
            ElapsedMilliseconds = elapsedMilliseconds,
            RequestBody = requestBody,
            ResponseBody = responseBody
        };

        if (exception is not null)
        {
            _logger.LogError(exception, "HTTP request failed {@HttpContext}", logProperties);
            return;
        }

        var level = response.StatusCode >= 500
            ? LogLevel.Error
            : response.StatusCode >= 400
                ? LogLevel.Warning
                : LogLevel.Information;

        _logger.Log(level, "HTTP request completed {@HttpContext}", logProperties);
    }

    private bool ShouldCaptureRequest(HttpRequest request)
    {
        if (IsSkippedPath(request.Path) || IsBinaryOrMultipart(request.ContentType))
        {
            return false;
        }

        if (!HttpMethods.IsPost(request.Method) &&
            !HttpMethods.IsPut(request.Method) &&
            !HttpMethods.IsPatch(request.Method))
        {
            return false;
        }

        if (!IsJsonContentType(request.ContentType))
        {
            return false;
        }

        return request.ContentLength is null || request.ContentLength <= _options.MaxBodySizeBytes;
    }

    private static bool ShouldCaptureResponse(HttpRequest request)
    {
        return !IsSkippedPath(request.Path) && !IsBinaryOrMultipart(request.ContentType);
    }

    private static bool IsSkippedPath(PathString path)
    {
        var value = path.Value ?? string.Empty;
        return StaticFileExtensions.Any(extension => value.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsBinaryOrMultipart(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        return contentType.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase) ||
               contentType.Contains("application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
               contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
               contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
               contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';', StringSplitOptions.TrimEntries)[0];
        return JsonContentTypes.Contains(mediaType) || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private string BuildRequestUrl(HttpRequest request)
    {
        var query = MaskDictionary(request.Query.ToDictionary(
            item => item.Key,
            item => string.Join(",", item.Value.ToArray())));

        var queryString = query.Count == 0
            ? string.Empty
            : "?" + string.Join("&", query.Select(item => $"{WebUtility.UrlEncode(item.Key)}={WebUtility.UrlEncode(item.Value)}"));

        return $"{request.Scheme}://{request.Host}{request.PathBase}{request.Path}{queryString}";
    }

    private IReadOnlyDictionary<string, string> MaskDictionary(IDictionary<string, string> values)
    {
        return values.ToDictionary(
            item => item.Key,
            item => IsSensitive(item.Key) ? "***MASKED***" : item.Value,
            StringComparer.OrdinalIgnoreCase);
    }

    private object? MaskJsonIfPossible(string body, bool truncated)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        if (truncated)
        {
            return new { truncated = true, body = "[Body omitted because it exceeded the configured logging limit.]" };
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return MaskJsonElement(document.RootElement);
        }
        catch (JsonException)
        {
            return body;
        }
    }

    private object? MaskJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(
                property => property.Name,
                property => IsSensitive(property.Name) ? "***MASKED***" : MaskJsonElement(property.Value)),
            JsonValueKind.Array => element.EnumerateArray().Select(MaskJsonElement).ToArray(),
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.TryGetInt64(out var longValue) ? longValue : element.GetDecimal(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => element.GetRawText()
        };
    }

    private bool IsSensitive(string name)
    {
        return _options.SensitiveFields.Any(field =>
            string.Equals(field, name, StringComparison.OrdinalIgnoreCase) ||
            name.Contains(field, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<(string Text, bool Truncated)> ReadLimitedTextAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Max(0, maxBytes) + 1];
        var totalRead = 0;

        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), cancellationToken);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        var truncated = totalRead > maxBytes;
        var bytesToDecode = truncated ? maxBytes : totalRead;
        return (Encoding.UTF8.GetString(buffer, 0, bytesToDecode), truncated);
    }

    private sealed class LimitedResponseBodyCaptureStream : Stream
    {
        private readonly Stream _inner;
        private readonly MemoryStream _capture = new();
        private readonly int _maxBytes;

        public LimitedResponseBodyCaptureStream(Stream inner, int maxBytes)
        {
            _inner = inner;
            _maxBytes = maxBytes;
        }

        public int BytesCaptured => (int)_capture.Length;

        public bool Truncated { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => _inner.CanWrite;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => _inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            Capture(buffer.AsSpan(offset, count));
            _inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            Capture(buffer.Span);
            await _inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Capture(buffer.AsSpan(offset, count));
            return _inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public string GetCapturedText(Encoding encoding)
        {
            return encoding.GetString(_capture.ToArray());
        }

        private void Capture(ReadOnlySpan<byte> buffer)
        {
            if (_capture.Length >= _maxBytes)
            {
                Truncated = Truncated || buffer.Length > 0;
                return;
            }

            var remaining = _maxBytes - (int)_capture.Length;
            var bytesToCapture = Math.Min(remaining, buffer.Length);
            _capture.Write(buffer[..bytesToCapture]);

            if (bytesToCapture < buffer.Length)
            {
                Truncated = true;
            }
        }
    }
}
