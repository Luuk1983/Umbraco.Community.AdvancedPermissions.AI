using NSubstitute;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Community.AdvancedPermissions.AI.Services;
using Umbraco.Community.AdvancedPermissions.Abstractions.Constants;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Unit tests for <see cref="UserGroupDirectory"/>, the per-call snapshot of the site's user groups.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="UserGroupDirectory.Resolve"/> cases are the ones the former <c>UserGroupNameResolver</c>
/// had, unchanged. The model only ever sees user groups by their display name ("Writers"), so it passes
/// that as the alias; the base package resolves an unknown alias to an empty entry set, which reads as
/// "nothing allows it" — a confidently wrong answer found in the live copilot check. Resolving maps a name
/// or alias to the real alias, and refuses an unknown one.
/// </para>
/// <para>
/// The directory is read once per tool call, so every lookup in that call agrees and the user group
/// service is paged through once rather than once per question asked of it.
/// </para>
/// </remarks>
public sealed class UserGroupDirectoryTests
{
    /// <summary>The mocked user group service holding Writers (alias "writer") and Editors (alias "editor").</summary>
    private readonly IUserGroupService _userGroupService = Substitute.For<IUserGroupService>();

    /// <summary>Registers the two groups.</summary>
    public UserGroupDirectoryTests()
    {
        var page = new PagedModel<IUserGroup>(2, new[] { Group("writer", "Writers"), Group("editor", "Editors") });
        _userGroupService.GetAllAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(page);
    }

    /// <summary>Builds a user group.</summary>
    /// <param name="alias">The alias.</param>
    /// <param name="name">The display name.</param>
    /// <returns>A substitute group.</returns>
    private static IUserGroup Group(string alias, string? name)
    {
        var group = Substitute.For<IUserGroup>();
        group.Alias.Returns(alias);
        group.Name.Returns(name);
        return group;
    }

    /// <summary>Loads the directory under test from the current user group service.</summary>
    /// <returns>The directory.</returns>
    private Task<UserGroupDirectory> LoadAsync() => UserGroupDirectory.LoadAsync(_userGroupService);

    /// <summary>The real alias passes through unchanged.</summary>
    [Fact]
    public async Task Alias_ResolvesToItself()
    {
        var match = (await LoadAsync()).Resolve("writer");

        Assert.Equal("writer", match.Alias);
        Assert.Null(match.Error);
    }

    /// <summary>The display name — what the model actually sends — resolves to the alias.</summary>
    [Fact]
    public async Task DisplayName_ResolvesToAlias()
    {
        Assert.Equal("writer", (await LoadAsync()).Resolve("Writers").Alias);
    }

    /// <summary>Matching ignores case and surrounding whitespace.</summary>
    [Fact]
    public async Task Match_IgnoresCaseAndWhitespace()
    {
        Assert.Equal("editor", (await LoadAsync()).Resolve("  EDITORS ").Alias);
    }

    /// <summary>The All Users group is reachable by its display name, its alias, or "everyone".</summary>
    /// <param name="input">A way of naming the All Users group.</param>
    [Theory]
    [InlineData("All Users")]
    [InlineData("all users")]
    [InlineData("$everyone")]
    [InlineData("everyone")]
    public async Task AllUsers_ResolvesToEveryoneAlias(string input)
    {
        Assert.Equal(AdvancedPermissionsConstants.EveryoneRoleAlias, (await LoadAsync()).Resolve(input).Alias);
    }

    /// <summary>
    /// An unknown group is refused with the list of real groups, so the copilot can correct itself instead
    /// of reporting that "nothing allows it".
    /// </summary>
    [Fact]
    public async Task Unknown_ReturnsErrorListingTheGroups()
    {
        var match = (await LoadAsync()).Resolve("Marketing");

        Assert.Null(match.Alias);
        Assert.Equal(
            "There is no user group called 'Marketing'. The user groups are: All Users, Writers, Editors.",
            match.Error);
    }

    /// <summary>A group beyond the first page is still found, so large sites are not misread.</summary>
    [Fact]
    public async Task SecondPage_IsSearched()
    {
        SetupTwoPages();

        var match = (await LoadAsync()).Resolve("Translators");

        Assert.Equal("translators", match.Alias);
    }

    /// <summary>Replaces the registered groups with the given ones, on a single page.</summary>
    /// <param name="groups">The groups.</param>
    private void SetupGroups(params IUserGroup[] groups) =>
        _userGroupService.GetAllAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(new PagedModel<IUserGroup>(groups.Length, groups));

