using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BudgetApp.Application.Interfaces;
using BudgetApp.Application.Services;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BudgetApp.Tests.Api;

public class ApiFeedbackTests
{
    private static readonly string[] SecretFields = ["submittedByUserId", "apiKeyId", "adminNote"];

    [Theory]
    [InlineData("FeatureRequest", "Agent")]
    [InlineData("Bug", "User")]
    [InlineData("Complaint", "Agent")]
    [InlineData("Other", "User")]
    public async Task Create_AcceptsEachTypeAndSource(string type, string source)
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-" + type);
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var response = await client.PostAsJsonAsync("/api/v1/feedback", new
        {
            type,
            source,
            title = type + " from " + source,
            description = "Please look at this.",
            severity = "Low",
            context = "GET /api/v1/me",
            agentName = "tester"
        });
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.EndsWith("/api/v1/feedback/" + CreatedId(text), response.Headers.Location?.ToString());
        using var json = JsonDocument.Parse(text);
        Assert.Equal(type, json.RootElement.GetProperty("type").GetString());
        Assert.Equal(source, json.RootElement.GetProperty("source").GetString());
        Assert.Equal("New", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(user.WorkspaceId, json.RootElement.GetProperty("workspaceId").GetInt32());
        AssertNoSecretFields(json.RootElement);
    }

