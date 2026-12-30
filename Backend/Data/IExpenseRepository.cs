using Dongi.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dongi.Api.Data;

/// <summary>Persistence operations for <see cref="Expense"/> documents.</summary>
public interface IExpenseRepository
{
    /// <summary>
    /// Lists a group's expenses, most recently created first. Newest first keeps
    /// the group page useful without pagination; ties fall back to the id so the
    /// order is stable.
    /// </summary>
    Task<IReadOnlyList<Expense>> ListForGroupAsync(
        ObjectId groupId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Finds one expense scoped to its group. Returns <c>null</c> when the id
    /// does not exist or belongs to another group, so callers cannot probe
    /// expenses across groups.
    /// </summary>
    Task<Expense?> GetForGroupAsync(
        ObjectId groupId,
        ObjectId expenseId,
        CancellationToken cancellationToken);
}

internal sealed class MongoExpenseRepository(MongoDbContext context) : IExpenseRepository
{
    private IMongoCollection<Expense> Collection =>
        context.Database.GetCollection<Expense>(MongoCollections.Expenses);

    public async Task<IReadOnlyList<Expense>> ListForGroupAsync(
        ObjectId groupId,
        CancellationToken cancellationToken)
    {
        return await Collection
            .Find(expense => expense.GroupId == groupId)
            .SortByDescending(expense => expense.CreatedAt)
            .ThenByDescending(expense => expense.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<Expense?> GetForGroupAsync(
        ObjectId groupId,
        ObjectId expenseId,
        CancellationToken cancellationToken)
    {
        return await Collection
            .Find(expense => expense.Id == expenseId && expense.GroupId == groupId)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
