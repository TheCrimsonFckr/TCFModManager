using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using TCFModManager.Core.Services;

namespace TCFModManager.Core.ServerMap.Hosting;

public enum ListenProblem
{
    None,
    PortInUse,
    Failed,
}

public sealed record ListenResult(ServerMapListener? Listener, ListenProblem Problem, Exception? Error = null);

// Answers a ServerMapHost's routes over https on one port, to every machine that can reach it.
public sealed class ServerMapListener : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ServerMapHost _host;

    private ServerMapListener(WebApplication app, ServerMapHost host, int port)
    {
        _app = app;
        _host = host;
        Port = port;
    }

    public int Port { get; }

    public static async Task<ListenResult> StartAsync(ServerMapHost host, int port, X509Certificate2 certificate,
        CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = ServerMapHost.MaxBodyBytes + 1;
            options.Limits.MaxConcurrentConnections = 100;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            options.ListenAnyIP(port, listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.UseHttps(certificate);
            });
        });

        var app = builder.Build();
        app.Run(context => AnswerAsync(context, host));

        try
        {
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            return new ListenResult(new ServerMapListener(app, host, port), ListenProblem.None);
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            var taken = ex.InnerException is AddressInUseException
                || ex.GetBaseException() is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied };
            return new ListenResult(null, taken ? ListenProblem.PortInUse : ListenProblem.Failed, ex);
        }
        catch (OperationCanceledException)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task AnswerAsync(HttpContext context, ServerMapHost host)
    {
        try
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);

            var headers = context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);

            var response = host.Handle(new HostRequest(
                context.Request.Method,
                context.Request.Path.Value ?? "",
                context.Request.QueryString.Value,
                headers,
                body.ToArray(),
                context.Connection.RemoteIpAddress));

            context.Response.StatusCode = response.StatusCode;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            if (!context.Response.HasStarted && ex is Microsoft.AspNetCore.Http.BadHttpRequestException bad) context.Response.StatusCode = bad.StatusCode;
        }
        catch (Exception ex)
        {
            AppLog.Error("ServerMap", $"couldn't answer {context.Request.Path}", ex);
            if (!context.Response.HasStarted) context.Response.StatusCode = 500;
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await _app.StopAsync(soon.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await _app.DisposeAsync().ConfigureAwait(false);
        _host.Dispose();
    }
}