    /// <summary>Registers 101 groups over two pages of 100; the last one is Translators.</summary>
    private void SetupTwoPages()
    {
        var firstPage = new PagedModel<IUserGroup>(101, Enumerable.Range(0, 100).Select(i => Group($"g{i}", $"Group {i}")).ToArray());
        var secondPage = new PagedModel<IUserGroup>(101, new[] { Group("translators", "Translators") });
        _userGroupService.GetAllAsync(0, 100).Returns(firstPage);
        _userGroupService.GetAllAsync(100, 100).Returns(secondPage);
    }

    /// <summary>
    /// "everyone" is only a convenience shorthand for All Users. When the site has a real group called
    /// "Everyone", that group wins — the shorthand must never hide a group that exists. All Users stays
    /// reachable by its own name.
    /// </summary>
    /// <param name="alias">The real group's alias.</param>
    /// <param name="name">The real group's display name.</param>
    [Theory]
    [InlineData("everyoneGroup", "Everyone")]
    [InlineData("everyone", "Staff (everyone)")]
    public async Task Everyone_WithARealGroupOfThatName_ResolvesToTheRealGroup(string alias, string name)
    {
        SetupGroups(Group("writer", "Writers"), Group(alias, name));

        var directory = await LoadAsync();
        Assert.Equal(alias, directory.Resolve("everyone").Alias);
        Assert.Equal(AdvancedPermissionsConstants.EveryoneRoleAlias, directory.Resolve("All Users").Alias);
    }

    /// <summary>
    /// Two groups with the same display name are ambiguous. Picking the first one silently would answer
    /// about the wrong group; the directory refuses and lists the candidates with their aliases so the
    /// model can ask which is meant, or pass the alias.
    /// </summary>
    [Fact]
    public async Task DuplicateDisplayName_IsRefusedListingTheCandidates()
    {
        SetupGroups(Group("writer", "Writers"), Group("newsWriters", "Writers"), Group("editor", "Editors"));

        var match = (await LoadAsync()).Resolve("writers");

        Assert.Null(match.Alias);
        Assert.Equal(
            "More than one user group is called 'writers': Writers (alias 'writer'), Writers (alias 'newsWriters'). " +
            "Ask which one is meant, or pass its alias.",
            match.Error);
    }

    /// <summary>
    /// The alias is unique, so it settles an ambiguous display name — which is what the refusal above
    /// tells the model to do.
    /// </summary>
    [Fact]
    public async Task DuplicateDisplayName_AliasStillResolves()
    {
        SetupGroups(Group("writer", "Writers"), Group("newsWriters", "Writers"));

        Assert.Equal("newsWriters", (await LoadAsync()).Resolve("newsWriters").Alias);
    }

    /// <summary>
    /// Every lookup a tool call makes is answered from the one read: the service is paged through once,
    /// asking only for the pages its reported total needs.
    /// </summary>
    [Fact]
    public async Task UserGroupDirectory_PagesOnce()
    {
        SetupTwoPages();

        var directory = await LoadAsync();
        directory.Resolve("Translators");
        directory.Resolve("Group 7");
        directory.Resolve("Marketing");
        _ = directory.DisplayName("g3");
        _ = directory.AliasesWithEveryone;

        await _userGroupService.Received(1).GetAllAsync(0, 100);
        await _userGroupService.Received(1).GetAllAsync(100, 100);
        Assert.Equal(2, _userGroupService.ReceivedCalls().Count());
    }

    /// <summary>
    /// The aliases every roster walks: All Users first, as the base package's roles endpoint lists it,
    /// then the user groups in the order the service returns them.
    /// </summary>
    [Fact]
    public async Task AliasesWithEveryone_PutsAllUsersFirst()
    {
        Assert.Equal(
            [AdvancedPermissionsConstants.EveryoneRoleAlias, "writer", "editor"],
            (await LoadAsync()).AliasesWithEveryone);
    }

    /// <summary>
    /// Display names: All Users by its own label, a known group by its name (or its alias when it has
    /// none), and an alias the directory does not know by the alias itself — the last-resort fallback.
    /// </summary>
    [Fact]
    public async Task DisplayName_MapsAliasesToNames()
    {
        SetupGroups(Group("writer", "Writers"), Group("nameless", null));

        var directory = await LoadAsync();

        Assert.Equal(AdvancedPermissionsConstants.EveryoneRoleDisplayName, directory.DisplayName(AdvancedPermissionsConstants.EveryoneRoleAlias));
        Assert.Equal("Writers", directory.DisplayName("writer"));
        Assert.Equal("nameless", directory.DisplayName("nameless"));
        Assert.Equal("ghosts", directory.DisplayName("ghosts"));
    }
}
