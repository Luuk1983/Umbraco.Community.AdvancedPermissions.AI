using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// Finds a backoffice user by the name, username or email an editor uses for them, so "why can't Rita
/// update this?" needs no user key (found in the 2026-12-07 live test, where the copilot asked for one).
/// </summary>
/// <remarks>
/// <para>
/// An exact name, username or email (ignoring case and surrounding spaces) wins. Several exact matches —
/// two users called "Rita" — or no exact match but similar names, come back as candidates for the editor
/// to choose from, never the first match.
/// </para>
/// <para>
/// Looking a user up is a lookup of someone else, so it is refused without access to the Users section,
/// with the same refusal as the explain tools. The search runs as the asker, through Umbraco's own user
/// filter, so it finds only the users the Users section would show them (only administrators see
/// administrators).
/// </para>
/// </remarks>
internal interface IUserNameResolver
{
    /// <summary>Looks a user up by name, username or email.</summary>
    /// <param name="nameOrEmail">The name, username or email the editor used.</param>
    /// <returns>The user's key, the candidates to choose from, or an error.</returns>
    Task<UserLookup> ResolveAsync(string nameOrEmail);
}
