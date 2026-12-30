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
/// Body of <c>POST /groups/{id}/expenses</c>. The payer is always the caller
/// identified by the JWT <c>sub</c> claim, never a request field.
/// </summary>
/// <remarks>
/// <paramref name="Amount"/> is nullable and decimal so that non-integer
/// payloads reach the validator and get the same 400 response shape. The
/// optional <see cref="MemberIds"/> alias keeps the already-shipped frontend
/// add-expense form working; new clients should send
/// <see cref="IncludedMemberIds"/>.
/// </remarks>
public sealed record CreateExpenseRequest(
    string? Title,
    string? Description,
    decimal? Amount,
    IReadOnlyList<string?>? IncludedMemberIds,
    IReadOnlyList<string?>? MemberIds = null);

/// <summary>
/// Full expense representation returned by <c>POST /groups/{id}/expenses</c>
/// (and later by the expense detail endpoint).
/// </summary>
public sealed record ExpenseResponse(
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
