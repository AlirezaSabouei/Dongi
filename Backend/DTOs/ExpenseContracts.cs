namespace Dongi.Api.DTOs;

/// <summary>
/// Lean expense representation returned by <c>GET /groups/{id}/expenses</c>.
/// Split internals (per-member shares, included member ids, description) stay
/// out of the list; the expense detail endpoint exposes them.
/// </summary>
public sealed record ExpenseSummaryResponse(
    string Id,
    string Title,
    long Amount,
    string PayerId,
    DateTime CreatedAt,
    int MemberCount);
