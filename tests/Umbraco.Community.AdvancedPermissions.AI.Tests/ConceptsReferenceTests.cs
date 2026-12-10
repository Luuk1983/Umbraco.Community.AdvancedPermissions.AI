using Umbraco.Community.AdvancedPermissions.AI.Knowledge;
using Umbraco.Community.AdvancedPermissions.AI.Models;

namespace Umbraco.Community.AdvancedPermissions.AI.Tests;

/// <summary>
/// Unit tests for <see cref="ConceptsReference"/>, the content of the "Permission concepts" knowledge item.
/// It carries the definitional half of the copilot's grounding — the half that used to sit in every conversation's system prompt. Each test pins
/// a fact the copilot was observed to get wrong (or would get wrong) when left to its own knowledge, so
/// the reference cannot silently lose the correction it exists to deliver.
/// </summary>
public sealed class ConceptsReferenceTests
{
    /// <summary>The concepts reference, exactly as the knowledge item renders it.</summary>
    private static PermissionConcepts Concepts => ConceptsReference.Content;

    /// <summary>
    /// Priority Override must be defined as a per-entry flag for when a user's groups disagree, and the
    /// inheritance reading must be ruled out explicitly. The copilot was observed defining it as a child
    /// entry overriding an inherited ancestor entry, which is ordinary precedence and not an override.
    /// </summary>
    [Fact]
    public void PriorityOverride_IsDefinedAsPerEntryFlagAndNotInheritance()
    {
        var concepts = Concepts;

        Assert.Contains("flag on a single entry", concepts.PriorityOverride, StringComparison.Ordinal);
        Assert.Contains("several user groups", concepts.PriorityOverride, StringComparison.Ordinal);
        Assert.Contains("NOT about inheritance", concepts.PriorityOverride, StringComparison.Ordinal);
    }

    /// <summary>
    /// An unset permission stores nothing and inherits; it is not a stored Deny. Getting this wrong sends
    /// an editor hunting the Permissions Editor for an entry that does not exist.
    /// </summary>
    [Fact]
    public void Model_ExplainsUnsetMeansInheritNotAStoredDeny()
    {
        var concepts = Concepts;

        Assert.Contains("unset", concepts.Model, StringComparison.Ordinal);
        Assert.Contains("does not store a Deny", concepts.Model, StringComparison.Ordinal);
    }

