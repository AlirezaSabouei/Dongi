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
    public async Task Create_EqualSplit_Returns201WithSplitsSummingToAmount()
    {
        var a = ObjectId.GenerateNewId();
        var b = ObjectId.GenerateNewId();
        var c = ObjectId.GenerateNewId();
        using var aClient = _factory.CreateAuthenticatedClient(a);
        using var bClient = _factory.CreateAuthenticatedClient(b);
        using var cClient = _factory.CreateAuthenticatedClient(c);

        using var ownerClient = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());
        var group = await GroupApiHelpers.CreateGroupAsync(ownerClient, "Trip");
        var groupId = group.Id();
        var inviteCode = await GroupApiHelpers.GetInviteCodeAsync(ownerClient, groupId);

        foreach (var (client, id) in new[] { (aClient, a), (bClient, b), (cClient, c) })
        {
            var join = await client.PostAsJsonAsync("/groups/join", new { inviteCode });
            Assert.Equal(HttpStatusCode.OK, join.StatusCode);
            Assert.Contains(id.ToString(), (await join.Content.ReadFromJsonAsync<JsonElement>()).MemberIds());
        }

        var response = await bClient.PostAsJsonAsync(
            $"/groups/{groupId}/expenses",
            new
            {
                title = "Dinner",
                description = "Shared dinner",
                amount = 3000,
                includedMemberIds = new[] { a.ToString(), b.ToString(), c.ToString() },
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var json = await DongiApiFactory.ReadJsonAsync(response);
        var expense = json.RootElement;
        var expenseId = expense.GetProperty("id").GetString()!;

        Assert.Matches("^[0-9a-f]{24}$", expenseId);
        Assert.Equal(groupId, expense.GetProperty("groupId").GetString());
        Assert.Equal("Dinner", expense.GetProperty("title").GetString());
        Assert.Equal("Shared dinner", expense.GetProperty("description").GetString());
        Assert.Equal(3000, expense.GetProperty("amount").GetInt64());
        Assert.Equal(b.ToString(), expense.GetProperty("payerId").GetString());
        Assert.Equal(
            [a.ToString(), b.ToString(), c.ToString()],
            expense.GetProperty("includedMemberIds")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray());
        Assert.Equal(_factory.Clock.GetUtcNow().UtcDateTime, expense.GetProperty("createdAt").GetDateTime());

        var splits = expense.GetProperty("splits")
            .EnumerateArray()
            .Select(split => (
                UserId: split.GetProperty("userId").GetString()!,
                Amount: split.GetProperty("amount").GetInt64()))
            .ToArray();

        Assert.Equal(
            [
                (a.ToString(), 1000L),
                (b.ToString(), 1000L),
                (c.ToString(), 1000L),
            ],
            splits);

        // The expense is persisted and appears in the lean list.
        var collection = _factory.Database.GetCollection<Expense>(MongoCollections.Expenses);
        var stored = await collection
            .Find(item => item.Id == ObjectId.Parse(expenseId))
            .FirstOrDefaultAsync();
        Assert.NotNull(stored);
        Assert.Equal(expenseId, stored!.Id.ToString());
        Assert.Equal(3, stored.Splits.Count);
        Assert.Equal(3000, stored.Splits.Sum(split => split.Amount));

        var list = await bClient.GetFromJsonAsync<JsonElement>($"/groups/{groupId}/expenses");
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(expenseId, list[0].GetProperty("id").GetString());
        Assert.Equal(3, list[0].GetProperty("memberCount").GetInt32());
    }

    [Fact]
    public async Task Create_WithRemainder_DistributesFirstExtraRialsInInputOrder()
    {
        var a = ObjectId.GenerateNewId();
        var b = ObjectId.GenerateNewId();
        var c = ObjectId.GenerateNewId();
        using var aClient = _factory.CreateAuthenticatedClient(a);
        using var bClient = _factory.CreateAuthenticatedClient(b);
        using var cClient = _factory.CreateAuthenticatedClient(c);

        using var ownerClient = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());
        var group = await GroupApiHelpers.CreateGroupAsync(ownerClient, "Trip");
        var groupId = group.Id();
        var inviteCode = await GroupApiHelpers.GetInviteCodeAsync(ownerClient, groupId);

        foreach (var (client, _) in new[] { (aClient, a), (bClient, b), (cClient, c) })
        {
            var join = await client.PostAsJsonAsync("/groups/join", new { inviteCode });
            Assert.Equal(HttpStatusCode.OK, join.StatusCode);
        }

        var response = await aClient.PostAsJsonAsync(
            $"/groups/{groupId}/expenses",
            new
            {
                title = "Snacks",
                amount = 1000,
                includedMemberIds = new[] { c.ToString(), a.ToString(), b.ToString() },
            });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var json = await DongiApiFactory.ReadJsonAsync(response);
        var expense = json.RootElement;

        Assert.Equal(JsonValueKind.Null, expense.GetProperty("description").ValueKind);

        var splits = expense.GetProperty("splits")
            .EnumerateArray()
            .Select(split => (
                UserId: split.GetProperty("userId").GetString()!,
                Amount: split.GetProperty("amount").GetInt64()))
            .ToArray();

        // First `amount % n` members in the request order get the extra Rial.
        Assert.Equal(
            [
                (c.ToString(), 334L),
                (a.ToString(), 333L),
                (b.ToString(), 333L),
            ],
            splits);
        Assert.Equal(1000, splits.Sum(split => split.Amount));
        Assert.True(splits.Max(split => split.Amount) - splits.Min(split => split.Amount) <= 1);
    }

    [Fact]
    public async Task Create_ByNonMember_Returns403()
    {
        using var ownerClient = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());
        using var outsiderClient = _factory.CreateAuthenticatedClient(ObjectId.GenerateNewId());
        var group = await GroupApiHelpers.CreateGroupAsync(ownerClient, "Trip");

        var response = await outsiderClient.PostAsJsonAsync(
            $"/groups/{group.Id()}/expenses",
            new
            {
                title = "Dinner",
                amount = 3000,
                includedMemberIds = new[] { ObjectId.GenerateNewId().ToString() },
            });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithIncludedUserNotInGroup_Returns400()
    {
        var payer = ObjectId.GenerateNewId();
        using var payerClient = _factory.CreateAuthenticatedClient(payer);
        var group = await GroupApiHelpers.CreateGroupAsync(payerClient, "Trip");

        var response = await payerClient.PostAsJsonAsync(
            $"/groups/{group.Id()}/expenses",
            new
            {
                title = "Dinner",
                amount = 3000,
                includedMemberIds = new[] { payer.ToString(), ObjectId.GenerateNewId().ToString() },
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.5)]
    public async Task Create_WithInvalidAmount_Returns400(double amount)
    {
        var payer = ObjectId.GenerateNewId();
        using var payerClient = _factory.CreateAuthenticatedClient(payer);
        var group = await GroupApiHelpers.CreateGroupAsync(payerClient, "Trip");

        var response = await payerClient.PostAsJsonAsync(
            $"/groups/{group.Id()}/expenses",
            new
            {
                title = "Dinner",
                amount,
                includedMemberIds = new[] { payer.ToString() },
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutIncludingPayer_Returns400()
    {
        var owner = ObjectId.GenerateNewId();
        var other = ObjectId.GenerateNewId();
        using var ownerClient = _factory.CreateAuthenticatedClient(owner);
        using var otherClient = _factory.CreateAuthenticatedClient(other);
        var group = await GroupApiHelpers.CreateGroupAsync(ownerClient, "Trip");
        var inviteCode = await GroupApiHelpers.GetInviteCodeAsync(ownerClient, group.Id());
        await otherClient.PostAsJsonAsync("/groups/join", new { inviteCode });

        var response = await ownerClient.PostAsJsonAsync(
            $"/groups/{group.Id()}/expenses",
            new
            {
                title = "Dinner",
                amount = 3000,
                includedMemberIds = new[] { other.ToString() },
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutIncludedMembers_Returns400()
    {
        var payer = ObjectId.GenerateNewId();
        using var payerClient = _factory.CreateAuthenticatedClient(payer);
        var group = await GroupApiHelpers.CreateGroupAsync(payerClient, "Trip");

        var response = await payerClient.PostAsJsonAsync(
            $"/groups/{group.Id()}/expenses",
            new
            {
                title = "Dinner",
                amount = 3000,
                includedMemberIds = Array.Empty<string>(),
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithBlankTitle_Returns400()
    {
        var payer = ObjectId.GenerateNewId();
        using var payerClient = _factory.CreateAuthenticatedClient(payer);
        var group = await GroupApiHelpers.CreateGroupAsync(payerClient, "Trip");

        var response = await payerClient.PostAsJsonAsync(
            $"/groups/{group.Id()}/expenses",
            new
            {
                title = "   ",
                amount = 3000,
                includedMemberIds = new[] { payer.ToString() },
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithoutToken_Returns401()
    {
        using var anonymous = _factory.CreateClient();

        var response = await anonymous.PostAsJsonAsync(
            $"/groups/{ObjectId.GenerateNewId()}/expenses",
            new
            {
                title = "Dinner",
                amount = 3000,
                includedMemberIds = new[] { ObjectId.GenerateNewId().ToString() },
            });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_OnUnknownOrMalformedGroup_Returns404()
    {
        var payer = ObjectId.GenerateNewId();
        using var payerClient = _factory.CreateAuthenticatedClient(payer);

        var payload = new
        {
            title = "Dinner",
            amount = 3000,
            includedMemberIds = new[] { payer.ToString() },
        };

        var unknown = await payerClient.PostAsJsonAsync(
            $"/groups/{ObjectId.GenerateNewId()}/expenses",
            payload);
        var malformed = await payerClient.PostAsJsonAsync("/groups/not-an-object-id/expenses", payload);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
    }

    private static DateTime TruncateToMilliseconds(DateTime value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMillisecond));
}
