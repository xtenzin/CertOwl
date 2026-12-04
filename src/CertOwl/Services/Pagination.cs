namespace CertOwl.Services;

/// <summary>
/// Shared normalization for list endpoints. Pagination is opt-in: with no page/page_size
/// parameters an endpoint returns the full list (keeps existing callers working); passing
/// either parameter turns paging on. Page sizes come from a fixed allowed set, anything
/// else falls back to the default.
/// </summary>
internal static class Pagination
{
    /// <summary>Page sizes the UI offers; requests outside the set fall back to <see cref="DefaultSize"/>.</summary>
    public static readonly int[] AllowedSizes = { 10, 15, 30, 50, 100 };

    /// <summary>Page size used when paging is on without a usable page_size.</summary>
    public const int DefaultSize = 10;

    /// <summary>
    /// Decides whether a request pages and normalizes its parameters.
    /// </summary>
    /// <param name="page">Raw page query parameter (1-based), null when absent.</param>
    /// <param name="pageSize">Raw page_size query parameter, null when absent.</param>
    /// <returns>Paginate flag, normalized 1-based page and page size.</returns>
    public static (bool Paginate, int Page, int Size) Normalize(int? page, int? pageSize)
    {
        var paginate = page.HasValue || pageSize.HasValue;
        var size = pageSize.HasValue && Array.IndexOf(AllowedSizes, pageSize.Value) >= 0 ? pageSize.Value : DefaultSize;
        var pageNo = page.HasValue && page.Value > 1 ? page.Value : 1;
        return (paginate, pageNo, size);
    }
}
