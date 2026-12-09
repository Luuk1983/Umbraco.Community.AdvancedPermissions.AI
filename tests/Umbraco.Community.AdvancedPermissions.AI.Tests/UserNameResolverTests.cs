using NSubstitute;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.OperationStatus;
using Umbraco.Community.AdvancedPermissions.AI.Models;
using Umbraco.Community.AdvancedPermissions.AI.Services;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Unit tests for <see cref="UserNameResolver"/>. "Why can't Rita update Blog?" named a person, not a key;
/// the resolver turns a name, username or email into the user's key, never picks between two people, and
/// never lets someone without the Users section discover other users.
/// </summary>
public sealed class UserNameResolverTests
{
    /// <summary>The mocked Umbraco user service.</summary>
    private readonly IUserService _userService = Substitute.For<IUserService>();

    /// <summary>The lookup guard; the asker has Users-section access unless a test says otherwise.</summary>
    private readonly IPermissionLookupGuard _lookupGuard = TestGuards.AllowAll();

    /// <summary>The mocked backoffice security accessor.</summary>
    private readonly IBackOfficeSecurityAccessor _securityAccessor = Substitute.For<IBackOfficeSecurityAccessor>();

    /// <summary>The asker's key.</summary>
    private readonly Guid _asker = Guid.NewGuid();

    /// <summary>Registers the asker; the user filter finds nobody until a test says otherwise.</summary>
    public UserNameResolverTests()
    {
        var asker = Substitute.For<IUser>();
        asker.Key.Returns(_asker);
        var security = Substitute.For<IBackOfficeSecurity>();
        security.CurrentUser.Returns(asker);
        _securityAccessor.BackOfficeSecurity.Returns(security);

        FilterFinds(Arg.Any<UserFilter>());
    }

    /// <summary>Builds a user.</summary>
    /// <param name="name">The display name.</param>
    /// <param name="username">The login name.</param>
    /// <param name="email">The email address.</param>
    /// <returns>The substitute user.</returns>
    private static IUser User(string name, string username, string email)
    {
        var user = Substitute.For<IUser>();
        user.Key.Returns(Guid.NewGuid());
        user.Name.Returns(name);
        user.Username.Returns(username);
        user.Email.Returns(email);
        return user;
    }

    /// <summary>
    /// Makes Umbraco's user filter, run as the asker with the given text, find the given users. The text is
    /// matched ignoring case, as the database does.
    /// </summary>
    /// <param name="text">The text filtered on.</param>
    /// <param name="found">What the filter finds.</param>
    private void FilterFinds(string text, params IUser[] found) =>
        FilterFinds(Arg.Is<UserFilter>(f => f.NameFilters != null && f.NameFilters.Contains(text, StringComparer.OrdinalIgnoreCase)), found);

    /// <summary>Makes Umbraco's user filter, run as the asker with a matching filter, find the given users.</summary>
    /// <param name="filter">The argument matcher for the filter.</param>
    /// <param name="found">What the filter finds.</param>
    private void FilterFinds(UserFilter filter, params IUser[] found) =>
        _userService
            .FilterAsync(_asker, filter, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<UserOrder>(), Arg.Any<Direction>())
            .Returns(Attempt.SucceedWithStatus(UserOperationStatus.Success, new PagedModel<IUser>(found.Length, found)));

    /// <summary>Builds the resolver under test.</summary>
    /// <returns>The resolver.</returns>
    private UserNameResolver CreateResolver() => new(_userService, _lookupGuard, _securityAccessor);

    /// <summary>A user's name, matched exactly ignoring case and spaces, resolves to their key.</summary>
    [Fact]
    public async Task ByName_OneExactMatch_ReturnsTheKey()
    {
        var rita = User("Rita Jansen", "rita", "rita@example.com");
        FilterFinds("Rita Jansen", rita);

        var lookup = await CreateResolver().ResolveAsync("  rita jansen ");

        Assert.Equal(rita.Key, lookup.UserKey);
        Assert.Null(lookup.Candidates);
        Assert.Null(lookup.Error);
    }

