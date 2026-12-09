using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using Stow.Layout.Writes;
using FluentAssertions;
using Xunit;
using Stow.Layout;

namespace Stow.Storage.Kernel.Tests;

public sealed class WritePathTests
{
    [Fact]
    public async Task A_save_returns_revision_1_and_one_batch()
    {
        await using var box = Open();
        var before = box.Database.AppliedBatches;
        var saved = await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), CancellationToken.None);
        saved.Id.Should().Be("a");
        saved.Rev.Should().Be("1");
        saved.Created.Should().BeTrue();
        saved.Seq.Should().BeGreaterThan(0);
        box.Database.AppliedBatches.Should().Be(before + 1);
        box.Database.LastWriteSynced.Should().BeFalse("writes are not synced unless DurabilityMode says Strict (229 R4)");
        box.Writer.SyncWrites = true;
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("b", """{"site":2}"""), CancellationToken.None);
        box.Database.LastWriteSynced.Should().BeTrue();
        await Clean(box);
    }

    [Fact]
    public async Task MustNotExist_throws_DocumentExists_and_IfMatch_throws_ConcurrencyException_with_the_wire_messages()
    {
        await using var box = Open();
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}""", MustNotExist: true), CancellationToken.None);
        var exists = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":2}""", MustNotExist: true), CancellationToken.None);
        // Spec 011 R7.1: an existing id is not a revision conflict.
        (await exists.Should().ThrowAsync<DocumentExistsException>())
            .WithMessage("Document 'a' already exists in 'articles'.");
        ConcurrencyException.WireCode.Should().Be("conflict");

        var mismatch = () => box.Writer.SaveAsync(
            "articles",
            new SaveDocumentRequest("a", """{"site":2}""", IfMatchRev: "9"),
            CancellationToken.None);
        (await mismatch.Should().ThrowAsync<ConcurrencyException>())
            .WithMessage("Document revision mismatch. Expected '9', found '1'.");

        var missing = () => box.Writer.SaveAsync(
            "articles",
            new SaveDocumentRequest("missing", """{"site":2}""", IfMatchRev: "1"),
            CancellationToken.None);
        (await missing.Should().ThrowAsync<ConcurrencyException>())
            .WithMessage("Document 'missing' does not exist; cannot match If-Match revision '1'.");
        await Clean(box);
    }

    [Fact]
    public async Task A_changed_covered_payload_is_rewritten_under_the_same_key()
    {
        await using var box = Open(covered: true);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1,"title":"old"}"""), CancellationToken.None);
        var before = await IndexRows(box);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1,"title":"new"}""", IfMatchRev: "1"), CancellationToken.None);
        var after = await IndexRows(box);
        after.Select(row => Convert.ToHexString(row.Key)).Should().Equal(before.Select(row => Convert.ToHexString(row.Key)));
        after.Single().Value.Should().NotEqual(before.Single().Value);
        await Clean(box);
    }

    [Fact]
    public async Task A_no_op_save_writes_nothing_and_keeps_the_revision()
    {
        await using var box = Open();
        var saved = await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), CancellationToken.None);
        var batches = box.Database.AppliedBatches;
        var again = await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), CancellationToken.None);
        again.Rev.Should().Be(saved.Rev);
        again.Seq.Should().Be(saved.Seq);
        again.Created.Should().BeFalse();
        box.Database.AppliedBatches.Should().Be(batches);
        await Clean(box);
    }

    [Fact]
    public async Task Delete_honours_IfMatch_and_removes_the_large_body()
    {
        await using var box = Open();
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", Large("a")), CancellationToken.None);
        var wrong = () => box.Writer.DeleteAsync("articles", "a", "9", CancellationToken.None);
        (await wrong.Should().ThrowAsync<ConcurrencyException>()).WithMessage("*mismatch*");
        var batches = box.Database.AppliedBatches;
        (await box.Writer.DeleteAsync("articles", "a", "1", CancellationToken.None)).Should().BeTrue();
        box.Database.AppliedBatches.Should().Be(batches + 1);
        (await box.Writer.DeleteAsync("articles", "a", null, CancellationToken.None)).Should().BeFalse();
        (await LargeBody(box, "a")).Should().BeNull();
        await Clean(box);
    }

    [Theory]
    [InlineData("none-inline")]
    [InlineData("none-overflow")]
    [InlineData("inline-inline")]
    [InlineData("inline-overflow")]
    [InlineData("overflow-inline")]
    [InlineData("overflow-overflow")]
    [InlineData("deleted")]
    public async Task Overflow_transitions_are_explicit(string transition)
    {
        await using var box = Open();
        if (transition is "inline-inline" or "inline-overflow" or "deleted")
        {
            await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", Small("a")), CancellationToken.None);
        }
        else if (transition is "overflow-inline" or "overflow-overflow")
        {
            await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", Large("a")), CancellationToken.None);
        }

        var batches = box.Database.AppliedBatches;
        if (transition == "deleted")
        {
            (await box.Writer.DeleteAsync("articles", "a", null, CancellationToken.None)).Should().BeTrue();
            (await Document(box, "a")).Should().BeNull();
            (await LargeBody(box, "a")).Should().BeNull();
        }
        else
        {
            var body = transition is "none-overflow" or "inline-overflow" or "overflow-overflow" ? Large("b") : Small("b");
            await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", body), CancellationToken.None);
            var stored = await Document(box, "a");
            stored.Should().NotBeNull();
            DocumentCodec.Inspect(stored!).Overflow.Should().Be(body.Length > DocumentCodec.InlineBodyMaxBytes);
            var large = await LargeBody(box, "a");
            if (body.Length > DocumentCodec.InlineBodyMaxBytes)
            {
                large.Should().NotBeNull();
            }
            else
            {
                large.Should().BeNull();
            }
        }

        box.Database.AppliedBatches.Should().Be(batches + 1);
        await Clean(box);
    }

    [Fact]
    public async Task The_commit_sequence_is_reseeded_from_meta()
    {
        var path = KernelHost.NewPath();
        var catalog = Catalog();
        long first;
        await using (var host = KernelHost.Open(path, deleteOnDispose: false))
        {
            var writer = new DocumentWriter(host.Database, host.Bind(catalog));
            first = (await writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), CancellationToken.None)).Seq;
        }

        await using var reopened = KernelHost.Open(path);
        var again = new DocumentWriter(reopened.Database, reopened.Bind(catalog));
        var second = await again.SaveAsync("articles", new SaveDocumentRequest("b", """{"site":2}"""), CancellationToken.None);
        second.Seq.Should().Be(
            first + SequenceBlock.BlockSize,
            "the reopen starts above the reserved block; the unused rest is skipped, never reissued");
    }

    [Fact]
    public async Task Concurrent_writers_never_share_a_sequence_across_blocks_and_a_reopen()
    {
        var path = KernelHost.NewPath();
        var catalog = Catalog();
        var seen = new System.Collections.Concurrent.ConcurrentBag<long>();
        var perWriter = (int)SequenceBlock.BlockSize / 4;
        for (var round = 0; round < 2; round++)
        {
            await using var host = KernelHost.Open(path, deleteOnDispose: false);
            var writer = new DocumentWriter(host.Database, host.Bind(catalog));
            var threads = Enumerable.Range(0, 16).Select(t => Task.Factory.StartNew(
                async () =>
                {
                    for (var i = 0; i < perWriter; i++)
                    {
                        var saved = await writer.SaveAsync(
                            "articles",
                            new SaveDocumentRequest($"r{round}-w{t}-{i}", """{"site":1}"""),
                            CancellationToken.None);
                        seen.Add(saved.Seq);
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap()).ToArray();
            await Task.WhenAll(threads);
        }

        seen.Should().HaveCount(2 * 16 * perWriter).And.OnlyHaveUniqueItems();
        KernelHost.Delete(path);
    }

    [Fact]
    public async Task The_writer_bound_rejects_with_503_and_an_accepted_caller_finishes_once()
    {
        await using var box = Open(writerBound: 1);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        box.Writer.BeforeWrite = _ =>
        {
            entered.TrySetResult();
            return release.Task;
        };
        var first = box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), CancellationToken.None);
        await entered.Task;
        var rejected = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("b", """{"site":2}"""), CancellationToken.None);
        (await rejected.Should().ThrowAsync<StorageCapacityException>())
            .WithMessage(StorageCapacityException.StandardMessage);
        StorageCapacityException.WireCode.Should().Be("write_queue_full");
        release.TrySetResult();
        (await first).Rev.Should().Be("1");
        box.Database.AppliedBatches.Should().Be(1);
        await Clean(box);
    }

    [Fact]
    public async Task Cancellation_is_honoured_before_the_lock_and_before_the_write_and_not_after()
    {
        await using var box = Open();
        var cancelled = new CancellationTokenSource();
        box.Writer.BeforeLocks = _ =>
        {
            cancelled.Cancel();
            return Task.CompletedTask;
        };
        var beforeLock = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), cancelled.Token);
        await beforeLock.Should().ThrowAsync<OperationCanceledException>();
        box.Database.AppliedBatches.Should().Be(0);

        box.Writer.BeforeLocks = null;
        var during = new CancellationTokenSource();
        box.Writer.BeforeWrite = _ =>
        {
            during.Cancel();
            return Task.CompletedTask;
        };
        var beforeWrite = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), during.Token);
        await beforeWrite.Should().ThrowAsync<OperationCanceledException>();
        box.Database.AppliedBatches.Should().Be(0);

        var inflight = new CancellationTokenSource();
        box.Writer.BeforeWrite = null;
        box.Writer.OnWriteStarted = _ => inflight.Cancel();
        var saved = await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), inflight.Token);
        saved.Rev.Should().Be("1");
        (await Document(box, "a")).Should().NotBeNull();
        await Clean(box);
    }

    [Fact]
    public async Task Without_the_document_lock_two_writers_leave_an_orphan()
    {
        await using var box = Open(tag: true);
        box.Writer.LockDocuments = false;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staged = 0;
        // Both writers are held after their last read and their staging, so neither sees the other's commit.
        box.Writer.BeforeWrite = _ =>
        {
            if (System.Threading.Interlocked.Increment(ref staged) == 2)
            {
                gate.TrySetResult();
            }

            return gate.Task;
        };
        await Task.WhenAll(
            box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1,"tag":"left"}"""), CancellationToken.None),
            box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1,"tag":"right"}"""), CancellationToken.None));
        var report = await Audit(box);
        report.Clean.Should().BeFalse();
        report.Failures.Should().Contain(failure => failure.Contains("orphan", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_the_document_lock_two_writers_leave_no_orphan()
    {
        await using var box = Open(tag: true);
        await Task.WhenAll(
            box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1,"tag":"left"}"""), CancellationToken.None),
            box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1,"tag":"right"}"""), CancellationToken.None));
        await Clean(box);
    }

    [Fact]
    public async Task A_unique_violation_refuses_the_whole_save()
    {
        await using var box = Open(unique: true);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"code":"same"}"""), CancellationToken.None);
        var act = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("b", """{"code":"same"}"""), CancellationToken.None);
        // Spec 011 R7.3: the index and its fields are named; the document holding the value is not.
        (await act.Should().ThrowAsync<UniqueConstraintViolationException>())
            .WithMessage("Unique index 'by_code' already holds this value of 'code' for another document.");
        UniqueConstraintViolationException.WireCode.Should().Be("duplicate_value");
        (await Document(box, "b")).Should().BeNull();
        await Clean(box);
    }

    [Fact]
    public async Task Two_saves_claiming_each_others_unique_values_complete()
    {
        await using var box = Open(unique: true);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"code":"alpha"}"""), CancellationToken.None);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("b", """{"code":"beta"}"""), CancellationToken.None);
        var first = box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"code":"beta"}"""), CancellationToken.None);
        var second = box.Writer.SaveAsync("articles", new SaveDocumentRequest("b", """{"code":"alpha"}"""), CancellationToken.None);
        var done = Task.WhenAll(first, second);
        var winner = await Task.WhenAny(done, Task.Delay(TimeSpan.FromSeconds(5)));
        winner.Should().Be(done, "locks are sorted, so opposite claim order cannot deadlock");
        try
        {
            await done;
        }
        catch (Exception exception) when (exception is UniqueConstraintViolationException
            || (exception is AggregateException aggregate && aggregate.InnerExceptions.All(error => error is UniqueConstraintViolationException)))
        {
        }

        await Clean(box);
    }

    [Fact]
    public async Task A_unique_key_does_not_carry_the_document_id()
    {
        await using var box = Open(unique: true);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"code":"one"}"""), CancellationToken.None);
        var rows = await IndexRows(box);
        var index = box.Catalog.Snapshot().IndexesOf("articles").Single();
        var id = new TypedValue.StringValue("a");
        var withId = LayoutKeys.IndexKey(index.IndexId, index.Key, box.Definition.IdSpec, [new TypedValue.StringValue("one")], id);
        rows.Single().Key.Should().NotEqual(withId);
        var read = LayoutKeys.ReadUniqueIndexKey(rows.Single().Key, index.Key, box.Definition.IdSpec, rows.Single().Value);
        read.Id.Should().Be(id);
        await Clean(box);
    }

    [Fact]
    public async Task Writes_maintain_a_building_index_and_backfill_can_take_the_document_lock()
    {
        await using var box = Open(building: true);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), CancellationToken.None);
        (await IndexRows(box)).Should().NotBeEmpty();

        await using var held = await box.Writer.AcquireDocumentAsync("articles", "a", CancellationToken.None);
        var save = box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":2}"""), CancellationToken.None);
        var finished = await Task.WhenAny(save, Task.Delay(300));
        finished.Should().NotBe(save);
        await held.DisposeAsync();
        (await save).Rev.Should().Be("2");
        await Clean(box);
    }

    [Fact]
    public async Task Skipping_one_delete_makes_the_audit_red()
    {
        await using var box = Open();
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":1}"""), CancellationToken.None);
        box.Writer.SkipEntryDeletes = 1;
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"site":2}"""), CancellationToken.None);
        var report = await Audit(box);
        report.Clean.Should().BeFalse();
        report.Failures.Should().Contain(failure => failure.Contains("orphan", StringComparison.Ordinal));
        IndexAudit.Scope.Should().Contain("extractor");
    }

    [Fact]
    public async Task A_predicate_on_the_first_field_finds_empty_missing_and_present_arrays()
    {
        await using var box = Open(array: true);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("empty", """{"site":1,"categories":[]}"""), CancellationToken.None);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("missing", """{"site":1}"""), CancellationToken.None);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("elements", """{"site":1,"categories":[7,8]}"""), CancellationToken.None);
        var index = box.Catalog.Snapshot().RequireIndex("by_site");
        var ids = new List<TypedValue>();
        var range = LayoutKeys.IndexPrefix(index.IndexId, [index.Key[0]], [new TypedValue.IntValue(1)]);
        await foreach (var row in box.Database.Store(box.Definition.BoxId).ScanAsync(range, true, CancellationToken.None))
        {
            ids.Add(LayoutKeys.ReadIndexKey(row.Key, index.Key, box.Definition.IdSpec).Id);
        }

        ids.Select(id => ((TypedValue.StringValue)id).Value).Distinct().Should().BeEquivalentTo("empty", "missing", "elements");
        await Clean(box);
    }

    [Theory]
    [InlineData("""{"x":1}""", "code")]
    [InlineData("""{"code":null}""", "code")]
    public async Task A_unique_index_refuses_a_missing_or_null_value(string body, string field)
    {
        await using var box = Open(unique: true);
        var before = box.Database.AppliedBatches;
        var act = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", body), CancellationToken.None);
        var refused = (await act.Should().ThrowAsync<UniqueValueRequiredException>()).Which;
        refused.IndexName.Should().Be("by_code");
        refused.FieldPath.Should().Be(field);
        box.Database.AppliedBatches.Should().Be(before, "a refused save writes nothing");
        (await Document(box, "a")).Should().BeNull();
        await Clean(box);
    }

    [Fact]
    public async Task A_unique_value_cannot_be_freed_by_setting_it_to_null()
    {
        await using var box = Open(unique: true);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"code":"one"}"""), CancellationToken.None);
        var act = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", """{"code":null}"""), CancellationToken.None);
        await act.Should().ThrowAsync<UniqueValueRequiredException>();
        (await IndexRows(box)).Should().ContainSingle("the stored document and its key are unchanged");
        await Clean(box);
    }

    [Theory]
    [InlineData("""{"site":1}""", "code")]
    [InlineData("""{"site":null,"code":"x"}""", "site")]
    [InlineData("""{"site":1,"code":null}""", "code")]
    public async Task A_compound_unique_index_refuses_any_missing_or_null_member(string body, string field)
    {
        await using var box = OpenUnique(
            new FieldSpec(FieldType.Int, Path: "site"),
            new FieldSpec(FieldType.String, Path: "code"));
        var act = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", body), CancellationToken.None);
        (await act.Should().ThrowAsync<UniqueValueRequiredException>()).Which.FieldPath.Should().Be(field);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("b", """{"site":1,"code":"x"}"""), CancellationToken.None);
        await Clean(box);
    }

    [Theory]
    [InlineData("""{"codes":[]}""")]
    [InlineData("""{"other":1}""")]
    public async Task A_unique_array_index_refuses_an_array_with_no_value(string body)
    {
        await using var box = OpenUnique(new FieldSpec(FieldType.String, Path: "codes", IsArray: true));
        var act = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", body), CancellationToken.None);
        (await act.Should().ThrowAsync<UniqueValueRequiredException>()).Which.FieldPath.Should().Be("codes");
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("b", """{"codes":["a","b"]}"""), CancellationToken.None);
        await Clean(box);
    }

    [Theory]
    [InlineData("""{"codes":null}""")]
    [InlineData("""{"codes":["a",null]}""")]
    public async Task A_null_array_or_element_is_refused_before_anything_is_written(string body)
    {
        // V54: refused by the extractor, before any lock, read or write.
        await using var box = OpenUnique(new FieldSpec(FieldType.String, Path: "codes", IsArray: true));
        var before = box.Database.AppliedBatches;
        var act = () => box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", body), CancellationToken.None);
        (await act.Should().ThrowAsync<ArrayNullException>()).Which.FieldPath.Should().Be("codes");
        box.Database.AppliedBatches.Should().Be(before);
        await Clean(box);
    }

    [Fact]
    public async Task Two_spellings_of_one_guid_take_one_document_lock()
    {
        var id = Guid.CreateVersion7();
        await Two_spellings_serialise(
            new FieldSpec(FieldType.Guid, Path: "id"),
            id.ToString("N"),
            id.ToString("D").ToUpperInvariant());
    }

    [Fact]
    public async Task Two_spellings_of_one_long_take_one_document_lock()
    {
        await Two_spellings_serialise(new FieldSpec(FieldType.Long, Path: "id"), "7", "007");
    }

    private static async Task Two_spellings_serialise(FieldSpec idSpec, string first, string second)
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", idSpec);
        catalog.DeclareIndex("by_tag", "articles", [new FieldSpec(FieldType.String, Path: "tag")]);
        await using var box = Box.Open(catalog);
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest(first, """{"tag":"start"}"""), CancellationToken.None);

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var once = 1;
        box.Writer.BeforeWrite = async _ =>
        {
            if (Interlocked.Exchange(ref once, 0) == 1)
            {
                paused.SetResult();
                await release.Task;
            }
        };

        var held = Task.Run(() => box.Writer.SaveAsync("articles", new SaveDocumentRequest(first, """{"tag":"one"}"""), CancellationToken.None));
        await paused.Task;
        var other = Task.Run(() => box.Writer.SaveAsync("articles", new SaveDocumentRequest(second, """{"tag":"two"}"""), CancellationToken.None));
        (await Task.WhenAny(other, Task.Delay(500))).Should().NotBe(other, "the second spelling waits for the first spelling's lock");

        release.SetResult();
        var revisions = new[] { (await held).Rev, (await other).Rev };
        revisions.Should().BeEquivalentTo(["2", "3"]);
        await Clean(box);
    }

    private static Box OpenUnique(params FieldSpec[] fields)
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        catalog.DeclareIndex("by_code", "articles", fields, isUnique: true);
        return Box.Open(catalog);
    }

    private static async Task Clean(Box box)
    {
        var report = await Audit(box);
        report.Failures.Should().BeEmpty(IndexAudit.Scope);
    }

    private static Task<IndexAudit.Report> Audit(Box box) =>
        IndexAudit.CheckAsync(
            box.Database.Store(box.Definition.BoxId),
            box.Database.Store(box.Definition.BoxId),
            box.Database.Store(box.Definition.BoxId),
            box.Definition,
            [.. box.Catalog.Snapshot().IndexesOf("articles")],
            CancellationToken.None);

    private static async Task<List<KeyValue>> IndexRows(Box box)
    {
        var rows = new List<KeyValue>();
        var index = box.Catalog.Snapshot().IndexesOf("articles").First();
        await foreach (var row in box.Database.Store(box.Definition.BoxId).ScanAsync(LayoutKeys.IndexRange(index.IndexId), true, CancellationToken.None))
        {
            rows.Add(row);
        }

        return rows;
    }

    private static async Task<byte[]?> Document(Box box, string id)
    {
        var key = LayoutKeys.DocumentKey(box.Definition.IdSpec, new TypedValue.StringValue(id));
        return await box.Database.Store(box.Definition.BoxId).GetAsync(key, CancellationToken.None);
    }

    private static async Task<byte[]?> LargeBody(Box box, string id)
    {
        var key = LayoutKeys.DocumentKey(box.Definition.IdSpec, new TypedValue.StringValue(id));
        return await box.Database.Store(box.Definition.BoxId).GetAsync(LayoutKeys.LargeKey(key), CancellationToken.None);
    }

    private static string Small(string note) => $$"""{"site":1,"note":"{{note}}"}""";

    private static string Large(string note) =>
        "{\"site\":1,\"note\":\"" + new string('x', 5000) + note + "\"}";

    private static StowCatalog Catalog()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        return catalog;
    }

    private static Box Open(
        bool covered = false,
        bool tag = false,
        bool unique = false,
        bool building = false,
        bool array = false,
        int writerBound = 64)
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        if (unique)
        {
            catalog.DeclareIndex("by_code", "articles", [new FieldSpec(FieldType.String, Path: "code")], isUnique: true);
        }
        else if (covered)
        {
            catalog.DeclareIndex(
                "by_site",
                "articles",
                [new FieldSpec(FieldType.Int, Path: "site")],
                covered: [new FieldSpec(FieldType.String, Path: "title")]);
        }
        else if (array)
        {
            catalog.DeclareIndex(
                "by_site",
                "articles",
                [new FieldSpec(FieldType.Int, Path: "site"), new FieldSpec(FieldType.Int, Path: "categories", IsArray: true)]);
        }
        else
        {
            catalog.DeclareIndex(
                "by_site",
                "articles",
                [new FieldSpec(FieldType.Int, Path: "site")],
                state: building ? IndexState.Building : IndexState.Ready);
        }

        if (tag)
        {
            catalog.DeclareIndex("by_tag", "articles", [new FieldSpec(FieldType.String, Path: "tag")]);
        }

        return Box.Open(catalog, writerBound);
    }

    /// <summary>One stow_box on a real store: the catalogue bound to its Crystal box, and a writer over it.</summary>
    private sealed class Box : IAsyncDisposable
    {
        private readonly KernelHost _host;

        private Box(KernelHost host, StowCatalog catalog, DocumentWriter writer)
        {
            _host = host;
            Catalog = catalog;
            Writer = writer;
        }

        public static Box Open(StowCatalog catalog, int writerBound = 64)
        {
            var host = KernelHost.Open();
            var bound = host.Bind(catalog);
            return new Box(host, bound, new DocumentWriter(host.Database, bound, writerBound));
        }

        public KernelDatabase Database => _host.Database;
        public StowCatalog Catalog { get; }
        public BoxDefinition Definition => Catalog.Snapshot().Box("articles");
        public DocumentWriter Writer { get; }

        public ValueTask DisposeAsync() => _host.DisposeAsync();
    }
}
