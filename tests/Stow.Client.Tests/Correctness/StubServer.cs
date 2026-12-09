using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Client.Tests.Correctness;

/// <summary>
/// A stand-in for the server when a test needs an exact response the real one will not give on demand: a 503, a 422
/// with no body, a connection broken after sending. Every request is recorded, so a test can count resends and read
/// headers.
/// </summary>
public sealed class StubServer : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;

    public List<(HttpMethod Method, string Path, IReadOnlyDictionary<string, string> Headers)> Requests { get; } = [];

    public StubServer(Func<HttpRequestMessage, int, HttpResponseMessage> respond) => _respond = respond;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Headers)
        {
            headers[name] = string.Join(",", values);
        }

        Requests.Add((request.Method, request.RequestUri!.AbsolutePath, headers));
        return Task.FromResult(_respond(request, Requests.Count));
    }

    public StowClient Client() =>
        new(new StowClientOptions { BaseUrl = "http://stub.test/", AuthToken = "t", BaseRetryDelay = TimeSpan.FromMilliseconds(1), MaxRetryDelay = TimeSpan.FromMilliseconds(2) },
            new HttpClient(this));

    public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Empty(HttpStatusCode status) => new(status);
}
