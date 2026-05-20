using LogginWithSeq.Middleware;
using LogginWithSeq.Options;
using LogginWithSeq.Services;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, configuration) =>
{
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithMachineName()
        .Enrich.WithProcessId()
        .Enrich.WithThreadId();
});

builder.Services
    .AddOptions<RequestResponseLoggingOptions>()
    .Bind(builder.Configuration.GetSection(RequestResponseLoggingOptions.SectionName))
    .Validate(options => options.MaxBodySizeBytes >= 0, "MaxBodySizeBytes must be zero or greater.")
    .ValidateOnStart();

builder.Services.AddSingleton<IProductRepository, InMemoryProductRepository>();
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

app.UseSerilogRequestLogging(options =>
{
    options.GetLevel = (httpContext, elapsed, exception) =>
    {
        if (exception is not null || httpContext.Response.StatusCode >= 500)
        {
            return LogEventLevel.Error;
        }

        return httpContext.Response.StatusCode >= 400 ? LogEventLevel.Warning : LogEventLevel.Information;
    };

    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("CorrelationId", httpContext.Items["CorrelationId"]);
        diagnosticContext.Set("ClientIp", httpContext.Connection.RemoteIpAddress?.ToString());
    };
});

app.UseMiddleware<RequestResponseLoggingMiddleware>();

app.UseAuthorization();

app.MapControllers();

try
{
    Log.Information("Starting LogginWithSeq API");
    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "LogginWithSeq API terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