    /// <summary>
    /// The reference must describe what an entry is MADE OF. Asked "what are Allow and Deny entries?", the
    /// copilot invented the anatomy — and invented it using the banned word "action" for a permission.
    /// Supplying the parts (user group, permission, state, scope, optional Priority Override) removes the
    /// need to improvise, and improvising is where the terminology slips.
    /// </summary>
    [Fact]
    public void EntryAnatomy_ListsThePartsOfAnEntrySoTheModelNeedNotInvent()
    {
        var concepts = Concepts;

        Assert.Contains("user group", concepts.EntryAnatomy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permission", concepts.EntryAnatomy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("scope", concepts.EntryAnatomy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Priority Override", concepts.EntryAnatomy, StringComparison.Ordinal);

        // The anatomy must not itself model the banned wording.
        Assert.DoesNotContain("an action", concepts.EntryAnatomy, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The four-step resolution order, highest first, exactly as the base package's help docs state it.</summary>
    [Fact]
    public void Precedence_StatesTheResolutionOrder()
    {
        var concepts = Concepts;

        Assert.Contains("explicit Deny", concepts.Precedence, StringComparison.Ordinal);
        Assert.Contains("inherited Allow", concepts.Precedence, StringComparison.Ordinal);
    }

    /// <summary>Each scope must say what it reaches, not merely name itself.</summary>
    [Fact]
    public void Scopes_ExplainWhatEachOneReaches()
    {
        var concepts = Concepts;

        Assert.Contains("not its children", concepts.Scopes, StringComparison.Ordinal);
        Assert.Contains("everything beneath it", concepts.Scopes, StringComparison.Ordinal);
        Assert.Contains("not the node itself", concepts.Scopes, StringComparison.Ordinal);
    }

    /// <summary>
    /// Insert Options invert the content default: creatable unless filtered out or denied. Carrying the
    /// content default over to creation would report the exact opposite of the truth.
    /// </summary>
    [Fact]
    public void InsertOptions_InvertTheContentDefault()
    {
        var concepts = Concepts;

        Assert.Contains("creatable by default", concepts.InsertOptions, StringComparison.Ordinal);
    }

    /// <summary>
    /// The backoffice navigation must name the real section and editor, so a "how do I change this?"
    /// answer points somewhere that exists rather than an invented menu path.
    /// </summary>
    [Fact]
    public void HowToChange_NamesTheRealBackofficeNavigation()
    {
        var concepts = Concepts;

        Assert.Contains("Users section", concepts.HowToChange, StringComparison.Ordinal);
        Assert.Contains("Content Permissions", concepts.HowToChange, StringComparison.Ordinal);
        Assert.Contains("Permissions Editor", concepts.HowToChange, StringComparison.Ordinal);
    }

    /// <summary>
    /// Start nodes are a concept of their own (base <c>concepts.md</c> "Start nodes"): checked before any
    /// permission, per group or none, combining across groups, replaced by a user-account start node, no
    /// Administrator exception, a separate set for the Library, and the upgrade state.
    /// </summary>
    [Fact]
    public void StartNodes_CoversTheBaseBullets()
    {
        var concepts = Concepts;

        Assert.Contains("before any permission", concepts.StartNodes, StringComparison.Ordinal);
        Assert.Contains("no content access", concepts.StartNodes, StringComparison.Ordinal);
        Assert.Contains("combine", concepts.StartNodes, StringComparison.Ordinal);
        Assert.Contains("user account", concepts.StartNodes, StringComparison.Ordinal);
        Assert.Contains("Administrators", concepts.StartNodes, StringComparison.Ordinal);
        Assert.Contains("Library", concepts.StartNodes, StringComparison.Ordinal);
        Assert.Contains("Umbraco 17 or earlier", concepts.StartNodes, StringComparison.Ordinal);
        Assert.Contains("No permission entry", concepts.StartNodes, StringComparison.Ordinal);
    }

    /// <summary>Creating under a node also needs access to it, so Insert Options mention start nodes.</summary>
    [Fact]
    public void InsertOptions_MentionsStartNodes()
    {
        var concepts = Concepts;

        Assert.Contains("start node", concepts.InsertOptions, StringComparison.Ordinal);
    }

    /// <summary>
    /// The two reference tools were replaced by knowledge items, so the content must not send the model to
    /// a tool that no longer exists — it names the other knowledge item instead.
    /// </summary>
    [Fact]
    public void Content_NamesNoRemovedTool()
    {
        var markdown = ConceptsReference.ToMarkdown();

        Assert.DoesNotContain("uap_explain_concepts", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("uap_explain_editors", markdown, StringComparison.Ordinal);
    }

    /// <summary>The navigation section hands "which screen?" questions to the editors knowledge item.</summary>
    [Fact]
    public void HowToChange_PointsAtTheEditorsKnowledgeItem()
    {
        Assert.Contains("Permission editors and viewers", Concepts.HowToChange, StringComparison.Ordinal);
    }

    /// <summary>
    /// Mirrors the base package's <c>concepts.md</c> paragraph "The Default permissions row" (base
    /// <c>origin/main</c>, 76aba98, issue #13 here): the row is a virtual root and a baseline, and it also
    /// covers the top of the content tree and the Library and their recycle bins — top-level actions need
    /// the permission on the row, emptying or deleting permanently needs Delete, restoring needs Move plus
    /// Read, and start nodes are still checked first. The last sentence adds what that check means for the
    /// two places (Umbraco's <c>HasPathAccess</c>, which the base's root and bin checks call): only a user
    /// whose start nodes include the root reaches them.
    /// </summary>
    [Fact]
    public void Concepts_MentionsRootAndRecycleBin()
    {
        var markdown = ConceptsReference.ToMarkdown();

        Assert.Contains("## The Default permissions row", markdown, StringComparison.Ordinal);
        Assert.Contains("virtual root that sets a baseline", markdown, StringComparison.Ordinal);
        Assert.Contains("the top of the content tree and of the Library, and their recycle bins", markdown, StringComparison.Ordinal);
        Assert.Contains("Creating, moving, copying, publishing or sorting at the top level needs that permission on this row", markdown, StringComparison.Ordinal);
        Assert.Contains("Emptying a recycle bin or deleting from it permanently needs the Delete permission", markdown, StringComparison.Ordinal);
        Assert.Contains("restoring an item needs the Move permission, plus Read to look up where it came from", markdown, StringComparison.Ordinal);
        Assert.Contains("Start nodes are still checked first", markdown, StringComparison.Ordinal);
        Assert.Contains("include the root", markdown, StringComparison.Ordinal);
    }

    /// <summary>
    /// Umbraco 19 moved Document Blueprints into the Library with their own start node, and Advanced
    /// Permissions has no entries for them, so the copilot must never send someone to the Permissions Editor
    /// for a blueprint question. Only the boundary is stated, with Umbraco's own labels (Umbraco 19
    /// <c>en.ts</c>: <c>user_selectDocumentBlueprintStartNode</c>, <c>user_allowAccessToAllDocumentBlueprints</c>,
    /// <c>user_assignAccess</c>, and the help text placing the "Document Blueprints" tree in the Library section).
    /// </summary>
    [Fact]
    public void Concepts_SaysBlueprintsAreNotGovernedByEntries()
    {
        var markdown = ConceptsReference.ToMarkdown();

        Assert.Contains("## What Advanced Permissions does not control", markdown, StringComparison.Ordinal);
        Assert.Contains("not Advanced Permissions entries, so the Permissions Editor cannot fix them", Concepts.NotControlled, StringComparison.Ordinal);
        Assert.Contains("'Document Blueprints' tree in the Library section", Concepts.NotControlled, StringComparison.Ordinal);
        Assert.Contains("'Select document blueprint start node'", Concepts.NotControlled, StringComparison.Ordinal);
        Assert.Contains("'Allow access to all document blueprints'", Concepts.NotControlled, StringComparison.Ordinal);
        Assert.Contains("'Assign access'", Concepts.NotControlled, StringComparison.Ordinal);
    }

    /// <summary>
    /// Umbraco's language access and its Umbraco 19 user group setting "Allow editing shared content" are
    /// native reasons an editor cannot edit something that no entry explains. Only the boundary and the
    /// labels are stated (Umbraco 19 <c>en.ts</c>: <c>user_allowAccessToInvariantForVariant</c>,
    /// <c>treeHeaders_languages</c>, <c>user_allowAccessToAllLanguages</c>); how the settings behave is
    /// Umbraco's to document, so the reference must not describe it.
    /// </summary>
    [Fact]
    public void Concepts_MentionsAllowEditingSharedContent()
    {
        var notControlled = Concepts.NotControlled;

        Assert.Contains("'Allow editing shared content'", notControlled, StringComparison.Ordinal);
        Assert.Contains("'Languages'", notControlled, StringComparison.Ordinal);
        Assert.Contains("'Allow access to all languages'", notControlled, StringComparison.Ordinal);
    }

    /// <summary>
    /// Live check 2026-12-09: told that "this reference does not describe how those settings work", the
    /// copilot repeated it to the editor ("I haven't been told how they work beyond their names"). The
    /// section says where the editor finds out instead, so there is nothing about the reference to relay.
    /// </summary>
    [Fact]
    public void Concepts_NotControlled_PointsAtUmbracosDocumentation()
    {
        var notControlled = Concepts.NotControlled;

        Assert.Contains("Umbraco's own documentation", notControlled, StringComparison.Ordinal);
        Assert.DoesNotContain("does not describe", notControlled, StringComparison.Ordinal);
        Assert.DoesNotContain("This reference", notControlled, StringComparison.Ordinal);
    }

    /// <summary>
    /// Base 19.0.0 (<c>concepts.md</c> "Creating Document Blueprints", base issue #69): creating a blueprint
    /// needs the Create Document Blueprint permission AND Document Blueprint access, and without the second
    /// the action is missing even where the permission is allowed. Without this, the copilot would answer
    /// "Create Document Blueprint is allowed" to someone who cannot see the action.
    /// </summary>
    [Fact]
    public void Concepts_CreatingDocumentBlueprints_NeedsPermissionAndBlueprintAccess()
    {
        var markdown = ConceptsReference.ToMarkdown();

        Assert.Contains("## Creating Document Blueprints", markdown, StringComparison.Ordinal);
        Assert.Contains("the Create Document Blueprint permission on the document, which Advanced Permissions manages", Concepts.DocumentBlueprints, StringComparison.Ordinal);
        Assert.Contains("Document Blueprint access", Concepts.DocumentBlueprints, StringComparison.Ordinal);
        Assert.Contains("the action is missing from the backoffice, even where Advanced Permissions allows Create Document Blueprint", Concepts.DocumentBlueprints, StringComparison.Ordinal);
    }

    /// <summary>
    /// Base 19.0.0 (<c>concepts.md</c> "Shared content in multilingual sites"): shared fields stay read-only
    /// without "Allow editing shared content", even where Update is allowed, and the viewers don't show it.
    /// </summary>
    [Fact]
    public void Concepts_SharedContent_StaysReadOnlyWithoutTheSetting()
    {
        var markdown = ConceptsReference.ToMarkdown();

        Assert.Contains("## Shared content in multilingual sites", markdown, StringComparison.Ordinal);
        Assert.Contains("Allow editing shared content", Concepts.SharedContent, StringComparison.Ordinal);
        Assert.Contains("the shared fields stay read-only, even where Advanced Permissions allows Update", Concepts.SharedContent, StringComparison.Ordinal);
        Assert.Contains("the viewers don't show it", Concepts.SharedContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// Base 19.0.0 follows Umbraco 19's own label ("Select element start node"): the Library's start nodes are
    /// <i>element start nodes</i>, and the upgrade note covers any upgrade from Umbraco 17 or earlier. The copilot
    /// must use the name the editor sees in the user group, or they look for a setting that does not exist.
    /// </summary>
    [Fact]
    public void Concepts_StartNodes_UseElementStartNodesAndBlueprintStartNodes()
    {
        var startNodes = Concepts.StartNodes;

        Assert.Contains("which Umbraco calls element start nodes", startNodes, StringComparison.Ordinal);
        Assert.Contains("After an upgrade from Umbraco 17 or earlier", startNodes, StringComparison.Ordinal);
        Assert.Contains("Document Blueprints have their own start nodes too", startNodes, StringComparison.Ordinal);
        Assert.DoesNotContain("Library start node", ConceptsReference.ToMarkdown(), StringComparison.Ordinal);
        Assert.DoesNotContain("upgrade to Umbraco 18", ConceptsReference.ToMarkdown(), StringComparison.Ordinal);
    }
}
