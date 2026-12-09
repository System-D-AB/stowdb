using System;
using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// Writes a page of documents to the response (spec 017 R3). Each document's stored bytes are written as they are:
/// no document is parsed, cloned or re-serialized to be sent.
///
/// <para><b>Nothing is written before the page is complete.</b> The caller has the whole <see cref="QueryResult"/>
/// in hand, so a refused query has already been thrown and answered as an error; the 200 written here is never
/// followed by a failure of the query.</para>
///
/// <para><b>Why the bodies are not validated again.</b> A body reaches storage only through the write path, which
/// parses it as JSON and refuses what is not, and a projected body is written by a <see cref="Utf8JsonWriter"/>.
/// <c>GET …/documents/{id}/raw</c> sends stored bytes on the same ground.</para>
/// </summary>
internal static class PageWriter
{
    /// <summary>The pipe is flushed whenever this much is pending, so a page is never held as one serialized copy.</summary>
    private const int FlushThreshold = 64 * 1024;

    /// <summary>
    /// The <c>_query</c> reply: <c>items</c>, <c>hasMore</c>, then <c>continuationToken</c> and <c>next</c>, which are
    /// the same token, or <c>null</c> when no document follows.
    /// </summary>
    public static async Task WriteQueryPageAsync(HttpContext context, QueryResult page)
    {
        var cancellationToken = context.RequestAborted;
        var output = await StartAsync(context, cancellationToken).ConfigureAwait(false);
        using var writer = new Utf8JsonWriter(output);
        writer.WriteStartObject();
        await WriteItemsAsync(writer, output, page, cancellationToken).ConfigureAwait(false);

        var more = !string.IsNullOrEmpty(page.ContinuationToken);
        writer.WriteBoolean("hasMore", more);
        if (more)
        {
            var token = Convert.ToBase64String(ContinuationPayload(page.ContinuationToken));
            writer.WriteString("continuationToken", token);
            writer.WriteString("next", token);
        }
        else
        {
            writer.WriteNull("continuationToken");
            writer.WriteNull("next");
        }

        writer.WriteEndObject();
        writer.Flush();
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The document list's reply: <c>items</c>, and <c>next</c>, the last id, only when another document follows.</summary>
    public static async Task WriteDocumentListAsync(HttpContext context, QueryResult page)
    {
        var cancellationToken = context.RequestAborted;
        var output = await StartAsync(context, cancellationToken).ConfigureAwait(false);
        using var writer = new Utf8JsonWriter(output);
        writer.WriteStartObject();
        await WriteItemsAsync(writer, output, page, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(page.ContinuationToken))
        {
            writer.WriteString("next", page.ContinuationToken);
        }

        writer.WriteEndObject();
        writer.Flush();
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<PipeWriter> StartAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.StartAsync(cancellationToken).ConfigureAwait(false);
        return context.Response.BodyWriter;
    }

    private static async Task WriteItemsAsync(Utf8JsonWriter writer, PipeWriter output, QueryResult page, CancellationToken cancellationToken)
    {
        writer.WriteStartArray("items");
        foreach (var item in page.Items)
        {
            writer.WriteStartObject();
            writer.WriteString("id", item.Id);
            writer.WriteNumber("revision", item.Revision);
            writer.WritePropertyName("document");
            writer.WriteRawValue(item.Body, skipInputValidation: true);
            writer.WriteEndObject();

            if (writer.BytesPending >= FlushThreshold)
            {
                writer.Flush();
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        writer.WriteEndArray();
    }

    /// <summary>The token's payload, <c>{"lastId": …}</c> and nothing else (V37).</summary>
    private static byte[] ContinuationPayload(string position)
    {
        var buffer = new ArrayBufferWriter<byte>(64 + position.Length);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("lastId", position);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
