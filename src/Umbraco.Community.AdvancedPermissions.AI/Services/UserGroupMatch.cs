namespace Umbraco.Community.AdvancedPermissions.AI.Services;

/// <summary>
/// The outcome of resolving what the model passed as a user group (see <see cref="UserGroupDirectory.Resolve"/>).
/// </summary>
/// <param name="Alias">The real user group alias (or <c>$everyone</c>), or <see langword="null"/> when there is no such group.</param>
/// <param name="Error">An editor-facing refusal naming the real user groups, set only when <see cref="Alias"/> is <see langword="null"/>.</param>
internal sealed record UserGroupMatch(string? Alias, string? Error);
