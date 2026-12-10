namespace BotNexus.Gateway.Context;

/// <summary>
/// States what this agent is for, from its operator-configured persona.
/// </summary>
/// <remarks>
/// <para>
/// Each member renders only when it carries text, so a half-filled persona produces a shorter
/// block rather than empty headings. Boundaries get their own labelled line rather than being
/// appended to the description: "what it must not do" is the part most likely to be skimmed
/// past when buried in prose, and it is the part where skimming costs most.
/// </para>
/// <para>
/// PRECEDENCE, stated explicitly because the plan that introduced the persona asked for it to be
/// decided rather than left to fall out of ordering. The persona is the first block of the Agent
/// zone (order 5), and the agent's own authored prompt files follow it (<see cref="AgentContextSection"/>,
/// order 180). So where the two disagree, the hand-written prompt file is the later and more
/// specific instruction and it wins. That is the right way round: the persona is three fields an
/// operator can change in seconds from a drawer, while a prompt file is something someone sat
/// down and wrote. A quick edit must not silently override it.
/// </para>
/// <para>
/// The platform Core and Safety blocks sit in an earlier zone and so precede the persona. The
/// persona states who the agent is; it does not outrank them.
/// </para>
/// </remarks>
public sealed class PersonaSection() : ContextSection(
    "persona", "Agent persona", 5, ContextPlacement.Agent, "persona",
    owner: "agent-owner", scope: ContextScope.Agent)
{
    /// <inheritdoc/>
    protected override bool IsEligible(ContextResolutionContext context) =>
        GetGatewayData(context).Parameters.Persona?.HasAny == true;

    /// <inheritdoc/>
    protected override IReadOnlyList<string?> Source(ContextResolutionContext context)
    {
        var persona = GetGatewayData(context).Parameters.Persona;
        return [persona?.Name, persona?.Responsibility, persona?.Description, persona?.Boundaries];
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> Build(ContextResolutionContext context) =>
        Render(GetGatewayData(context).Parameters.Persona);

    /// <summary>Renders the persona block from resolved caller inputs; empty when there is nothing to say.</summary>
    public static IReadOnlyList<string> Render(AgentPersona? persona)
    {
        if (persona is null)
            return [];

        var lines = new List<string> { "## Who you are" };

        if (!string.IsNullOrWhiteSpace(persona.Name))
            lines.Add($"You are {persona.Name.Trim()}.");

        if (!string.IsNullOrWhiteSpace(persona.Responsibility))
            lines.Add($"You own: {persona.Responsibility.Trim()}");

        if (!string.IsNullOrWhiteSpace(persona.Description))
        {
            lines.Add(string.Empty);
            lines.Add(persona.Description.Trim());
        }

        if (!string.IsNullOrWhiteSpace(persona.Boundaries))
        {
            lines.Add(string.Empty);
            lines.Add("Stay inside these limits:");
            lines.Add(persona.Boundaries.Trim());
        }

        lines.Add(string.Empty);
        return lines;
    }
}
