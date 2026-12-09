using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Layout.Writes;

/// <summary>
/// 256 stripes. Two ids that share a stripe only serialise. Locks are taken in
/// stripe order, so two writers cannot deadlock by asking in opposite orders.
/// </summary>
public sealed class StripedLock
{
    public const int Stripes = 256;

    private readonly SemaphoreSlim[] _stripes;

    public StripedLock()
    {
        _stripes = new SemaphoreSlim[Stripes];
        for (var i = 0; i < Stripes; i++)
        {
            _stripes[i] = new SemaphoreSlim(1, 1);
        }
    }

    /// <summary>
    /// Keyed on the encoded document key, which already carries the stow_box. Two spellings of one id
    /// (a Guid in N and D form, a long with a leading zero) encode to one key and take one stripe.
    /// </summary>
    public int DocumentStripe(byte[] documentKey) => Hash("doc", "", Convert.ToHexString(documentKey));

    public int UniqueStripe(int indexId, byte[] key) =>
        Hash("uniq", indexId.ToString(CultureInfo.InvariantCulture), Convert.ToHexString(key));

    public static int[] Normalize(IEnumerable<int> stripes) =>
        stripes.Distinct().OrderBy(stripe => stripe).ToArray();

    public async Task<IAsyncDisposable> AcquireAsync(IReadOnlyList<int> stripes, CancellationToken cancellationToken)
    {
        var ordered = Normalize(stripes);
        var acquired = new List<int>(ordered.Length);
        try
        {
            foreach (var stripe in ordered)
            {
                await _stripes[stripe].WaitAsync(cancellationToken).ConfigureAwait(false);
                acquired.Add(stripe);
            }

            return new Release(this, acquired);
        }
        catch
        {
            ReleaseAll(acquired);
            throw;
        }
    }

    private void ReleaseAll(List<int> acquired)
    {
        for (var i = acquired.Count - 1; i >= 0; i--)
        {
            _stripes[acquired[i]].Release();
        }
    }

    private static int Hash(string kind, string left, string right)
    {
        var hash = 2166136261u;
        Add(ref hash, kind);
        Add(ref hash, left);
        Add(ref hash, right);
        return (int)(hash % Stripes);
    }

    private static void Add(ref uint hash, string value)
    {
        foreach (var character in value)
        {
            hash ^= character;
            hash *= 16777619u;
        }

        hash ^= 0xFFu;
        hash *= 16777619u;
    }

    private sealed class Release : IAsyncDisposable
    {
        private readonly StripedLock _owner;
        private readonly List<int> _acquired;
        private int _released;

        public Release(StripedLock owner, List<int> acquired)
        {
            _owner = owner;
            _acquired = acquired;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _owner.ReleaseAll(_acquired);
            }

            return ValueTask.CompletedTask;
        }
    }
}
