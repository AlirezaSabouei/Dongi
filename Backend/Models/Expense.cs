using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Dongi.Api.Models;

/// <summary>
/// An expense recorded in a group. Amounts are integer Rials. The split is
/// stored with the document so the sum of the shares always equals
/// <see cref="Amount"/>; the group-level expense list deliberately exposes only
/// the member count, while the detail endpoints may return the full split.
/// </summary>
public sealed class Expense
{
    [BsonId]
    public ObjectId Id { get; set; }

    [BsonElement("groupId")]
    public ObjectId GroupId { get; set; }

    [BsonElement("title")]
    public string Title { get; set; } = string.Empty;

    [BsonElement("description")]
    public string? Description { get; set; }

    /// <summary>Total expense amount in integer Rials.</summary>
    [BsonElement("amount")]
    public long Amount { get; set; }

    /// <summary>User who paid for the expense.</summary>
    [BsonElement("payerId")]
    public ObjectId PayerId { get; set; }

    /// <summary>Group members this expense is split between.</summary>
    [BsonElement("includedMemberIds")]
    public List<ObjectId> IncludedMemberIds { get; set; } = [];

    /// <summary>Per-member shares. Their amounts always sum to <see cref="Amount"/>.</summary>
    [BsonElement("splits")]
    public List<ExpenseSplit> Splits { get; set; } = [];

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; }
}

/// <summary>One member's share of an expense, in integer Rials.</summary>
public sealed class ExpenseSplit
{
    [BsonElement("userId")]
    public ObjectId UserId { get; set; }

    [BsonElement("amount")]
    public long Amount { get; set; }
}
