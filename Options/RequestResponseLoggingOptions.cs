namespace LogginWithSeq.Options;

public sealed class RequestResponseLoggingOptions
{
    public const string SectionName = "RequestResponseLogging";

    public bool EnableBodyLogging { get; set; } = true;

    public int MaxBodySizeBytes { get; set; } = 4096;

    public string CorrelationIdHeaderName { get; set; } = "X-Correlation-ID";

    public string[] SensitiveFields { get; set; } =
    [
        "password",
        "token",
        "authorization",
        "refreshToken",
        "accessToken",
        "secret",
        "apiKey"
    ];
}
