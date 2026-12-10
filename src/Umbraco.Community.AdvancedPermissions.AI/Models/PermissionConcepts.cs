namespace Umbraco.Community.AdvancedPermissions.AI.Models;

/// <summary>
/// The conceptual reference for how this package's permissions work: the source of the "Permission
/// concepts" knowledge item (see <c>ConceptsReference</c>). Split into named sections, each rendered under
/// its own heading, so the copilot can quote the part that answers the question rather than reciting the
/// whole model.
/// </summary>
/// <remarks>
/// This content is the definitional half of the copilot's grounding, moved out of the always-on system
/// prompt and paid for only when the model fetches the knowledge item. The wording is sourced from the
/// base package's own <c>help-docs/en/concepts.md</c> — it is never invented here, so that the copilot
/// explains the model exactly as the in-product help does.
/// </remarks>
/// <param name="Model">How access is stored and what an <i>unset</i> permission means.</param>
/// <param name="EntryAnatomy">What a single entry is made of, answering "what are Allow and Deny entries?".</param>
/// <param name="Precedence">The order in which competing entries are resolved.</param>
/// <param name="Scopes">The three scopes and what each one actually reaches.</param>
/// <param name="DefaultRow">
/// The Default permissions row: a baseline for the whole tree, and the row that decides the places with no
/// node to set an entry on — the top of the content tree and of the Library, and their recycle bins. Mirrors
/// the base package's <c>concepts.md</c> "The Default permissions row" section.
/// </param>
/// <param name="PriorityOverride">What Priority Override is, and what it is not.</param>
/// <param name="InsertOptions">How document-type creation differs from node permissions.</param>
/// <param name="StartNodes">
/// What start nodes are and how they interact with permissions: Umbraco checks them before any permission,
/// so a node outside them is blocked whatever the entries say. Mirrors the base package's <c>concepts.md</c>
/// "Start nodes" section.
/// </param>
/// <param name="HowToChange">The backoffice navigation for changing a permission by hand.</param>
/// <param name="DocumentBlueprints">
/// What creating a Document Blueprint needs since Umbraco 19: the Create Document Blueprint permission and
/// Document Blueprint access, without which the action is missing even where the permission is allowed.
/// Mirrors the base package's <c>concepts.md</c> "Creating Document Blueprints" section (base 19.0.0).
/// </param>
/// <param name="SharedContent">
/// Why shared fields on a multilingual document can stay read-only where Update is allowed: Umbraco 19's
/// "Allow editing shared content" user group setting. Mirrors the base package's <c>concepts.md</c> "Shared
/// content in multilingual sites" section (base 19.0.0).
/// </param>
/// <param name="NotControlled">
/// The boundary of the package: Umbraco's own user group settings that decide access without any entry
/// (Document Blueprints, languages, shared content), named with Umbraco's own labels so the copilot sends
/// people there instead of to the Permissions Editor. Deliberately a boundary only: how those settings behave
/// is Umbraco's to document, so it is not described here.
/// </param>
internal sealed record PermissionConcepts(
    string Model,
    string EntryAnatomy,
    string Precedence,
    string Scopes,
    string DefaultRow,
    string PriorityOverride,
    string InsertOptions,
    string StartNodes,
    string HowToChange,
    string DocumentBlueprints,
    string SharedContent,
    string NotControlled);
