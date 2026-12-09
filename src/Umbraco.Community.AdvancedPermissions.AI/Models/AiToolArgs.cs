using System.ComponentModel;

namespace Umbraco.Community.AdvancedPermissions.AI.Models;

/// <summary>
/// Identifies whose effective access the <c>uap_explain_access</c> tool should evaluate at a content node.
/// </summary>
public enum ExplainSubject
{
    /// <summary>The backoffice user currently asking the question (resolved from the authenticated session).</summary>
    CurrentUser,

    /// <summary>A specific user identified by their key.</summary>
    User,

    /// <summary>A single user group, or the special "All Users" group.</summary>
    UserGroup,

    /// <summary>Every assignable user group, partitioned into who is allowed and who is denied.</summary>
    AllUserGroups,
}

/// <summary>
/// Selects which dimension of access the <c>uap_explain_access</c> tool explains at a content node:
/// the node's action permissions, or which document types can be created (inserted) under the node.
/// </summary>
public enum ExplainAspect
{
    /// <summary>
    /// Node action permissions — edit, delete, publish, move, etc. — resolved via the node-level
    /// permission system. This is the default and unchanged behaviour.
    /// </summary>
    Node,

    /// <summary>
    /// Document-type creation ("Insert Options") — which document types may be created under the node,
    /// resolved via the separate doc-type permission system. Answers the "why can't I create/insert
    /// type X here?", "what types can I create here?", and "who can create type X here?" questions.
    /// </summary>
    TypeCreate,
}

/// <summary>
/// Where the explain tools evaluate access: at a node, at the top of the tree, or in the recycle bin. The
/// top of the tree and the recycle bin have no node to set an entry on, so the base package checks their
/// actions against the Default permissions row (its <c>concepts.md</c>, "The Default permissions row").
/// </summary>
public enum ExplainPlace
{
    /// <summary>A node, named by its key or its name. The default.</summary>
    Node,

    /// <summary>
    /// The top of the tree: creating, moving, copying, publishing or sorting at the top level. Checked
    /// against start-node access to the root, then the Default permissions row. Takes no node.
    /// </summary>
    Root,

    /// <summary>
    /// The recycle bin: emptying it, deleting from it permanently (the Delete permission) and restoring
    /// from it (the Move permission, plus Read). Only users whose start nodes include the root can reach
    /// it; then the Default permissions row decides. Takes no node.
    /// </summary>
    RecycleBin,
}

/// <summary>
/// Controls how much detail the <c>uap_explain_access</c> tool returns for a single- or all-permission explanation.
/// </summary>
public enum ExplainResponseFormat
{
    /// <summary>Each action's decision plus a single summarized reason per action.</summary>
    Concise,

    /// <summary>Each action's decision plus the full reasoning chain (all contributing reasons).</summary>
    Detailed,
}

