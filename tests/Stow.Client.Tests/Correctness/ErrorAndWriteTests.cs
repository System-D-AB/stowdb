using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client.Tests.Conventions;
using Xunit;

namespace Stow.Client.Tests.Correctness;

/// <summary>Spec 009 R1 (errors as the server sent them) and R2 (writes never resent).</summary>
[Collection(ConventionsCollection.Name)]
public sealed class ErrorAndWriteTests(ConventionsFixture fixture)
{
    public sealed class Order { public Guid Id { get; set; } public string Status { get; set; } = ""; public string? Customer { get; set; } }

    // ---- R1: errors ----

    /// <summary>#1: the probe saw index_required become shape_refused, with the remedy dropped.</summary>
    [Fact]
    public async Task A_refusal_carries_the_servers_code_field_and_remedy()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box(("status", "string"));

        var act = () => client.GetDatabase(ConventionsFixture.Database).Box<Order>(box).Query().Where(o => o.Customer == "x").ToListAsync();

        var error = (await act.Should().ThrowAsync<StowDomainException>()).Which.Error;
        error.Code.Should().Be("index_required");
        error.Field.Should().Be("customer");
        error.Remedy.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_refusal_without_a_body_invents_no_code()
    {
        var stub = new StubServer((_, _) => StubServer.Empty(HttpStatusCode.UnprocessableEntity));
        await using var client = stub.Client();

        var result = await client.GetDatabase("d").Box<Order>("o").GetAsync(StowId.New());

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().BeEmpty("no protocol code was sent, so none is invented");
        result.Error.StatusCode.Should().Be(422);
    }

    /// <summary>#18: a 5xx was a plain exception with only a message.</summary>
    [Fact]
    public async Task A_server_error_is_typed_and_keeps_the_servers_code()
    {
        var stub = new StubServer((_, _) => StubServer.Json(HttpStatusCode.ServiceUnavailable,
            """{"code":"storage_failed","message":"A WAL sync failed; check the disk."}"""));
        await using var client = stub.Client();

        var act = () => client.GetDatabase("d").Box<Order>("o").GetAsync(StowId.New());

        var thrown = await act.Should().ThrowAsync<StowClientException>();
        thrown.Which.GetType().Name.Should().Be("StowServerException");
        thrown.Which.Message.Should().Contain("storage_failed");
    }

    // ---- R2: writes ----

    /// <summary>#8: one POST answered 503 was sent four times.</summary>
    [Fact]
    public async Task A_write_refused_with_503_is_sent_once()
    {
        var stub = new StubServer((_, _) => StubServer.Json(HttpStatusCode.ServiceUnavailable, """{"code":"not_ready","message":"not ready"}"""));
        await using var client = stub.Client();

        try { await client.GetDatabase("d").Box<Order>("o").InsertAsync(new Order { Status = "s" }); } catch (StowClientException) { }

        stub.Requests.Count(r => r.Method == HttpMethod.Post).Should().Be(1, "a client never resends a write (V65 addendum)");
    }

    [Fact]
    public async Task A_read_refused_with_503_is_retried()
    {
        var stub = new StubServer((_, n) => n == 1
            ? StubServer.Json(HttpStatusCode.ServiceUnavailable, """{"code":"not_ready","message":"not ready"}""")
            : StubServer.Json(HttpStatusCode.OK, """{"id":"x"}"""));
        await using var client = stub.Client();

        await client.GetDatabase("d").Box<Order>("o").GetRawAsync(StowId.New());

        stub.Requests.Should().HaveCount(2, "reads may be retried on a transient status");
    }

    /// <summary>#9: through an injected HttpClient (the DI path) a write carried no Idempotency-Key.</summary>
    [Fact]
    public async Task Every_write_carries_an_idempotency_key_on_every_construction_path()
    {
        var stub = new StubServer((_, _) => StubServer.Json(HttpStatusCode.Created, """{"id":"01a16fb6f3da7d5e85cdb46f2a8ac15c","revision":"1","outcome":"created"}"""));
        await using var client = stub.Client();

        await client.GetDatabase("d").Box<Order>("o").InsertAsync(new Order { Status = "s" });

        stub.Requests.Single().Headers.Should().ContainKey("Idempotency-Key");
    }

    [Fact]
    public async Task A_write_whose_connection_broke_has_an_unknown_outcome()
    {
        var stub = new StubServer((_, _) => throw new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely."));
        await using var client = stub.Client();

        var act = () => client.GetDatabase("d").Box<Order>("o").InsertAsync(new Order { Status = "s" });

        var thrown = await act.Should().ThrowAsync<StowClientException>();
        thrown.Which.GetType().Name.Should().Be("StowOutcomeUnknownException");
        thrown.Which.Message.Should().Contain("Idempotency-Key").And.Contain("check by id");
        stub.Requests.Should().HaveCount(1);
    }
}