    /// <summary>A username resolves to the user.</summary>
    [Fact]
    public async Task ByUsername_ReturnsTheKey()
    {
        var rita = User("Rita Jansen", "rjansen", "rita@example.com");
        FilterFinds("rjansen", rita);

        Assert.Equal(rita.Key, (await CreateResolver().ResolveAsync("RJansen")).UserKey);
    }

    /// <summary>
    /// An email resolves to the user, also when it is not their username — Umbraco's user filter matches
    /// names and usernames only, so the email is looked up on its own.
    /// </summary>
    [Fact]
    public async Task ByEmail_ReturnsTheKey()
    {
        var rita = User("Rita Jansen", "rjansen", "rita@example.com");
        _userService.GetByEmail("rita@example.com").Returns(rita);
        FilterFinds("rjansen", rita);

        Assert.Equal(rita.Key, (await CreateResolver().ResolveAsync("rita@example.com")).UserKey);
    }

    /// <summary>An email whose username is the email is found by the filter directly.</summary>
    [Fact]
    public async Task ByEmail_AsUsername_ReturnsTheKey()
    {
        var rita = User("Rita Jansen", "rita@example.com", "rita@example.com");
        FilterFinds("rita@example.com", rita);

        Assert.Equal(rita.Key, (await CreateResolver().ResolveAsync("Rita@Example.com")).UserKey);
    }

    /// <summary>
    /// The email lookup does not bypass Umbraco's own visibility rules: a user the Users section would
    /// hide from the asker (only administrators see administrators) is not found by email either.
    /// </summary>
    [Fact]
    public async Task ByEmail_UserHiddenFromAsker_NotFound()
    {
        var admin = User("Site Admin", "admin", "admin@example.com");
        _userService.GetByEmail("admin@example.com").Returns(admin);

        var lookup = await CreateResolver().ResolveAsync("admin@example.com");

        Assert.Null(lookup.UserKey);
        Assert.Null(lookup.Candidates);
        Assert.Equal("There is no user called 'admin@example.com'.", lookup.Error);
    }

