using System.Net.Sockets;

namespace Redeliver.Metrics;

/// <summary>
/// Offers the metrics on a port of their own. It is a server apart from the page's, so that neither can answer for the
/// other.
/// </summary>
public static partial class MetricsServer
{
    /// <summary>
    /// Starts it if there is a port for it. The page must be listening already, so that a port they would share fails
    /// here, where the error can name the setting. Returns what stops it.
    /// </summary>
    public static async Task<IAsyncDisposable?> StartAsync(WebApplication page)
    {
        var port = page.Services.GetRequiredService<MetricsSettings>().Port;
        return port is null ? null : await StartAsync(port.Value, page);
    }

    private static async Task<WebApplication> StartAsync(int port, WebApplication page)
    {
        var reader = page.Services.GetRequiredService<MetricsReader>();
        // Empty, because it must not read the page's settings, such as its address.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.ListenAnyIP(port));
        builder.Services.AddRoutingCore();
        var server = builder.Build();
        server.MapGet("/metrics", context => AnswerAsync(context, reader, page.Logger));
        try
        {
            await server.StartAsync();
        }
        catch (Exception problem) when (problem is IOException or SocketException)
        {
            await server.DisposeAsync();
            throw new InvalidSettingException(
                $"{MetricsSettings.PortSetting} is a port that Redeliver can't use. It must not be the page's own, or one "
                + $"that another program uses. {problem.Message}");
        }

        LogListening(page.Logger, port);
        return server;
    }

    private static async Task AnswerAsync(HttpContext context, MetricsReader reader, ILogger logger)
    {
        try
        {
            var text = await reader.ReadAsync(context.RequestAborted);
            context.Response.ContentType = PrometheusText.ContentType;
            await context.Response.WriteAsync(text, context.RequestAborted);
        }
        catch (Exception problem) when (!context.RequestAborted.IsCancellationRequested)
        {
            // This server has no log of its own, so nothing else would say why.
            LogProblem(logger, problem);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        }
    }

    [LoggerMessage(LogLevel.Information, "Offering metrics on port {Port}")]
    private static partial void LogListening(ILogger logger, int port);

    [LoggerMessage(LogLevel.Error, "Redeliver couldn't read its metrics")]
    private static partial void LogProblem(ILogger logger, Exception problem);
}