/// <summary>
/// Arguments for the consolidated <c>uap_explain_access</c> tool. A single parameterized shape covers
/// explaining access for the current user, a specific user, a single user group, or every user group at a
/// content node.
/// </summary>
/// <param name="Subject">Whose access to evaluate.</param>
/// <param name="NodeKey">
/// The content node to evaluate access at. Optional so the model can pass <paramref name="NodeName"/>
/// instead; one of the two is required, and the key wins when both are given.
/// </param>
/// <param name="UserKey">
/// The user key, for <see cref="ExplainSubject.User"/>; or pass <paramref name="User"/> instead. The key
/// wins when both are given.
/// </param>
/// <param name="UserGroup">
/// The user group, by its display name (e.g. 'Editors') or its alias, or 'All Users'; required when
/// <see cref="ExplainSubject.UserGroup"/> is chosen. The tool resolves it to the alias the base package
/// calls a role alias before resolving anything.
/// </param>
/// <param name="Permission">
/// Optional single permission to focus on, such as <c>Umb.Document.Delete</c>; omit to evaluate all of them.
/// The base package calls this value a verb.
/// </param>
/// <param name="ResponseFormat">How much reasoning detail to return.</param>
/// <param name="Aspect">Which dimension of access to explain: node action permissions, or document-type creation.</param>
/// <param name="ContentTypeKey">Optional document type to focus on when <see cref="ExplainAspect.TypeCreate"/> is chosen.</param>
/// <param name="SuggestFix">
/// When <see langword="true"/> and access is denied, also return the concrete, confirmed permission
/// changes that would grant it. Only honoured for the node aspect, the current-user/user/user-group
/// subjects, and when a single <see cref="Permission"/> is supplied.
/// </param>
/// <param name="NodeName">
/// The content node's name as the editor knows it (e.g. 'Blog'), for when there is no key — away from a
/// document the copilot has none. Ignored when <paramref name="NodeKey"/> is given. A name that matches
/// several nodes, or only similar ones, returns candidates to choose from.
/// </param>
/// <param name="User">
/// The user to evaluate, by name, username or email, for <see cref="ExplainSubject.User"/> when there is no
/// key. Ignored when <paramref name="UserKey"/> is given. Text that matches several users, or only similar
/// names, returns candidates to choose from.
/// </param>
/// <param name="Place">
/// Where to evaluate access: a node (the default), the top of the content tree, or its recycle bin. With
/// <see cref="ExplainPlace.Root"/> or <see cref="ExplainPlace.RecycleBin"/> the node arguments are ignored:
/// the place itself is the target.
/// </param>
public sealed record ExplainAccessArgs(
    [property: Description("Whose access to evaluate: current-user (the editor asking about themselves), user (a specific user, requires user or userKey), user-group (one user group or 'All Users', requires userGroup), or all-user-groups (who can/can't do this).")]
    ExplainSubject Subject,
    [property: Description("The key of the content node to evaluate access at, when you have it (e.g. the page the editor has open). Otherwise pass nodeName. For aspect=type-create this is the PARENT node under which creation is evaluated.")]
    Guid? NodeKey = null,
    [property: Description("The key of the user to evaluate, when you have it. Otherwise pass user (their name, username or email).")]
    Guid? UserKey = null,
    [property: Description("The user group to evaluate: its name as shown (e.g. 'Editors') or its alias, or 'All Users'. Required when subject is 'user-group'.")]
    string? UserGroup = null,
    [property: Description("Optional permission such as 'Umb.Document.Delete' to focus on a single one. Omit to evaluate all of them. Ignored when aspect is 'type-create'.")]
    string? Permission = null,
    [property: Description("How much detail to return: concise (decision plus one summary reason per action) or detailed (full reasoning chain).")]
    ExplainResponseFormat ResponseFormat = ExplainResponseFormat.Concise,
    [property: Description("node = action permissions like edit/delete/publish; type-create = which document types can be created under this node")]
    ExplainAspect Aspect = ExplainAspect.Node,
    [property: Description("optional — focus a single document type when Aspect=type-create")]
    Guid? ContentTypeKey = null,
    [property: Description("When true, and access is denied, also return the concrete permission changes that would grant it.")]
    bool SuggestFix = false,
    [property: Description("The name of the content node as shown in the content tree (e.g. 'Blog'), when you don't have its key. Ignored when nodeKey is given. If several nodes match, or only similar names, you get candidates back: ask the editor which one they mean, then call again with its nodeKey.")]
    string? NodeName = null,
    [property: Description("The user to evaluate when subject is 'user' and you don't have their key: their name, username or email as the editor gave it (e.g. 'Rita'). Ignored when userKey is given. If several users match, or only similar names, you get candidates back: ask the editor which person they mean, then call again with their userKey.")]
    string? User = null,
    [property: Description("Where to evaluate access: node (the default: a content node, given by nodeKey or nodeName), root (the top of the content tree: 'can't create, move, copy, publish or sort at the top level'), or recycle-bin ('can't empty the recycle bin', 'can't delete it permanently', 'can't restore'). root and recycle-bin take no node: nodeKey and nodeName are ignored.")]
    ExplainPlace Place = ExplainPlace.Node);

/// <summary>
/// Selects which slice of the stored permission configuration the <c>uap_audit_permissions</c> tool audits.
/// </summary>
public enum AuditScope
{
    /// <summary>Audit every stored entry for a single user group across the whole tree (requires an alias).</summary>
    UserGroup,

