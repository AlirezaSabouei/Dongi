using System.Net;
using System.Text.Json;
using Dongi.Api.Data;
using Dongi.Api.Models;
using Dongi.Api.Tests.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Dongi.Api.Tests;

public sealed class ExpenseEndpointsTests : IClassFixture<DongiApiFactory>
{
    private readonly DongiApiFactory _factory;

    public ExpenseEndpointsTests(DongiApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task List_OnFreshGroup_Returns200WithEmptyArray()
    {
        using var client = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());
        var group = await GroupApiHelpers.CreateGroupAsync(client, "Trip");

        var response = await client.GetAsync($"/groups/{group.Id()}/expenses");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = await DongiApiFactory.ReadJsonAsync(response);
        Assert.Equal(JsonValueKind.Array, json.RootElement.ValueKind);
        Assert.Equal(0, json.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task List_ByNonMember_Returns403()
    {
        var owner = ObjectId.GenerateNewId();
        using var ownerClient = _factory.CreateAuthenticatedClient(owner);
        using var outsiderClient = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());

        var group = await GroupApiHelpers.CreateGroupAsync(ownerClient, "Trip");

        var response = await outsiderClient.GetAsync($"/groups/{group.Id()}/expenses");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var json = await DongiApiFactory.ReadJsonAsync(response);
        Assert.Equal(
            "You are not a member of this group.",
            json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task List_OnUnknownOrMalformedId_Returns404()
    {
        using var client = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());

        var unknown = await client.GetAsync($"/groups/{ObjectId.GenerateNewId()}/expenses");
        var malformed = await client.GetAsync("/groups/not-an-object-id/expenses");

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
    }

    [Fact]
    public async Task List_ReturnsLeanExpensesNewestFirst()
    {
        var owner = ObjectId.GenerateNewId();
        var payer = ObjectId.GenerateNewId();
        var included = new[] { owner, payer };
        using var client = _factory.CreateAuthenticatedClient(owner);
        var group = await GroupApiHelpers.CreateGroupAsync(client, "Trip");
        var groupId = ObjectId.Parse(group.Id());

        // MongoDB stores BSON dates with millisecond precision, so seed the
        // timestamps already truncated to avoid a precision mismatch.
        var now = TruncateToMilliseconds(_factory.Clock.GetUtcNow().UtcDateTime);

        var older = new Expense
        {
            Id = ObjectId.GenerateNewId(),
            GroupId = groupId,
            Title = "Dinner",
            Description = "Shared dinner",
            Amount = 3_000,
            PayerId = payer,
            IncludedMemberIds = [.. included],
            Splits =
            [
                new ExpenseSplit { UserId = owner, Amount = 1_500 },
                new ExpenseSplit { UserId = payer, Amount = 1_500 },
            ],
            CreatedAt = now.AddMinutes(-10),
        };

        var newer = new Expense
        {
            Id = ObjectId.GenerateNewId(),
            GroupId = groupId,
            Title = "Taxi",
            Amount = 1_001,
            PayerId = owner,
            IncludedMemberIds = [.. included],
            Splits =
            [
                new ExpenseSplit { UserId = owner, Amount = 501 },
                new ExpenseSplit { UserId = payer, Amount = 500 },
            ],
            CreatedAt = now,
        };

        var otherGroupExpense = new Expense
        {
            Id = ObjectId.GenerateNewId(),
            GroupId = ObjectId.GenerateNewId(),
            Title = "Other group",
            Amount = 999,
            PayerId = owner,
            IncludedMemberIds = [owner],
            CreatedAt = now,
        };

        var collection = _factory.Database.GetCollection<Expense>(MongoCollections.Expenses);
        await collection.InsertManyAsync([older, newer, otherGroupExpense]);

        var response = await client.GetAsync($"/groups/{group.Id()}/expenses");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = await DongiApiFactory.ReadJsonAsync(response);
        var items = json.RootElement.EnumerateArray().ToArray();

        Assert.Equal(2, items.Length);

        var first = items[0];
        Assert.Equal(newer.Id.ToString(), first.GetProperty("id").GetString());
        Assert.Equal("Taxi", first.GetProperty("title").GetString());
        Assert.Equal(1_001, first.GetProperty("amount").GetInt64());
        Assert.Equal(owner.ToString(), first.GetProperty("payerId").GetString());
        Assert.Equal(2, first.GetProperty("memberCount").GetInt32());
        Assert.Equal(newer.CreatedAt, first.GetProperty("createdAt").GetDateTime());

        var second = items[1];
        Assert.Equal(older.Id.ToString(), second.GetProperty("id").GetString());
        Assert.Equal("Dinner", second.GetProperty("title").GetString());
        Assert.Equal(older.CreatedAt, second.GetProperty("createdAt").GetDateTime());

        // The list stays lean: no description, included member ids, or splits.
        foreach (var item in items)
        {
            Assert.False(item.TryGetProperty("description", out _));
            Assert.False(item.TryGetProperty("includedMemberIds", out _));
            Assert.False(item.TryGetProperty("splits", out _));
        }
    }

    [Fact]
    public async Task List_WithoutToken_Returns401()
    {
        using var anonymous = _factory.CreateClient();
        var groupId = ObjectId.GenerateNewId();

        var response = await anonymous.GetAsync($"/groups/{groupId}/expenses");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Detail_ByMember_Returns200WithFullExpenseAndSplitsSummingToAmount()
    {
        var owner = ObjectId.GenerateNewId();
        var payer = ObjectId.GenerateNewId();
        using var client = _factory.CreateAuthenticatedClient(owner);
        var group = await GroupApiHelpers.CreateGroupAsync(client, "Trip");
        var groupId = ObjectId.Parse(group.Id());

        var now = TruncateToMilliseconds(_factory.Clock.GetUtcNow().UtcDateTime);

        var expense = new Expense
        {
            Id = ObjectId.GenerateNewId(),
            GroupId = groupId,
            Title = "Dinner",
            Description = "Shared dinner",
            Amount = 3_001,
            PayerId = payer,
            IncludedMemberIds = [owner, payer],
            Splits =
            [
                new ExpenseSplit { UserId = owner, Amount = 1_501 },
                new ExpenseSplit { UserId = payer, Amount = 1_500 },
            ],
            CreatedAt = now,
        };

        var collection = _factory.Database.GetCollection<Expense>(MongoCollections.Expenses);
        await collection.InsertOneAsync(expense);

        var response = await client.GetAsync($"/groups/{group.Id()}/expenses/{expense.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = await DongiApiFactory.ReadJsonAsync(response);
        var root = json.RootElement;

        Assert.Equal(expense.Id.ToString(), root.GetProperty("id").GetString());
        Assert.Equal(groupId.ToString(), root.GetProperty("groupId").GetString());
        Assert.Equal("Dinner", root.GetProperty("title").GetString());
        Assert.Equal("Shared dinner", root.GetProperty("description").GetString());
        Assert.Equal(3_001, root.GetProperty("amount").GetInt64());
        Assert.Equal(payer.ToString(), root.GetProperty("payerId").GetString());
        Assert.Equal(expense.CreatedAt, root.GetProperty("createdAt").GetDateTime());

        var included = root.GetProperty("includedMemberIds")
            .EnumerateArray()
            .Select(value => value.GetString())
            .ToArray();
        Assert.Equal(new[] { owner.ToString(), payer.ToString() }, included);

        var splits = root.GetProperty("splits").EnumerateArray().ToArray();
        Assert.Equal(2, splits.Length);

        var splitTotal = 0L;
        foreach (var split in splits)
        {
            Assert.False(string.IsNullOrWhiteSpace(split.GetProperty("userId").GetString()));
            splitTotal += split.GetProperty("amount").GetInt64();
        }

        Assert.Equal(expense.Amount, splitTotal);
    }

    [Fact]
    public async Task Detail_ByNonMember_Returns403()
    {
        var owner = ObjectId.GenerateNewId();
        using var ownerClient = _factory.CreateAuthenticatedClient(owner);
        using var outsiderClient = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());
        var group = await GroupApiHelpers.CreateGroupAsync(ownerClient, "Trip");
        var groupId = ObjectId.Parse(group.Id());

        var expense = new Expense
        {
            Id = ObjectId.GenerateNewId(),
            GroupId = groupId,
            Title = "Dinner",
            Amount = 3_000,
            PayerId = owner,
            IncludedMemberIds = [owner],
            Splits = [new ExpenseSplit { UserId = owner, Amount = 3_000 }],
            CreatedAt = _factory.Clock.GetUtcNow().UtcDateTime,
        };

        var collection = _factory.Database.GetCollection<Expense>(MongoCollections.Expenses);
        await collection.InsertOneAsync(expense);

        var response = await outsiderClient.GetAsync($"/groups/{group.Id()}/expenses/{expense.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var json = await DongiApiFactory.ReadJsonAsync(response);
        Assert.Equal(
            "You are not a member of this group.",
            json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Detail_ExpenseFromAnotherGroup_Returns404()
    {
        var owner = ObjectId.GenerateNewId();
        using var client = _factory.CreateAuthenticatedClient(owner);
        var groupX = await GroupApiHelpers.CreateGroupAsync(client, "Trip X");
        var groupY = await GroupApiHelpers.CreateGroupAsync(client, "Trip Y");
        var groupXId = ObjectId.Parse(groupX.Id());

        var expense = new Expense
        {
            Id = ObjectId.GenerateNewId(),
            GroupId = groupXId,
            Title = "Dinner",
            Amount = 3_000,
            PayerId = owner,
            IncludedMemberIds = [owner],
            Splits = [new ExpenseSplit { UserId = owner, Amount = 3_000 }],
            CreatedAt = _factory.Clock.GetUtcNow().UtcDateTime,
        };

        var collection = _factory.Database.GetCollection<Expense>(MongoCollections.Expenses);
        await collection.InsertOneAsync(expense);

        var response = await client.GetAsync($"/groups/{groupY.Id()}/expenses/{expense.Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Detail_OnUnknownOrMalformedIds_Returns404()
    {
        using var client = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());
        var group = await GroupApiHelpers.CreateGroupAsync(client, "Trip");

        var randomId = await client.GetAsync(
            $"/groups/{group.Id()}/expenses/{ObjectId.GenerateNewId()}");
        var malformedExpenseId = await client.GetAsync(
            $"/groups/{group.Id()}/expenses/not-an-object-id");
        var malformedGroupId = await client.GetAsync(
            $"/groups/not-an-object-id/expenses/{ObjectId.GenerateNewId()}");

        Assert.Equal(HttpStatusCode.NotFound, randomId.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformedExpenseId.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformedGroupId.StatusCode);
    }

    [Fact]
    public async Task Detail_WithoutToken_Returns401()
    {
        using var anonymous = _factory.CreateClient();

        var response = await anonymous.GetAsync(
            $"/groups/{ObjectId.GenerateNewId()}/expenses/{ObjectId.GenerateNewId()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static DateTime TruncateToMilliseconds(DateTime value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMillisecond));
}
