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


/// <summary>
/// Full expense representation returned by
/// <c>GET /groups/{id}/expenses/{expenseId}</c>, including the per-member
/// splits that the lean list endpoint omits.
/// </summary>
public sealed record ExpenseDetailResponse(
    string Id,
    string GroupId,
    string Title,
    string? Description,
    long Amount,
    string PayerId,
    IReadOnlyList<string> IncludedMemberIds,
    IReadOnlyList<ExpenseSplitResponse> Splits,
    DateTime CreatedAt);

/// <summary>One member's share of an expense, in integer Rials.</summary>
public sealed record ExpenseSplitResponse(string UserId, long Amount);