    /// <summary>Audit every stored entry on a node and all of its descendant document nodes (requires a node key).</summary>
    Subtree,

    /// <summary>Audit the whole stored configuration across every node and user group (best-effort; see the tool description).</summary>
    All,
}

/// <summary>
/// Selects which stored permission configuration the <c>uap_audit_permissions</c> tool audits.
/// </summary>
/// <remarks>
/// <para>
/// The audit takes a domain argument where the explain tools got a whole sibling tool, and the asymmetry
/// is deliberate: the explain tools differ in their <i>arguments and reasoning</i>, whereas these paths
/// differ mainly in <b>which store to read</b> — every one of them yields entries of the same shape, so
/// a second tool would be a near-duplicate.
/// </para>
/// <para>
/// The rules are <i>mostly</i> shared, with one real split. The two node-permission domains
/// (<see cref="Content"/>, <see cref="Library"/>) are denied unless allowed, so a broad All Users
/// <b>Allow</b> is the risk. The two create-filter domains (<see cref="DocumentTypes"/>,
/// <see cref="LibraryElementTypes"/>) are allowed unless denied and can only ever narrow what Umbraco
/// already offers, so a broad Allow there grants nothing and the risk is the mirror image: a broad All
/// Users <b>Deny</b>, which hides a type from everyone. Applying one rule set to both would produce a
/// false positive in one direction and miss the real risk in the other.
/// </para>
/// </remarks>
public enum AuditDomain
{
    /// <summary>
    /// The content tree's stored entries. The default, and the only configuration the package audited
    /// before v18.
    /// </summary>
    Content,

    /// <summary>The Library tree's stored entries — the permissions on library items and folders.</summary>
    Library,

    /// <summary>
    /// The document-type create entries — the "Insert Options" deciding which document types each user
    /// group may create under which content nodes. Per node, so every scope applies.
    /// </summary>
    DocumentTypes,

    /// <summary>
    /// The Library element-type create entries — which element types each user group may create in the
    /// Library. Section-wide rather than per node, so <see cref="AuditScope.Subtree"/> does not apply.
    /// </summary>
    LibraryElementTypes,
}

/// <summary>Arguments for the audit-permissions tool.</summary>
/// <param name="Scope">
/// Which slice of the configuration to audit: a single user group (default), a node's subtree, or the
/// whole configuration.
/// </param>
/// <param name="UserGroup">
/// The user group whose stored entries are audited, by its display name or its alias, or 'All Users'.
/// Required when <see cref="AuditScope.UserGroup"/>. The tool resolves it to the alias the base package
/// calls a role alias.
/// </param>
/// <param name="NodeKey">The content node whose subtree (this node plus descendants) is audited. Required when <see cref="AuditScope.Subtree"/>.</param>
/// <param name="SeverityMin">Optional minimum severity; when set, only findings at or above this severity are returned.</param>
/// <param name="Domain">
/// Which stored configuration to audit: the content tree (default), the Library tree, or the Library
/// element-type create entries.
/// </param>
public sealed record AuditPermissionsArgs(
    [property: Description("What to audit: 'user-group' (all entries for one user group — the default, requires userGroup), 'subtree' (everything stored on a node and its descendants, requires nodeKey), or 'all' (the whole stored configuration).")]
    AuditScope Scope = AuditScope.UserGroup,
    [property: Description("The user group whose stored permission entries to audit: its name as shown (e.g. 'Editors') or its alias, or 'All Users'. Required when scope is 'user-group'.")]
    string? UserGroup = null,
    [property: Description("The GUID key of the node whose subtree (this node and all descendants) to audit. Required when scope is 'subtree'.")]
    Guid? NodeKey = null,
    [property: Description("Optional minimum severity filter: 'Info', 'Warning', or 'Risk'. When set, only findings at or above this severity are returned.")]
    AuditSeverity? SeverityMin = null,
    [property: Description("Which configuration to audit: 'content' (the content tree — the default), 'library' (the Library tree of items and folders), 'document-types' (the Insert Options deciding which document types each user group may create where), or 'library-element-types' (which element types each user group may create in the Library; section-wide, so scope 'subtree' is not valid with it).")]
    AuditDomain Domain = AuditDomain.Content);
