using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;

namespace Stow.Layout.Writes;

/// <summary>
/// Re-derives every entry from the stored body. It covers documents written through
/// <see cref="DocumentExtractor"/>. Caller-built entries are outside it (218 R1.6).
/// </summary>
public static class IndexAudit
{
    public const string Scope =
        "Documents written through the extractor. Caller-built entries are outside this audit (218 R1.6).";

    public sealed record Report(int Documents, int Entries, IReadOnlyList<string> Failures)
    {
        public bool Clean => Failures.Count == 0;
    }

    public static async Task<Report> CheckAsync(
        IOrderedStore documents,
        IOrderedStore large,
        IOrderedStore indexes,
        BoxDefinition box,
        IReadOnlyList<IndexDefinition> definitions,
        CancellationToken cancellationToken)
    {
        var storedDocuments = new List<(TypedValue Id, byte[] Body)>();
        await foreach (var row in documents.ScanAsync(LayoutKeys.BoxRange(), forward: true, cancellationToken)
                           .ConfigureAwait(false))
        {
            var id = LayoutKeys.ReadDocumentKey(row.Key, box.IdSpec);
            try
            {
                var stored = await DocumentCodec.MaterializeAsync(row.Value, large, row.Key, cancellationToken)
                    .ConfigureAwait(false);
                storedDocuments.Add((id, stored.Body));
            }
            catch (JsonException exception)
            {
                storedDocuments.Add((id, []));
                return new Report(storedDocuments.Count, 0, [$"{Scope} {id} is not JSON: {exception.Message}"]);
            }
        }

        var failures = new List<string>();
        var entries = 0;
        foreach (var index in definitions)
        {
            var expected = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var document in storedDocuments)
            {
                IReadOnlyDictionary<string, IReadOnlyList<Loading.IndexEntry>> extracted;
                try
                {
                    extracted = DocumentExtractor.Extract(document.Body, [index]);
                }
                catch (JsonException exception)
                {
                    failures.Add($"{Scope} document is not JSON: {exception.Message}");
                    continue;
                }

                var list = extracted.TryGetValue(index.Name, out var found) ? found : [];
                foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, document.Id, list))
                {
                    expected[encoded.Hex] = encoded.Value;
                }
            }

            var actual = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            await foreach (var row in indexes.ScanAsync(LayoutKeys.IndexRange(index.IndexId), forward: true, cancellationToken)
                               .ConfigureAwait(false))
            {
                actual[Convert.ToHexString(row.Key)] = row.Value;
                entries++;
            }

            foreach (var pair in expected)
            {
                if (!actual.TryGetValue(pair.Key, out var value))
                {
                    failures.Add($"index '{index.Name}' is missing {pair.Key}");
                }
                else if (!value.AsSpan().SequenceEqual(pair.Value))
                {
                    failures.Add($"index '{index.Name}' payload differs at {pair.Key}");
                }
            }

            foreach (var pair in actual)
            {
                if (!expected.ContainsKey(pair.Key))
                {
                    failures.Add($"index '{index.Name}' has an orphan {pair.Key}");
                }
            }
        }

        return new Report(storedDocuments.Count, entries, failures);
    }
}
