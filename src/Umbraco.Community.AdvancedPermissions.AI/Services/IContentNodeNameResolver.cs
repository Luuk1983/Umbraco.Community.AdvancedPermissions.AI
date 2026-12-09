using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Finds a content node by the name an editor uses for it. Away from a document (on a dashboard, in another
/// section) the copilot has no node key; without this it asked the editor for a GUID, which editors do not
/// know (found in the 2026-12-07 live test: "Why can't Rita update Blog?").
/// </summary>
/// <remarks>
/// <para>
/// An exact name (ignoring case and surrounding spaces) wins. Several exact matches, or no exact match but
/// similar names, come back as candidates for the editor to choose from — never a guess, because an answer
/// about the wrong page is worse than a question.
/// </para>
/// <para>
/// Nodes in the recycle bin are never matched. Someone without access to the Users section may only ask
/// about their own access, and only finds the nodes their content start nodes let them see (including the
/// nodes above a start node, which Umbraco shows for browsing): a name search must not reveal pages Umbraco
/// hides from them.
/// </para>
/// </remarks>
internal interface IContentNodeNameResolver
{
    /// <summary>Looks a content node up by name.</summary>
    /// <param name="name">The name the editor used.</param>
    /// <returns>The node's key, the candidates to choose from, or an error.</returns>
    Task<ContentNodeLookup> ResolveAsync(string name);
}
