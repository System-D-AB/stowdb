using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Client.Http;
using Xunit;

namespace Stow.Client.Tests.Http;

public class TransportTests
{
    private class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public MockHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_handler(request));
        }
    }

    [Fact]
    public async Task Transport_KeysWrites_AndNotReads()
    {
        var captured = new List<HttpRequestMessage>();
        var inner = new MockHttpMessageHandler(req =>
        {
            captured.Add(req);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });

        var options = new StowClientOptions { BaseUrl = "http://localhost:5500" };
        using var transport = new StowHttpTransport(options, new HttpClient(inner));

        await transport.SendAsync<JsonElement>(HttpMethod.Post, "/v2/dbs/d/boxes/b/documents", StowRequestKind.Write, "{}");
        await transport.SendAsync<JsonElement>(HttpMethod.Post, "/v2/dbs/d/boxes/b/_query", StowRequestKind.Read, "{}");

        captured[0].Headers.Contains(StowHttpTransport.IdempotencyHeader).Should().BeTrue();
        captured[1].Headers.Contains(StowHttpTransport.IdempotencyHeader).Should().BeFalse();
    }

    [Fact]
    public async Task Transport_ExtractsETag_OnSuccess()
    {
        var inner = new MockHttpMessageHandler(req =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":\"doc-1\",\"title\":\"Test\"}")
            };
            res.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"42\"");
            return res;
        });

        var options = new StowClientOptions { BaseUrl = "http://localhost:5500" };
        using var httpClient = new HttpClient(inner) { BaseAddress = new Uri(options.BaseUrl) };
        using var transport = new StowHttpTransport(options, httpClient);

        var result = await transport.SendAsync<JsonDocument>(HttpMethod.Get, "/v2/dbs/default/boxes/orders/documents/doc-1", StowRequestKind.Read);

        result.IsSuccess.Should().BeTrue();
        result.Revision.Should().Be(42);
    }
}
