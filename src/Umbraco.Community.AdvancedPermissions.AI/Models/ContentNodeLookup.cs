namespace Umbraco.Community.AdvancedPermissions.AI.Models;

/// <summary>
/// One content node that matches a name the editor gave, with enough context for the editor to tell
/// same-named pages apart.
/// </summary>
/// <param name="Name">The node's name as shown in the content tree.</param>
/// <param name="Location">The pages it sits under, e.g. "Home / News", or "Content root".</param>
/// <param name="NodeKey">The node's key, to pass back as <c>nodeKey</c> once the editor has chosen.</param>
public sealed record ContentNodeCandidate(string Name, string Location, Guid NodeKey);

/// <summary>
/// Returned instead of an access answer when a page name does not identify exactly one content node:
/// several nodes share the name, or none has it but some have a similar one. The model must ask the editor
/// which one they mean rather than pick one itself.
/// </summary>
/// <param name="Message">What happened and what to do next.</param>
/// <param name="Candidates">The matching nodes, at most <see cref="MaxCandidates"/>.</param>
public sealed record ContentNodeCandidates(string Message, IReadOnlyList<ContentNodeCandidate> Candidates)
{
    /// <summary>The most candidates ever listed, so a vague name cannot flood the conversation.</summary>
    public const int MaxCandidates = 10;
}

/// <summary>
/// The outcome of looking a content node up by name. Exactly one field is set: the node's key when the
/// name identifies one node, the candidates to choose from, or an error.
/// </summary>
/// <param name="NodeKey">The node the name identifies.</param>
/// <param name="Candidates">The nodes to choose from when the name is ambiguous or only similar.</param>
/// <param name="Error">Why nothing was found.</param>
internal sealed record ContentNodeLookup(Guid? NodeKey, ContentNodeCandidates? Candidates, string? Error);
