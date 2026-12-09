using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;

namespace Stow.Client.Tests.Conventions;

/// <summary>
/// Spec 010 R4.5: the wire forms no convention or option changes, each pinned against what the server stores. Before 010
/// the probe showed N1: nulls dropped, enums as numbers, and a DateTime of kind Unspecified written without an offset.
/// </summary>
[Collection(ConventionsCollection.Name)]
public sealed class FixedRuleTests(ConventionsFixture fixture)
{
    public sealed class Everything
    {
        public Guid Id { get; set; }
        public string? Nick { get; set; }
        public Guid Ref { get; set; }
        public DateTime At { get; set; }
        public DateTimeOffset AtOffset { get; set; }
        public DateOnly Born { get; set; }
        public TimeOnly Opens { get; set; }
        public decimal Price { get; set; }
        public double Ratio { get; set; }
        public long Big { get; set; }
        public TimeSpan Took { get; set; }
        public byte[] Blob { get; set; } = [];
    }

    public sealed class Money(decimal amount)
    {
        public decimal Amount { get; } = amount;
    }

    public sealed class Priced { public Guid Id { get; set; } public Money Cost { get; set; } = new(0); }

    private sealed class MoneyConverter : JsonConverter<Money>
    {
        public override Money Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(decimal.Parse(reader.GetString()!.TrimEnd('$'), CultureInfo.InvariantCulture));

        public override void Write(Utf8JsonWriter writer, Money value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Amount.ToString(CultureInfo.InvariantCulture) + "$");
    }

    private sealed class GuidUpper : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Guid.Parse(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
    }

    [Fact]
    public async Task Every_fixed_form_is_what_the_server_stores()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var guid = Guid.CreateVersion7();
        var doc = new Everything
        {
            Nick = null,
            Ref = guid,
            At = new DateTime(2026, 10, 24, 10, 0, 0, DateTimeKind.Utc),
            AtOffset = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.FromHours(2)),
            Born = new DateOnly(1985, 3, 1),
            Opens = new TimeOnly(9, 30, 15),
            Price = 0.1m,
            Ratio = 0.1,
            Big = 9007199254740993,
            Took = TimeSpan.FromMinutes(90),
            Blob = [1, 2, 3],
        };
        (await client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).InsertAsync(doc)).ValueOrThrow();

        var stored = await fixture.Stored(box, doc.Id);
        stored.GetProperty("nick").ValueKind.Should().Be(JsonValueKind.Null, "null is written (V24)");
        stored.GetProperty("ref").GetString().Should().Be(guid.ToString("N"));
        stored.GetProperty("at").GetString().Should().Be("2026-10-24T10:00:00Z");
        stored.GetProperty("atOffset").GetString().Should().Be("2026-10-24T12:00:00+02:00");
        stored.GetProperty("born").GetString().Should().Be("1985-03-01");
        stored.GetProperty("opens").GetString().Should().Be("09:30:15");
        stored.GetProperty("price").GetRawText().Should().Be("0.1");
        stored.GetProperty("ratio").GetRawText().Should().Be("0.1");
        stored.GetProperty("big").GetRawText().Should().Be("9007199254740993");
        stored.GetProperty("took").GetString().Should().Be("01:30:00");
        stored.GetProperty("blob").GetString().Should().Be("AQID");

        var back = (await client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).GetAsync(doc.Id)).ValueOrThrow();
        back.At.Kind.Should().Be(DateTimeKind.Utc);
        back.At.Should().Be(doc.At);
        back.Nick.Should().BeNull();
        back.Big.Should().Be(doc.Big);
    }

    [Fact]
    public async Task A_local_DateTime_is_stored_in_UTC()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var local = new DateTime(2026, 10, 24, 10, 0, 0, DateTimeKind.Local);
        var doc = new Everything { At = local };
        (await client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).InsertAsync(doc)).ValueOrThrow();

        var stored = (await fixture.Stored(box, doc.Id)).GetProperty("at").GetString()!;
        stored.Should().EndWith("Z");
        DateTime.Parse(stored, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).Should().Be(local.ToUniversalTime());
    }

    [Fact]
    public async Task An_unspecified_DateTime_is_refused_before_sending()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var act = () => client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).InsertAsync(new Everything { At = new DateTime(2026, 10, 24, 10, 0, 0) });

        await act.Should().ThrowAsync<StowSerializationException>().WithMessage("*Unspecified*Utc or Local*DateTimeOffset*");
        (await fixture.All(box)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_default_DateTime_is_a_sentinel_stored_as_UTC()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var doc = new Everything();
        (await client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).InsertAsync(doc)).ValueOrThrow();
        (await fixture.Stored(box, doc.Id)).GetProperty("at").GetString().Should().Be("0001-01-01T00:00:00Z");
        (await client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).GetAsync(doc.Id)).ValueOrThrow().At.Should().Be(DateTime.MinValue);
    }

    [Fact]
    public async Task NaN_is_refused_before_sending()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var act = () => client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).InsertAsync(new Everything { Ratio = double.NaN });
        await act.Should().ThrowAsync<StowSerializationException>();
    }

    [Fact]
    public async Task A_stored_instant_without_an_offset_is_not_read_as_one()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var id = Guid.CreateVersion7();
        (await fixture.Raw.PutAsync($"/v2/dbs/{ConventionsFixture.Database}/boxes/{box}/documents/{id:N}",
            ConventionsFixture.Json(new { at = "2026-10-24T10:00:00" }))).EnsureSuccessStatusCode();

        var act = () => client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).GetAsync(id);
        await act.Should().ThrowAsync<StowProtocolException>().WithMessage("*no offset*");
    }

    [Fact]
    public async Task Names_are_read_exactly()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var id = Guid.CreateVersion7();
        (await fixture.Raw.PutAsync($"/v2/dbs/{ConventionsFixture.Database}/boxes/{box}/documents/{id:N}",
            ConventionsFixture.Json(new { Nick = "pascal" }))).EnsureSuccessStatusCode();

        (await client.GetDatabase(ConventionsFixture.Database).Box<Everything>(box).GetAsync(id)).ValueOrThrow().Nick.Should().BeNull("'Nick' is not 'nick'");
    }

    [Fact]
    public async Task An_application_converter_serves_its_own_type()
    {
        await using var client = fixture.Client(o => o.Converters.Add(new MoneyConverter()));
        var box = await fixture.Box();
        var doc = new Priced { Cost = new Money(12.5m) };
        (await client.GetDatabase(ConventionsFixture.Database).Box<Priced>(box).InsertAsync(doc)).ValueOrThrow();

        (await fixture.Stored(box, doc.Id)).GetProperty("cost").GetString().Should().Be("12.5$");
        (await client.GetDatabase(ConventionsFixture.Database).Box<Priced>(box).GetAsync(doc.Id)).ValueOrThrow().Cost.Amount.Should().Be(12.5m);
    }

    [Fact]
    public void A_converter_for_a_fixed_type_is_refused()
    {
        var act = () => fixture.Client(o => o.Converters.Add(new GuidUpper()));
        act.Should().Throw<ArgumentException>().WithMessage("*Guid or DateTime*fixed*");
    }
}
