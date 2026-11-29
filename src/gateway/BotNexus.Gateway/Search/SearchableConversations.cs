using BotNexus.Gateway.Abstractions.Agents;
using BotNexus.Gateway.Abstractions.Conversations;
using BotNexus.Gateway.Abstractions.Extensions;
using BotNexus.Gateway.Abstractions.Models;

namespace BotNexus.Gateway.Search;

/// <summary>The conversations any content search may draw from, for a given caller scope.</summary>
public static class SearchableConversations
{
    /// <summary>Lists in-scope conversations, excluding internal-hidden ones for every caller.</summary>
    public static async Task<IReadOnlyList<Conversation>> ListAsync(
        IConversationStore store, SearchScope scope, CancellationToken cancellationToken,
        IAgentRegistry? registry)
    {
        var conversations = new List<Conversation>();
        if (scope.IsAll)
            conversations.AddRange(await store.ListAsync(null, cancellationToken).ConfigureAwait(false));
        else
        {
            // No registry means a restricted scope cannot be resolved: return nothing.
            if (scope.Agents.Count == 0 || registry is null)
                return [];
            // Store partitions are case-sensitive; resolve authorized IDs to registered spelling
            // without enumerating unauthorized conversation partitions.
            foreach (var agent in registry.GetAll().Where(descriptor => scope.Allows(descriptor.AgentId))
                .Select(descriptor => descriptor.AgentId).Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                conversations.AddRange(await store.ListAsync(agent, cancellationToken).ConfigureAwait(false));
            }
        }

        return conversations.Where(conversation => scope.Allows(conversation.AgentId)
                && conversation.Visibility != ConversationVisibility.InternalHidden)
            .DistinctBy(conversation => conversation.ConversationId).ToArray();
    }
}
