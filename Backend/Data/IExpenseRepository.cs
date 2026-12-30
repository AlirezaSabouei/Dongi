using Dongi.Api.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dongi.Api.Data;

/// <summary>Persistence operations for <see cref="Expense"/> documents.</summary>
public interface IExpenseRepository
{
    Task InsertAsync(Expense expense, CancellationToken cancellationToken);

    /// <summary>
    /// Lists a group's expenses, most recently created first. Newest first keeps
    /// the group page useful without pagination; ties fall back to the id so the
    /// order is stable.
    /// </summary>
    Task<IReadOnlyList<Expense>> ListForGroupAsync(
        ObjectId groupId,
        CancellationToken cancellationToken);
}

internal sealed class MongoExpenseRepository(MongoDbContext context) : IExpenseRepository
{
    private IMongoCollection<Expense> Collection =>
        context.Database.GetCollection<Expense>(MongoCollections.Expenses);

    public async Task InsertAsync(Expense expense, CancellationToken cancellationToken) =>
        await Collection.InsertOneAsync(expense, cancellationToken: cancellationToken);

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
}
