using System.Text.Json;
using BotNexus.Domain.Primitives;
using BotNexus.Gateway.Abstractions.Agents;
using BotNexus.Gateway.Abstractions.Models;
using BotNexus.Gateway.Abstractions.Security;
using BotNexus.Gateway.Api;
using BotNexus.Gateway.Api.Controllers;
using BotNexus.Gateway.Conversations;
using BotNexus.Gateway.Sessions;
using BotNexus.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace BotNexus.Gateway.Tests;

/// <summary>
/// <c>GET /api/conversations/search</c> returns message text, so it must apply the same caller
/// scope and hidden-record rules as unified search (sytone/botnexus#4741) - and apply them before
/// the result limit, so records a caller may not see cannot crowd out the ones they may.
/// </summary>
public sealed class ConversationContentSearchScopeTests : IDisposable
{
    private readonly string _directoryPath = Path.Combine(
        AppContext.BaseDirectory, "ConversationContentSearchScopeTests", Guid.NewGuid().ToString("N"));
    private readonly SqliteConversationStore _conversations;
    private readonly SqliteSessionStore _sessions;
    private readonly IAgentRegistry _registry = Substitute.For<IAgentRegistry>();

    public ConversationContentSearchScopeTests()
    {
        Directory.CreateDirectory(_directoryPath);
        _conversations = new SqliteConversationStore(
            $"Data Source={Path.Combine(_directoryPath, "conversations.db")};Pooling=False",
            NullLogger<SqliteConversationStore>.Instance);
        _sessions = new SqliteSessionStore(
            $"Data Source={Path.Combine(_directoryPath, "sessions.db")};Pooling=False",
            NullLogger<SqliteSessionStore>.Instance,
            _conversations);
        _registry.GetAll().Returns(new[] { Descriptor("allowed-agent"), Descriptor("other-agent") });
    }

    public void Dispose()
    {
        SqlitePoolCleanup.ClearPoolsUnder(_directoryPath);
        if (Directory.Exists(_directoryPath))
            Directory.Delete(_directoryPath, recursive: true);
    }

    [Fact]
    public async Task Restricted_caller_sees_only_allowed_agents()
    {
        var mine = await SeedAsync("allowed-agent", "the shared needle");
        await SeedAsync("other-agent", "the shared needle");

        var found = await SearchAsync(Restricted("allowed-agent"), "needle");

        found.ShouldBe([mine]);
    }

    [Fact]
    public async Task Denied_matches_do_not_consume_the_result_limit()
    {
        // The store is asked for limit * 5 messages. More denied matches than that, ranked higher,
        // would leave nothing for the caller if filtering happened after the limit.
        for (var i = 0; i < 12; i++)
            await SeedAsync("other-agent", "needle needle needle");
        var mine = await SeedAsync("allowed-agent", "one needle buried in a much longer sentence about other things");

        var found = await SearchAsync(Restricted("allowed-agent"), "needle", limit: 1);

        found.ShouldBe([mine]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Internal_hidden_conversations_are_never_returned(bool isAdmin)
    {
        var visible = await SeedAsync("allowed-agent", "needle in the open");
        var readOnly = await SeedAsync("allowed-agent", "needle read only", ConversationVisibility.InspectableReadOnly);
        await SeedAsync("allowed-agent", "needle in bookkeeping", ConversationVisibility.InternalHidden);

        var found = await SearchAsync(isAdmin ? Admin() : Restricted("allowed-agent"), "needle");

        found.ShouldBe([visible, readOnly], ignoreOrder: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unrestricted_and_admin_callers_search_every_agent(bool isAdmin)
    {
        var first = await SeedAsync("allowed-agent", "needle");
        var second = await SeedAsync("other-agent", "needle");

        var found = await SearchAsync(isAdmin ? Admin() : Caller(isAdmin: false), "needle");

        found.ShouldBe([first, second], ignoreOrder: true);
    }

    [Fact]
    public async Task Agent_selector_narrows_the_scope()
    {
        var first = await SeedAsync("allowed-agent", "needle");
        await SeedAsync("other-agent", "needle");

        var found = await SearchAsync(Admin(), "needle", queryString: "?agentId=allowed-agent");

        found.ShouldBe([first]);
    }

    [Theory]
    [InlineData("?agentId=other-agent")]
    [InlineData("?agent=other-agent")]
    [InlineData("?agent=allowed-agent&agentId=other-agent")]
    [InlineData("?agentId=")]
    [InlineData("?agentId=allowed-agent&agentId=other-agent")]
    public async Task Agent_selector_cannot_widen_the_scope(string queryString)
    {
        await SeedAsync("allowed-agent", "needle");
        await SeedAsync("other-agent", "needle");

        var result = await Controller(Restricted("allowed-agent"), queryString).Search("needle", 20, CancellationToken.None);

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task Request_without_a_caller_identity_is_refused()
    {
        await SeedAsync("allowed-agent", "needle");

        var result = await Controller(caller: null).Search("needle", 20, CancellationToken.None);

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
    }

    private async Task<string> SeedAsync(
        string agentId, string content, ConversationVisibility visibility = ConversationVisibility.UserFacing)
    {
        var conversation = new Conversation
        {
            ConversationId = ConversationId.Create(),
            AgentId = AgentId.From(agentId),
            Title = "seeded",
            Visibility = visibility
        };
        await _conversations.CreateAsync(conversation);
        var session = new GatewaySession
        {
            SessionId = SessionId.From(Guid.NewGuid().ToString("N")),
            AgentId = AgentId.From(agentId),
            ConversationId = conversation.ConversationId,
            Status = SessionStatus.Active,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        session.AddEntry(new SessionEntry { Role = MessageRole.User, Content = content });
        await _sessions.SaveAsync(session, CancellationToken.None);
        return conversation.ConversationId.Value;
    }

    private async Task<string[]> SearchAsync(
        GatewayCallerIdentity caller, string query, int limit = 20, string queryString = "")
    {
        var result = await Controller(caller, queryString).Search(query, limit, CancellationToken.None);
        var body = JsonSerializer.SerializeToElement(result.ShouldBeOfType<OkObjectResult>().Value);
        return body.GetProperty("results").EnumerateArray()
            .Select(row => row.GetProperty("conversationId").GetString()!)
            .ToArray();
    }

    private ConversationsController Controller(GatewayCallerIdentity? caller, string queryString = "")
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString(queryString);
        if (caller is not null)
            context.Items[GatewayAuthHttpContext.CallerIdentityItemKey] = caller;
        return new ConversationsController(_conversations, _sessions, agentRegistry: _registry)
        {
            ControllerContext = new ControllerContext { HttpContext = context }
        };
    }

    private static GatewayCallerIdentity Admin() => Caller(isAdmin: true);

    private static GatewayCallerIdentity Restricted(params string[] agents) => Caller(isAdmin: false, agents);

    private static GatewayCallerIdentity Caller(bool isAdmin, params string[] agents) =>
        new() { CallerId = "caller", IsAdmin = isAdmin, AllowedAgents = agents };

    private static AgentDescriptor Descriptor(string agentId) => new()
    {
        AgentId = AgentId.From(agentId),
        DisplayName = agentId,
        ModelId = "test-model",
        ApiProvider = "test-provider"
    };
}
