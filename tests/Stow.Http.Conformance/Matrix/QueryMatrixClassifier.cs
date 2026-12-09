using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Stow.Http.Conformance.Corpus;
using Stow.Http.Conformance.Oracle;

namespace Stow.Http.Conformance.Matrix;

public enum MatrixOutcome
{
    Pass,
    RefusedUnadvertised,
    RefusedAdvertised,
    WrongRows,
    MalformedRefusal,
    ServerError
}

public sealed record ClassificationResult(
    QueryShape Shape,
    MatrixOutcome Outcome,
    int StatusCode,
    IReadOnlyList<string> ActualKeys,
    IReadOnlyList<string> ExpectedKeys,
    string ErrorCode,
    string ErrorMessage,
    string Remedy,
    string FailureMessage);

public static class QueryMatrixClassifier
{
    public static async Task<ClassificationResult> ClassifyAsync(
        HttpClient client,
        QueryShape shape,
        IReadOnlyList<CorpusDocument> corpus,
        IReadOnlyDictionary<string, string> idToKey,
        bool ignoreCase = false)
    {
        Dictionary<string, string> keyToId = null;
        if (idToKey != null)
        {
            keyToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, key) in idToKey)
            {
                keyToId[key] = id;
            }
        }
        using var requestDoc = JsonDocument.Parse(shape.RequestJson);
        var expectedKeys = QueryOracle.Evaluate(corpus, requestDoc.RootElement, ignoreCase, keyToId);

        var content = new StringContent(shape.RequestJson, System.Text.Encoding.UTF8, "application/json");
        var reply = await client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{shape.Box}/_query", content);
        var statusCode = (int)reply.StatusCode;
        var respBody = await reply.Content.ReadAsStringAsync();

        if (statusCode >= 500)
        {
            var msg = FormatFailure(shape, statusCode, 0, expectedKeys.Count, expectedKeys, Array.Empty<string>(), $"Server 5xx Error: {respBody}");
            return new ClassificationResult(shape, MatrixOutcome.ServerError, statusCode, Array.Empty<string>(), expectedKeys, "server_error", respBody, null, msg);
        }

        if (statusCode >= 400)
        {
            string code = null;
            string message = null;
            string remedy = null;

            try
            {
                using var errDoc = JsonDocument.Parse(respBody);
                if (errDoc.RootElement.TryGetProperty("code", out var cEl)) code = cEl.GetString();
                if (errDoc.RootElement.TryGetProperty("message", out var mEl)) message = mEl.GetString();
                if (errDoc.RootElement.TryGetProperty("remedy", out var rEl)) remedy = rEl.GetString();
            }
            catch
            {
                // Unparseable error response
            }

            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(remedy))
            {
                var msg = FormatFailure(shape, statusCode, 0, expectedKeys.Count, expectedKeys, Array.Empty<string>(), $"Malformed 4xx Refusal (missing code or remedy): {respBody}");
                return new ClassificationResult(shape, MatrixOutcome.MalformedRefusal, statusCode, Array.Empty<string>(), expectedKeys, code, message, remedy, msg);
            }

            if (shape.IsAdvertised)
            {
                var msg = FormatFailure(shape, statusCode, 0, expectedKeys.Count, expectedKeys, Array.Empty<string>(), $"Advertised shape refused by server: [{code}] {message}");
                return new ClassificationResult(shape, MatrixOutcome.RefusedAdvertised, statusCode, Array.Empty<string>(), expectedKeys, code, message, remedy, msg);
            }

            return new ClassificationResult(shape, MatrixOutcome.RefusedUnadvertised, statusCode, Array.Empty<string>(), expectedKeys, code, message, remedy, null);
        }

        // 200 OK -> parse result items
        var actualKeys = new List<string>();
        try
        {
            using var okDoc = JsonDocument.Parse(respBody);
            if (okDoc.RootElement.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in itemsEl.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var idEl))
                    {
                        var rawId = idEl.GetString()!;
                        var key = idToKey.TryGetValue(rawId, out var mappedKey) ? mappedKey : rawId;
                        actualKeys.Add(key);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            var msg = FormatFailure(shape, statusCode, 0, expectedKeys.Count, expectedKeys, Array.Empty<string>(), $"Failed to parse 200 OK response items: {ex.Message}");
            return new ClassificationResult(shape, MatrixOutcome.WrongRows, statusCode, actualKeys, expectedKeys, null, null, null, msg);
        }

        // Compare actualKeys against expectedKeys (ordered sequence for sorted queries, set equality for unsorted)
        if (shape.IsSorted)
        {
            if (!actualKeys.SequenceEqual(expectedKeys, StringComparer.OrdinalIgnoreCase))
            {
                var msg = FormatFailure(shape, statusCode, actualKeys.Count, expectedKeys.Count, expectedKeys, actualKeys, "Returned rows sequence does not match oracle sorted order (R1.3)");
                return new ClassificationResult(shape, MatrixOutcome.WrongRows, statusCode, actualKeys, expectedKeys, null, null, null, msg);
            }
        }
        else
        {
            var missing = expectedKeys.Except(actualKeys, StringComparer.OrdinalIgnoreCase).ToList();
            var extra = actualKeys.Except(expectedKeys, StringComparer.OrdinalIgnoreCase).ToList();

            if (missing.Count > 0 || extra.Count > 0 || actualKeys.Count != expectedKeys.Count)
            {
                var msg = FormatFailure(shape, statusCode, actualKeys.Count, expectedKeys.Count, missing, extra, "Returned rows do not match oracle");
                return new ClassificationResult(shape, MatrixOutcome.WrongRows, statusCode, actualKeys, expectedKeys, null, null, null, msg);
            }
        }

        return new ClassificationResult(shape, MatrixOutcome.Pass, statusCode, actualKeys, expectedKeys, null, null, null, null);
    }

    private static string FormatFailure(
        QueryShape shape,
        int statusCode,
        int gotCount,
        int expectedCount,
        IReadOnlyList<string> missing,
        IReadOnlyList<string> extra,
        string detail)
    {
        var adv = shape.IsAdvertised ? "advertised" : "unadvertised";
        var missingStr = missing.Count > 0 ? string.Join(", ", missing) : "(none)";
        var extraStr = extra.Count > 0 ? string.Join(", ", extra) : "(none)";

        return $"""
        SHAPE   {shape.StableId}      ({adv})
        BODY    {shape.RequestJson}
        STATUS  {statusCode}
        ROWS    got {gotCount}, expected {expectedCount}
        MISSING {missingStr}
        EXTRA   {extraStr}
        DETAIL  {detail}
        """;
    }
}