    [Fact]
    public async Task Create_RequiresAKey_AndStoresTheKeyAndOwnerWithoutReturningThem()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-owner");
        using var anonymous = ApiTestUsers.Client(factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/v1/feedback", Body())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/feedback")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/feedback/1")).StatusCode);

        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var response = await client.PostAsJsonAsync("/api/v1/feedback", Body(title: "  Trim me  ", description: "  Details.  "));
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(text);
        Assert.Equal("Trim me", json.RootElement.GetProperty("title").GetString());
        Assert.Equal("Details.", json.RootElement.GetProperty("description").GetString());
        AssertNoSecretFields(json.RootElement);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var row = await db.FeedbackItems.IgnoreQueryFilters().SingleAsync();
        var key = await db.ApiKeys.SingleAsync();
        Assert.Equal(user.UserId, row.SubmittedByUserId);
        Assert.Equal(key.Id, row.ApiKeyId);
        Assert.Null(row.AdminNote);
        Assert.Equal("New", row.Status);
    }

    [Fact]
    public async Task Create_IgnoresStatusAndAdminFieldsInTheBody()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-ignore");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var response = await client.PostAsJsonAsync("/api/v1/feedback", new
        {
            type = "Bug",
            source = "Agent",
            title = "Cannot set status",
            description = "The body also sends admin fields.",
            status = "Done",
            adminNote = "nope",
            submittedByUserId = "hacker",
            apiKeyId = 999
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("New", json.RootElement.GetProperty("status").GetString());
        AssertNoSecretFields(json.RootElement);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var row = await db.FeedbackItems.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("New", row.Status);
        Assert.Null(row.AdminNote);
        Assert.Equal(user.UserId, row.SubmittedByUserId);
        Assert.NotEqual(999, row.ApiKeyId);
    }

    [Theory]
    [InlineData("type", "Question")]
    [InlineData("source", "")]
    [InlineData("severity", "Urgent")]
    public async Task Create_RejectsBadEnums(string field, string value)
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-enum-" + field);
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var body = new Dictionary<string, string?>
        {
            ["type"] = "Bug",
            ["source"] = "Agent",
            ["title"] = "Bad field",
            ["description"] = "Nope."
        };
        body[field] = value;

        var response = await client.PostAsJsonAsync("/api/v1/feedback", body);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, text, StringComparison.OrdinalIgnoreCase);
        await AssertNothingStored(factory);
    }

    [Fact]
    public async Task Create_RejectsMissingAndTooLongText()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-length");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);

        var missing = await client.PostAsJsonAsync("/api/v1/feedback", new { type = "Bug", source = "Agent", description = "No title." });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("title", await missing.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var longTitle = await client.PostAsJsonAsync("/api/v1/feedback", Body(title: new string('a', 151)));
        Assert.Equal(HttpStatusCode.BadRequest, longTitle.StatusCode);

        var longDescription = await client.PostAsJsonAsync("/api/v1/feedback", Body(description: new string('b', 4001)));
        Assert.Equal(HttpStatusCode.BadRequest, longDescription.StatusCode);

        var longContext = await client.PostAsJsonAsync("/api/v1/feedback", Body(context: new string('c', 1001)));
        Assert.Equal(HttpStatusCode.BadRequest, longContext.StatusCode);
        await AssertNothingStored(factory);
    }

    [Fact]
    public async Task Create_RejectsSecretLookingTextAndDoesNotEchoIt()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-secret");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var secret = ApiKeySecrets.GeneratePlaintext();

        var inTitle = await client.PostAsJsonAsync("/api/v1/feedback", Body(title: "leaked " + secret));
        var titleBody = await inTitle.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, inTitle.StatusCode);
        Assert.DoesNotContain(secret, titleBody);
        Assert.Contains("Title", titleBody);

        var inDescription = await client.PostAsJsonAsync("/api/v1/feedback", Body(description: "leaked " + secret));
        var descriptionBody = await inDescription.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, inDescription.StatusCode);
        Assert.DoesNotContain(secret, descriptionBody);

        var prefix = secret[..ApiKeySecrets.DisplayPrefixLength];
        var allowed = await client.PostAsJsonAsync("/api/v1/feedback", Body(title: "display " + prefix));
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        var rows = await db.FeedbackItems.IgnoreQueryFilters().ToListAsync();
        Assert.DoesNotContain(rows, row => row.Title.Contains(secret, StringComparison.Ordinal) || row.Description.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Duplicate_Returns409WithTheExistingId()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-dup");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var first = await client.PostAsJsonAsync("/api/v1/feedback", Body());
        var firstText = await first.Content.ReadAsStringAsync();
        var id = CreatedId(firstText);

        var second = await client.PostAsJsonAsync("/api/v1/feedback", Body());
        var secondText = await second.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("id " + id, secondText);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        Assert.Equal(1, await db.FeedbackItems.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task ListAndGet_FilterStatus_AndStayInsideTheWorkspace()
    {
        using var factory = new BudgetApiFactory();
        var alice = await ApiTestUsers.SeedAsync(factory, "alice-feedback");
        var bob = await ApiTestUsers.SeedAsync(factory, "bob-feedback");
        using var aliceClient = ApiTestUsers.Client(factory, alice.ApiKey);
        using var bobClient = ApiTestUsers.Client(factory, bob.ApiKey);

        var first = await ApiTestUsers.PostAsync<FeedbackResponse>(aliceClient, "/api/v1/feedback", Body(title: "First"));
        var second = await ApiTestUsers.PostAsync<FeedbackResponse>(aliceClient, "/api/v1/feedback", Body(title: "Second"));
        await ApiTestUsers.PostAsync<FeedbackResponse>(bobClient, "/api/v1/feedback", Body(title: "Bob"));

        var newest = await aliceClient.GetFromJsonAsync<List<FeedbackResponse>>("/api/v1/feedback?limit=1", ApiTestUsers.Json);
        Assert.Equal(second.Id, Assert.Single(newest!).Id);
        var older = await aliceClient.GetFromJsonAsync<List<FeedbackResponse>>("/api/v1/feedback?limit=1&offset=1", ApiTestUsers.Json);
        Assert.Equal(first.Id, Assert.Single(older!).Id);

        await MarkDone(factory, alice, second.Id);

        var done = await aliceClient.GetFromJsonAsync<List<FeedbackResponse>>("/api/v1/feedback?status=done", ApiTestUsers.Json);
        Assert.Equal("Done", Assert.Single(done!).Status);
        var doneText = await (await aliceClient.GetAsync("/api/v1/feedback?status=Done")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("adminNote", doneText);
        Assert.DoesNotContain("internal note", doneText);

        var one = await aliceClient.GetAsync($"/api/v1/feedback/{second.Id}");
        var oneText = await one.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        using (var json = JsonDocument.Parse(oneText))
            AssertNoSecretFields(json.RootElement);

        var bobList = await bobClient.GetFromJsonAsync<List<FeedbackResponse>>("/api/v1/feedback", ApiTestUsers.Json);
        Assert.DoesNotContain(bobList!, item => item.Id == first.Id || item.Id == second.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await bobClient.GetAsync($"/api/v1/feedback/{first.Id}")).StatusCode);

        var badStatus = await aliceClient.GetAsync("/api/v1/feedback?status=Nope");
        Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);
        Assert.Contains("status", await badStatus.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.BadRequest, (await aliceClient.GetAsync("/api/v1/feedback?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await aliceClient.GetAsync("/api/v1/feedback?limit=201")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await aliceClient.GetAsync("/api/v1/feedback?offset=-1")).StatusCode);
    }

    [Fact]
    public async Task HourCap_Returns429()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-hour");
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        for (var i = 0; i < FeedbackService.MaxPerHour; i++)
        {
            var created = await client.PostAsJsonAsync("/api/v1/feedback", Body(title: "Hour " + i));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var blocked = await client.PostAsJsonAsync("/api/v1/feedback", Body(title: "Hour overflow"));
        var text = await blocked.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("20", text);
        Assert.Contains("200", text);
    }

    [Fact]
    public async Task DayCap_Returns429()
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-day");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
            var created = DateTime.UtcNow.AddHours(-2);
            for (var i = 0; i < FeedbackService.MaxPerDay; i++)
            {
                db.FeedbackItems.Add(new FeedbackItem
                {
                    WorkspaceId = user.WorkspaceId,
                    Type = "Other",
                    Source = "Agent",
                    Title = "day " + i,
                    Description = "seeded",
                    Status = "New",
                    CreatedUtc = created,
                    UpdatedUtc = created
                });
            }

            await db.SaveChangesAsync();
        }

        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var blocked = await client.PostAsJsonAsync("/api/v1/feedback", Body(title: "Day overflow"));
        var text = await blocked.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("24", text);
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task StatusCannotBeChangedThroughTheApi(string method)
    {
        using var factory = new BudgetApiFactory();
        var user = await ApiTestUsers.SeedAsync(factory, "feedback-nomutate-" + method);
        using var client = ApiTestUsers.Client(factory, user.ApiKey);
        var created = await ApiTestUsers.PostAsync<FeedbackResponse>(client, "/api/v1/feedback", Body());
        var http = new HttpMethod(method);

        foreach (var url in new[] { "/api/v1/feedback", "/api/v1/feedback/" + created.Id })
        {
            var response = await client.SendAsync(new HttpRequestMessage(http, url)
            {
                Content = JsonContent.Create(new { status = "Done", adminNote = "no" })
            });
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                url + " " + method + " returned " + (int)response.StatusCode);
        }

        var still = await client.GetFromJsonAsync<FeedbackResponse>($"/api/v1/feedback/{created.Id}", ApiTestUsers.Json);
        Assert.Equal("New", still!.Status);
    }

    private static async Task MarkDone(BudgetApiFactory factory, ApiUser user, int id)
    {
        using var scope = factory.Services.CreateScope();
        var workspace = scope.ServiceProvider.GetRequiredService<IWorkspaceContext>();
        workspace.Set(user.WorkspaceId, user.UserId, isSystemAdmin: true, isWorkspaceOwner: true);
        var service = scope.ServiceProvider.GetRequiredService<IFeedbackService>();
        await service.UpdateForAdminAsync(id, "Done", "internal note");
    }

    private static async Task AssertNothingStored(BudgetApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
        Assert.Empty(await db.FeedbackItems.IgnoreQueryFilters().ToListAsync());
    }

    private static void AssertNoSecretFields(JsonElement item)
    {
        var names = item.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var field in SecretFields)
            Assert.DoesNotContain(field, names);
    }

    private static int CreatedId(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("id").GetInt32();
    }

    private static object Body(
        string title = "Bill went up",
        string description = "The bill went up.",
        string? context = null) => new
    {
        type = "Bug",
        source = "Agent",
        title,
        description,
        context
    };

    private sealed class FeedbackResponse
    {
        public int Id { get; set; }
        public string? Title { get; set; }
        public string? Status { get; set; }
    }
}
