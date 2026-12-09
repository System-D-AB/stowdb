using System;

namespace Stow.Planning;

/// <summary>
/// One number per candidate. 212 R2.
/// </summary>
public static class PlanCost
{
    /// <summary>213 measured 45 029 ms to sort 996 414 rows.</summary>
    public const double SortWeight = 45029d / 996414d;

    /// <summary>
    /// Release scan, 2026-09-23: 6 264 ms for 22 288 502 entries of
    /// <c>site eq 1</c> on <c>site_aId_categories_idx</c>.
    /// </summary>
    public const double RowWeight = 6264d / 22288502d;

    /// <summary>
    /// Guess. 206 counts seeks and this spec has no seek-latency row.
    /// One seek is priced as 32 scanned rows.
    /// </summary>
    public const double SeekWeight = RowWeight * 32d;

    /// <summary>
    /// Guess, and deliberately zero. 213 measured the production query at
    /// 25.9 ms with the body fetch and 30.7 ms without: inside the noise,
    /// and the wrong sign to charge a fetch.
    /// </summary>
    public const double FetchWeight = 0d;

    /// <summary>
    /// if this acquires special cases per shape, it has become v2.
    /// </summary>
    public static double Of(double rows, double seeks, bool sorts, bool fetchesBody) =>
        (rows * RowWeight)
        + (seeks * SeekWeight)
        + (sorts ? rows * SortWeight : 0d)
        + (fetchesBody ? rows * FetchWeight : 0d);
}
