namespace Umbraco.Community.AdvancedPermissions.AI.Models;

/// <summary>
/// One backoffice user who matches the name, username or email the editor gave, with enough context for
/// the editor to tell two people with the same name apart.
/// </summary>
/// <param name="Name">The user's name as shown in the Users section.</param>
/// <param name="Username">The user's login name.</param>
/// <param name="Email">The user's email address.</param>
/// <param name="UserKey">The user's key, to pass back as <c>userKey</c> once the editor has chosen.</param>
public sealed record UserCandidate(string Name, string Username, string Email, Guid UserKey);

/// <summary>
/// Returned instead of an access answer when a name, username or email does not identify exactly one
/// user: several users match it exactly, or none does but some have a similar name. The model must ask
/// the editor which person they mean rather than pick one itself.
/// </summary>
/// <param name="Message">What happened and what to do next.</param>
/// <param name="Candidates">The matching users, at most <see cref="MaxCandidates"/>.</param>
public sealed record UserCandidates(string Message, IReadOnlyList<UserCandidate> Candidates)
{
    /// <summary>The most candidates ever listed, so a vague name cannot flood the conversation.</summary>
    public const int MaxCandidates = 10;
}

/// <summary>
/// The outcome of looking a user up by name, username or email. Exactly one field is set: the user's key
/// when the text identifies one user, the candidates to choose from, or an error.
/// </summary>
/// <param name="UserKey">The user the text identifies.</param>
/// <param name="Candidates">The users to choose from when the text is ambiguous or only similar.</param>
/// <param name="Error">Why nothing was found, or why the lookup was refused.</param>
internal sealed record UserLookup(Guid? UserKey, UserCandidates? Candidates, string? Error);