    /// <summary>
    /// Two people called Rita are never guessed between: both come back as candidates, with their username
    /// and email so the editor can tell them apart.
    /// </summary>
    [Fact]
    public async Task TwoUsersNamedRita_ReturnCandidates()
    {
        var first = User("Rita", "rita.jansen", "rita.jansen@example.com");
        var second = User("Rita", "rita.devries", "rita.devries@example.com");
        FilterFinds("Rita", first, second);

        var lookup = await CreateResolver().ResolveAsync("Rita");

        Assert.Null(lookup.UserKey);
        Assert.NotNull(lookup.Candidates);
        Assert.StartsWith("Several users are called 'Rita'.", lookup.Candidates.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                new UserCandidate("Rita", "rita.jansen", "rita.jansen@example.com", first.Key),
                new UserCandidate("Rita", "rita.devries", "rita.devries@example.com", second.Key),
            ],
            lookup.Candidates.Candidates);
    }

    /// <summary>
    /// Live check 2026-12-09: "Why can't Rita update Blog?" with only "Rita Restricted" on the site came back
    /// as one candidate to confirm. An editor names a colleague by first name, so one user whose name holds
    /// the asked name as a whole word is that user.
    /// </summary>
    [Fact]
    public async Task FirstName_OneUserHasIt_ReturnsTheKey()
    {
        var rita = User("Rita Jansen", "rjansen", "rita@example.com");
        FilterFinds("Rita", rita);

        var lookup = await CreateResolver().ResolveAsync("rita");

        Assert.Equal(rita.Key, lookup.UserKey);
        Assert.Null(lookup.Candidates);
        Assert.Null(lookup.Error);
    }

    /// <summary>Two users who both have the first name are never guessed between.</summary>
    [Fact]
    public async Task FirstName_TwoUsersHaveIt_ReturnCandidates()
    {
        var jansen = User("Rita Jansen", "rjansen", "rita.jansen@example.com");
        var devries = User("Rita de Vries", "rdevries", "rita.devries@example.com");
        FilterFinds("Rita", jansen, devries);

        var lookup = await CreateResolver().ResolveAsync("Rita");

        Assert.Null(lookup.UserKey);
        Assert.NotNull(lookup.Candidates);
        Assert.StartsWith("Several users have 'Rita' in their name.", lookup.Candidates.Message, StringComparison.Ordinal);
        Assert.Equal([jansen.Key, devries.Key], lookup.Candidates.Candidates.Select(c => c.UserKey));
    }

    /// <summary>
    /// Only a whole word counts: "Margarita" is not "Rita", so the one whole-word match is used and the
    /// partial one does not make it ambiguous.
    /// </summary>
    [Fact]
    public async Task FirstName_PartOfAnotherWord_DoesNotCount()
    {
        var rita = User("Rita Jansen", "rjansen", "rita@example.com");
        var margarita = User("Margarita Smit", "msmit", "margarita@example.com");
        FilterFinds("Rita", margarita, rita);

        Assert.Equal(rita.Key, (await CreateResolver().ResolveAsync("Rita")).UserKey);
    }

    /// <summary>
    /// With no exact and no whole-word match, users with a similar name are offered as candidates — even a
    /// single one is offered, not assumed.
    /// </summary>
    [Fact]
    public async Task SimilarOnly_ReturnCandidates()
    {
        var margarita = User("Margarita Smit", "msmit", "margarita@example.com");
        FilterFinds("Rita", margarita);

        var lookup = await CreateResolver().ResolveAsync("Rita");

        Assert.Null(lookup.UserKey);
        Assert.NotNull(lookup.Candidates);
        Assert.StartsWith("There is no user called 'Rita'.", lookup.Candidates.Message, StringComparison.Ordinal);
        Assert.Equal([margarita.Key], lookup.Candidates.Candidates.Select(c => c.UserKey));
    }

    /// <summary>A vague name never lists more than <see cref="UserCandidates.MaxCandidates"/> users.</summary>
    [Fact]
    public async Task Candidates_AreCapped()
    {
        FilterFinds("an", Enumerable.Range(0, 15).Select(i => User($"Ann {i}", $"ann{i}", $"ann{i}@example.com")).ToArray());

        var lookup = await CreateResolver().ResolveAsync("an");

        Assert.Equal(UserCandidates.MaxCandidates, lookup.Candidates!.Candidates.Count);
    }

    /// <summary>Nobody with that name, username or email is an error.</summary>
    [Fact]
    public async Task NoMatch_ReturnsError()
    {
        var lookup = await CreateResolver().ResolveAsync("Nobody");

        Assert.Null(lookup.UserKey);
        Assert.Null(lookup.Candidates);
        Assert.Equal("There is no user called 'Nobody'.", lookup.Error);
    }

    /// <summary>
    /// Looking a user up is a lookup of someone else: without the Users section it is refused with the
    /// same text as the explain tools, and no user is searched at all.
    /// </summary>
    [Fact]
    public async Task WithoutUsersSection_IsRefused()
    {
        _lookupGuard.CanInspectOthers().Returns(false);
        FilterFinds("Rita", User("Rita", "rita", "rita@example.com"));

        var lookup = await CreateResolver().ResolveAsync("Rita");

        Assert.Null(lookup.UserKey);
        Assert.Null(lookup.Candidates);
        Assert.Equal(PermissionLookupGuard.OtherSubjectRefusal, lookup.Error);
        Assert.Empty(_userService.ReceivedCalls());
    }

    /// <summary>The search runs as the asker, so Umbraco's own rules decide which users they may find.</summary>
    [Fact]
    public async Task Search_RunsAsTheAsker()
    {
        await CreateResolver().ResolveAsync("Rita");

        await _userService.Received().FilterAsync(
            _asker,
            Arg.Is<UserFilter>(f => f.NameFilters != null && f.NameFilters.Contains("Rita")),
            Arg.Any<int>(),
            Arg.Any<int>(),
            Arg.Any<UserOrder>(),
            Arg.Any<Direction>());
    }

    /// <summary>When the asker cannot be determined, nobody is found.</summary>
    [Fact]
    public async Task UnknownAsker_FindsNobody()
    {
        _securityAccessor.BackOfficeSecurity.Returns((IBackOfficeSecurity?)null);

        var lookup = await CreateResolver().ResolveAsync("Rita");

        Assert.Null(lookup.UserKey);
        Assert.Null(lookup.Candidates);
        Assert.Equal("Could not determine the current user.", lookup.Error);
    }
}
