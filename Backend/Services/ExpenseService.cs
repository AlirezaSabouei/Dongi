using Dongi.Api.Data;
using Dongi.Api.Models;
using MongoDB.Bson;

namespace Dongi.Api.Services;

/// <summary>Reads the expenses recorded in a group.</summary>
public interface IExpenseService
{
    Task<IReadOnlyList<Expense>> ListForGroupAsync(
        ObjectId groupId,
        CancellationToken cancellationToken);

    Task<Expense?> GetForGroupAsync(
        ObjectId groupId,
        ObjectId expenseId,
        CancellationToken cancellationToken);
}

internal sealed class ExpenseService(IExpenseRepository expenses) : IExpenseService
{
    public Task<IReadOnlyList<Expense>> ListForGroupAsync(
        ObjectId groupId,
        CancellationToken cancellationToken) =>
        expenses.ListForGroupAsync(groupId, cancellationToken);

    public Task<Expense?> GetForGroupAsync(
        ObjectId groupId,
        ObjectId expenseId,
        CancellationToken cancellationToken) =>
        expenses.GetForGroupAsync(groupId, expenseId, cancellationToken);
}
