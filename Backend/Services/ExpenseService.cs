using Dongi.Api.Data;
using Dongi.Api.Models;
using MongoDB.Bson;

namespace Dongi.Api.Services;

/// <summary>Reads and records the expenses of a group.</summary>
public interface IExpenseService
{
    /// <summary>
    /// Records an expense split equally between <paramref name="includedMemberIds"/>.
    /// Splits are stored in the same order as the supplied member ids so the
    /// remainder allocation is deterministic.
    /// </summary>
    Task<Expense> CreateEqualSplitAsync(
        ObjectId groupId,
        ObjectId payerId,
        string title,
        string? description,
        long amount,
        IReadOnlyList<ObjectId> includedMemberIds,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Expense>> ListForGroupAsync(
        ObjectId groupId,
        CancellationToken cancellationToken);
}

internal sealed class ExpenseService(IExpenseRepository expenses, TimeProvider clock)
    : IExpenseService
{
    public async Task<Expense> CreateEqualSplitAsync(
        ObjectId groupId,
        ObjectId payerId,
        string title,
        string? description,
        long amount,
        IReadOnlyList<ObjectId> includedMemberIds,
        CancellationToken cancellationToken)
    {
        if (includedMemberIds.Count == 0)
        {
            throw new ArgumentException("At least one included member is required.", nameof(includedMemberIds));
        }

        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Amount must be positive.");
        }

        // Equal-split remainder rule: every included member gets floor(amount / n)
        // Rials, and the first `amount % n` members (in the request's input order,
        // which is also the order of IncludedMemberIds and Splits) receive one
        // extra Rial each. Integer arithmetic only, so the shares always sum to
        // `amount` and never differ by more than one Rial.
        var count = includedMemberIds.Count;
        var baseAmount = amount / count;
        var remainder = (int)(amount % count);

        var splits = includedMemberIds
            .Select((memberId, index) => new ExpenseSplit
            {
                UserId = memberId,
                Amount = baseAmount + (index < remainder ? 1 : 0),
            })
            .ToList();

        var expense = new Expense
        {
            Id = ObjectId.GenerateNewId(),
            GroupId = groupId,
            Title = title,
            Description = description,
            Amount = amount,
            PayerId = payerId,
            IncludedMemberIds = [.. includedMemberIds],
            Splits = splits,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        };

        await expenses.InsertAsync(expense, cancellationToken);
        return expense;
    }

    public Task<IReadOnlyList<Expense>> ListForGroupAsync(
        ObjectId groupId,
        CancellationToken cancellationToken) =>
        expenses.ListForGroupAsync(groupId, cancellationToken);
}
