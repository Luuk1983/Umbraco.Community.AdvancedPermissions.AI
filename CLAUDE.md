# Umbraco.Community.AdvancedPermissions.AI — Claude Code Guide

## Project Overview

Optional **AI companion** for `Umbraco.Community.AdvancedPermissions`. Ships native C# Umbraco AI
copilot tools (`[AITool]`s via `Umbraco.AI`) that explain effective permissions, find which user
groups can access a node, and audit permission configuration — read-only, grounded in the base
package's permission-resolution engine — plus an Umbraco AI **knowledge set** carrying the reference
text (how the permission rules work, and which of the eight screens to use). **Umbraco v19-first** (targets `net11.0`):
`main` is the Umbraco 19 line. The v18 line is maintained on `v18/main` and the v17 line on `v17/main`.

**Release-line policy (decided 2026-12-07).** v17 is still the most important line: a change lands on
`v17/main` first and is forward-ported to `main` (v19). `v18/main` is frozen: security fixes only, or by
an explicit decision. So a fix found here is usually ported *from* v17, not the other way round.

## Guiding principle — where "how" comes from

The **v19 `Umbraco.Community.AdvancedPermissions` repo** (`C:\GitHub\UmbracoAdvancedSecurity`,
branch **`main`** — the base repo's `main` is the Umbraco 19 line, like this branch; its `v18/main` and
`v17/main` belong to this repo's branches of the same name) is the canonical reference for *how* to do things — csproj/MSBuild structure, workflows,
`Directory.Build.props`, `.editorconfig`, packaging conventions — **and** for what the
product actually does, since every string this package shows an editor is sourced from it.

**Read it via git, never the working tree.** `git -C C:/GitHub/UmbracoAdvancedSecurity show origin/main:<path>`
(or a tag such as `v19.0.0-rc.2`). Never switch that checkout's branch. That clone's working tree has been observed holding a stale `manifests.ts`
that disagreed with `HEAD` — it showed 4 menu items where the released package has 8 — exactly the kind
of thing that gets hard-coded into a grounding string and shipped wrong. Note also that the Bash tool's
cwd resets between calls, so a relative-path grep can silently read the wrong repo. And from Git Bash,
prefix `MSYS_NO_PATHCONV=1` when the path starts with a dot (`origin/main:.github/workflows/ci.yml`), or
MSYS rewrites the argument into a Windows path and git reports an unknown revision.

## Solution structure

    src/
      Umbraco.Community.AdvancedPermissions.AI/          # The package (Razor SDK): Tools, Knowledge, Services, Models, Scopes, wwwroot/App_Plugins
    tests/
      Umbraco.Community.AdvancedPermissions.AI.Tests/    # xUnit + NSubstitute unit tests
      Umbraco.Community.AdvancedPermissions.AI.TestSite/ # Minimal bootable Umbraco 19 site + AI copilot for manual verification
    Memory/Plans/                                        # Design + implementation plans

No Core/Data/Client projects: the package has no persistence and no Vite/Lit frontend — its
"frontend" is hand-written static `App_Plugins` assets (`umbraco-package.json` + `lang/*.js`).

## Dependencies

- **`Umbraco.Community.AdvancedPermissions`** (`[19.0.0,20.0.0)`) — the base package. The floor is
  **19.0.0**, the base's first stable Umbraco 19 release. It renamed the public `StartNodeTree.Library` to
  `StartNodeTree.Element` (rc.3 already had it; rc.2 did not) and added `StartNodeTree.DocumentBlueprint`,
  and its `concepts.md` is the one the knowledge mirrors. It registers `IStartNodeAccessService` (main package, namespace
  `Umbraco.Community.AdvancedPermissions.Services.StartNodes`, not Abstractions), which the tools use to
  account for start nodes. A real runtime dependency: the tools resolve its services from DI. It flows
  `Abstractions` transitively, so the package compiles against the contract without a separate
  reference. **On v19 the contract namespaces are `Umbraco.Community.AdvancedPermissions.Abstractions.*`**
  (`.Constants`, `.Interfaces`, `.Models`); on v17 and v18 they were `...Core.*`. Only the contract
  moved: `Umbraco.Community.AdvancedPermissions.Core.Services` (the concrete `PermissionResolver` the
  tests use) kept its name. A port between lines therefore changes those `using`s, the two
  `cref="Abstractions.Interfaces..."` in `IPermissionRemediationService.cs`, and inline names in tests.
  **No direct `Umbraco.Cms.*` references** — they arrive transitively (the CMS floor is implicit; see below).
- **Bounds: the upper bound is a plain stable version; the floor may be a prerelease.** nuget.org rejects
  a `-0` *upper* bound at push time (see RELEASE.md), but accepts a prerelease *floor*, and a release
  candidate needs one, because no stable Umbraco 19 exists. The build action's dependency check therefore
  rejects a prerelease marker in the upper bound only. The other direction is guarded by NuGet itself:
  packing a **stable** version with a prerelease floor fails with NU5104 (warnings are errors here), so
  19.0.0 cannot ship until the floors are stable. A side effect worth knowing: an uncommitted tree on a
  stable tag (for example a fresh branch off the `v18.1.0` commit) packs as that stable version and hits
  NU5104; check such a tree with `dotnet pack ... -p:MinVerVersionOverride=19.0.0-rc.1`.
- **`Umbraco.AI.Startup`** (`[19.0.0,20.0.0)`) — the Umbraco AI runtime (its composer registers the
  services). It flows `Umbraco.AI.Core`, the `[AITool]` and `[AIKnowledgeSet]` authoring contract the
  code compiles against. The floor is **19.0.0**, the first stable Umbraco AI release for Umbraco 19 (the line was cut
  from 18.7.0, so knowledge sets are in; on v18 they arrived in 18.2.0, on v17 in 17.2.0).
  **Never go back to `Umbraco.AI.Core` alone**: Core ships `AIContextPickerPropertyValueConverter`,
  which Umbraco type-scans and registers, and it needs `IAIContextService` — registered only by Startup.
  A site with this package but no runtime then fails to boot in Development ("Unable to resolve service
  for type 'Umbraco.AI.Core.Contexts.IAIContextService'"); Production boots only because nothing resolves
  the converter. `Umbraco.AI.Agent` depends on Startup the same way. **Not the `Umbraco.AI` meta package
  either**: it also pins `Umbraco.AI.Web.StaticAssets`, and with lowest-applicable resolution our
  floor would hold the backoffice UI there while another package lifts the runtime. The UI stays a host
  concern (the TestSite runs `Umbraco.AI` 19.0.0). The build action's dependency check names
  `Umbraco.AI.Startup`, so a regression fails the PR. Umbraco.AI majors track the CMS major.
- **The effective Umbraco CMS floor is `19.0.0`**, and it is *computed*, never declared here. Read it off
  the dependencies' own nuspecs at the version our floor resolves to: `Umbraco.AI.Startup` 19.0.0
  requires `Umbraco.Cms.* [19.0.0, 19.999.999)` and the base package 19.0.0 requires `[19.0.0, 20.0.0)`. Do not restate this number
  from memory (on the v17 line it was documented as 17.4.2 for a while and that was wrong) — re-derive it
  from the nuspecs whenever a dependency version moves, and update the
  README's Requirements section to match. Note Umbraco AI's `19.999.999` ceiling: the package physically
  cannot install on Umbraco 20, whatever the base-package bound says.
- **.NET 11.** `global.json` pins SDK `11.0.100` (`rollForward: latestFeature`, as the base repo), and CI
  installs it with `setup-dotnet`'s `global-json-file`. The TestSite sets
  `<CompressionEnabled>false</CompressionEnabled>`, as Umbraco's own template does: on .NET 11 the SDK's
  compression step fails on Umbraco's backoffice assets ("Endpoints not found for related asset").

## Version sync (backoffice == NuGet)

`SyncUmbracoPackageVersion` (a `SetJsonVersion` RoslynCodeTaskFactory task, `AfterTargets="MinVer"`)
stamps `$(MinVerVersion)` into `wwwroot/App_Plugins/.../umbraco-package.json`. The NuGet version is
the same MinVer value, so the two never drift. The committed source keeps a `0.0.0` placeholder.

## Build & run

    dotnet build
    dotnet test
    dotnet pack src/Umbraco.Community.AdvancedPermissions.AI/

    # Manual AI verification (needs your own LLM provider + key — see README):
    dotnet run --project tests/Umbraco.Community.AdvancedPermissions.AI.TestSite --urls http://localhost:5000

## Gotchas

- **Two trees, one spine.** v18 added the **Library** (elements and element folders) as a second
  permission tree alongside content. Same machinery — Allow/Deny, scopes, inheritance, All Users,
  Priority Override — but separate tables, separate Umbraco object types, separate verbs, so an answer
  from the wrong tree is about the wrong thing. `PermissionDomain` (`Content` | `Library`) is the single
  concept threaded through the shared services, and how it is threaded differs on purpose: the
  nine-method `IPermissionPresenter` is **bound** once, when `IPermissionPresenterFactory.Create(domain,
  groups)` builds it (so no presenter signature or call site carries it), while the single-method
  remediator and analyzer take a plain, **required** `domain` argument. It used to default to `Content` so
  v17 call sites kept working; 19.0.0 dropped the default, because a forgotten argument silently answered
  about the wrong tree (`PublicSurfaceTests.Remediator_DomainIsRequired` / `Analyzer_DomainIsRequired`
  hold it). `PermissionDomain` is **internal plumbing and
  never a tool argument** — the model picks a tool by name, which is a clearer choice than a flag; a test
  enforces that it stays out of the model-visible schema.
- **Explain got a sibling tool; audit got an argument.** Deliberate asymmetry, and worth preserving.
  `uap_explain_library_access` is separate from `uap_explain_access` because they differ in *arguments
  and reasoning* — library element-type creation takes **no node at all**. `uap_audit_permissions` just
  takes a `domain` (four of them: `content`, `library`, `document-types`, `library-element-types`),
  because those paths differ mainly in *which store to read* and all yield the same entry shape.
- **The audit's broad-risk rule points in OPPOSITE directions per domain.** Node permissions are denied
  unless allowed, so the risk is a blanket All Users **Allow** of a write permission. The create filters
  are allowed unless denied and can only narrow, so a blanket Allow there grants nothing (false positive)
  and the real risk is a blanket All Users **Deny** (false negative for the Allow-only rule).
  `everyone-broad-write` vs `everyone-broad-create-deny`. Do not unify them. Never say that Deny means
  "nobody can create it at all": the base engine lets an explicit entry beat an inherited one and, within
  one level, a Deny from any group wins unless an Allow is a Priority Override. So the document-type message
  says "unless a more specific Allow entry exists further down or a Priority Override Allow entry outranks
  it", and the section-wide Library element-type message names only the Priority Override.
- **The audit description's per-domain check list must match `PermissionAuditAnalyzer`.** Two checks run in
  every domain (Allow/Deny conflict, Priority Override); manage-permissions and broad-write only in
  `content`/`library` (create filters hold only create entries, so manage-permissions can never fire there);
  broad create-deny only in the create filters; `library-no-start-node` only in `library`. `all` keeps the
  same node set in every per-node domain: it reads every group's entries (`content`, `library` and
  `document-types` alike) and keeps those on the virtual root or on a node that still exists, checked in one
  batched `GetAll(objectTypes, keys)` (1,000 keys per call; never an empty list, which means "everything");
  `library-element-types` is section-wide and keeps them all. **Trashed nodes count as existing**: the old
  whole-site sweep (`GetPagedDescendants` of root, `includeTrashed` defaulting to true) kept them, and
  `AuditNodeSetTests` pins that, along with deleted nodes being dropped. It no longer pages through the site,
  so its cost follows the configuration. A Library `subtree` compares each node's own `Path` segments with
  the root's id instead of rebuilding every node's path.
- **Create-filter entries must be analyzed ONE CONTENT TYPE AT A TIME.** They are keyed on (node, group,
  content type, verb) while the analyzer reasons over (node, group, verb), so two *different* document
  types with an Allow and a Deny at the same node for the same group share every key it looks at without
  being in conflict. `AnalyzeCreateFilterAsync` groups by content type, analyzes each group, and stamps
  each finding with `AuditFinding.ContentTypeKey` — which the presenter renders, because a finding that
  cannot name its type is useless to a reviewer.
- **Never infer "all entries" from the All Users entries.** The create-filter repository has no
  "everything" read. Discovering content types from `$everyone` entries misses any type configured only
  for a named group — a silent under-report in something read as a risk assessment. Enumerate the user
  groups and union `GetByRoleAsync` per group instead (each entry belongs to exactly one group, so no
  de-duplication is needed). This was a real defect, caught only when the document-type domain was added.
  The node domains' `all` audit now reads the same way. Its one blind spot: entries under an alias no group
  has any more (the base deletes them when a group is deleted; only a failed cleanup leaves any).
- **`ContextKeys.EntityType`, never `ContextKeys.ElementType`.** `Umbraco.AI.Core` has both, and
  `ElementType` means a **block-editor** element type — nothing to do with the Library. The grounding's
  Library gate reads `EntityType` and matches `element` / `element-folder` (values taken from the base
  package's own condition classes). Gating on the wrong key would silently never fire; a test pins it.
- **Applicability is checked before resolving, not after.** The Library shows a hatched **N/A** cell for
  combinations with no meaning — `Create` on a single item, and `Publish`/`Unpublish`/`Duplicate`/
  `Rollback` on a folder. The resolver returns an ordinary Allow/Deny for those anyway, and relaying it
  would have the copilot assert "Publish is denied on this folder" and send someone hunting for an entry
  that is not there. `LibraryVerbApplicability` owns the rule (sourced from `library-permissions.md`);
  `LibraryNodeKind.Unknown` makes **no** applicability claim, which is the safe failure.
- **Element-type entries share a table with document-type entries**, distinguished *only* by the verb
  (`Umb.Element.CreateOfType` vs `Umb.Document.CreateOfType`). Every read of that store must filter by
  verb, or a document-type finding gets reported as a Library one. Both create-filter call sites pass the
  verb explicitly rather than relying on the default — which also removes the positional-binding trap
  that `ResolveCreateForRolesAsync` sprang when it gained a defaulted `verb` parameter *before*
  `cancellationToken`. When adding a parameter to a service of our own, put it **before** the token so
  existing positional calls break loudly instead of silently re-binding.
- **Three tools and one knowledge set; the editors item's job is the boundaries.** The tools are
  `uap_explain_access`, `uap_explain_library_access` and `uap_audit_permissions`. The knowledge set
  (`Knowledge/AdvancedPermissionsKnowledgeSet.cs`) has two items: "Permission concepts"
  (`ConceptsReference`, mirroring the base package's `concepts.md`) and "Permission editors and viewers"
  (`EditorsReference`, mirroring its nine per-surface help docs) — a split that follows the base
  package's own, since `concepts.md` is shared between the v17 and v18 lines (v18 adds only the Library
  start-node bullets) while the per-surface docs went 5 → 9. Until issue #9 these two were the tools
  `uap_explain_concepts` and `uap_explain_editors`; a test asserts neither id is registered any more and
  that no model-visible text names them.
  The editors content is ordered **boundaries-first** (how to choose, then the three contrast pairs, then the
  eight surfaces) because the failure to prevent is not "cannot describe a screen" but "confidently
  describes the wrong one of eight similarly-named screens". `EditorSurface.NotThis` is load-bearing:
  a test asserts every surface names *another* surface as the alternative. Keep it that way — do not let
  it decay into eight blurbs.
- **Start nodes are applied by the tools, not by the resolver.** Umbraco checks start nodes *before* any
  permission, but the base package's resolvers (`ResolveAsync`, `ResolveForRoleAsync`, `ResolveCreate*`)
  answer from entries alone — the base applies start nodes only in its viewer controllers. So the explain
  tools ask `IStartNodeReachResolver` (over the base's public `IStartNodeAccessService`, 18.3.0+) and, when
  it returns a reach, report `Blocked (start nodes)` with the permission-only result in
  `IfInsideStartNodes` and the reach in `StartNodes`. Rules worth keeping:
  - A blocked answer **never carries a fix**: no permission entry can change a start-node block, so
    `suggestFix` is skipped.
  - **N/A wins over blocked** (Library), and **structurally "Not applicable" wins over blocked** (document
    types), mirroring the viewers.
  - **The All Users group is never blocked**, and an unknown subject or unreadable node path is never
    claimed as blocked (`null` = not blocked *or* cannot tell).
  - **The node's path is read once per tool call**, with `IStartNodeReachResolver.GetNodePath` (one
    multi-type `GetAllPaths`; `-1` for the virtual root; `null` = cannot tell), and handed to every
    `ForUserAsync` / `ForUserGroupAsync` as `nodePath`. Rosters used to read it again per user group. A
    caller that already holds a path passes it: `LibraryItemNameResolver` uses each search result's `Path`.
  - **Library creation is section-wide**: blocked only when the subject has no element start node at all
    (`ForLibraryCreateAsync`), which is every group but Administrators right after an upgrade from Umbraco 17
    or earlier. Base 19.0.0 and Umbraco 19 call the Library's start nodes **element start nodes**; every
    model-visible text says so (`ModelVisibleText_SaysElementStartNodeAndNoUmbraco18Upgrade`).
  - **A group's own start node is not the whole story.** Users combine the start nodes of all their groups,
    and a permission from one group also applies inside a start node another group provides. So rosters
    keep a flagged group in its allowed/denied list, ALSO list it in `BlockedUserGroups`, and attach
    `StartNodeNote` (`StartNodeReach.RosterNote`); both are `null` when nobody is flagged, so unaffected
    answers read exactly as before. Dropping the group's result instead was caught in review: it would
    tell the copilot a "Publishers" group with no start node cannot publish, while every member can. The
    `library-no-start-node` audit finding says "on its own" for the same reason — never "no effect".
  - **In content rosters, a group with no start node at all is flagged apart.** It is blocked on every node
    by design (the stock "Sensitive data" group only adds rights), so the full caveat on every content
    roster was noise. A blocked reach with no start nodes in effect goes to `NoStartNodeUserGroups` with the
    shorter `StartNodeReach.NoStartNodeRosterNote`, which tells the model to mention it only when the
    question is about one of those groups. **Library rosters deliberately keep the full note**: there, no
    element start node is every group's state after an upgrade, the key fact rather than noise.
- **Lookups of others need the Users section.** The base gates its Access Viewer, by-role and audit
  endpoints behind `SectionAccessUsers` so a user cannot inspect someone else's permissions; the tools call
  the services directly, so `IPermissionLookupGuard` re-applies that gate. `current-user` is always allowed;
  `user`, `user-group`, `all-user-groups` and the whole audit are refused without Users-section access.
- **User group arguments are resolved by name, never trusted as an alias.** The model only ever sees user
  groups by display name ("Writers"), so it passes that as `userGroup` (called `userGroupAlias` before
  19.0.0, which invited the one form the model never sees). The base package treats an
  unknown alias as a group with no entries, so the call silently resolved as "nothing allows it" — and the
  start-node check could not find the group either. Found in the live copilot check (2026-11-09): "why can't
  Writers edit this page?" got a confident, wrong "they have no entries". `UserGroupDirectory.Resolve` maps
  an alias or display name (case-insensitive) to the real alias, in this order: "All Users" or `$everyone` →
  `$everyone`; a real group's alias (unique, so it settles any ambiguity); a display name, **refused with
  the candidates and their aliases when more than one group has it** (never the first match); "everyone" →
  `$everyone` **only when no real group answers to it**, so the shorthand never hides a real "Everyone"
  group; anything else is refused with the list of real groups. Every tool that takes a user group runs it
  first.
- **Per-call state lives in the call, never in a tool field: one directory and one presenter per call.**
  Umbraco AI creates the tools once, so they are singletons that may run concurrently. The presenter used to
  be a singleton too, with a user-group-name map built on first use and never refreshed: a group renamed
  later kept its old name and a new group showed its raw alias until a restart (issue #20). Now each call starts with
  `UserGroupDirectory.LoadAsync` (pages the user groups once — it also replaced up to three separate pagings
  per call) and `IPermissionPresenterFactory.Create(domain, groups)`, and hands both down through its private
  methods as parameters, never fields. The presenter memoizes node names per instance (one answer names the
  same few nodes in every reasoning line), and `RememberNames` takes names a caller already holds. Both live
  exactly one call, so a rename always shows in the next answer.
- **The virtual root is a label as a field, "the … Default permissions row" in a sentence.** Fields that
  name the row (`Node`, `SetOn`) keep "Default permissions" / "Default permissions (Library)"; the
  presenter's sentences use `GetNodeNameInSentence` ("the Default permissions row", "the Library's Default
  permissions row"), decided on the key so a real node with that name keeps its own name.
- **Platform limit found in the live check (Umbraco.AI 18.3.1, still so in 19.0.0-rc.1): no copilot in the Library section.** So the
  Library half of the grounding never fires in practice, Library questions arrive from other sections, and
  the model never has a Library node's key. It used to ask the editor for one (editors don't know keys);
  `uap_explain_library_access` now takes `nodeName`, resolved by `LibraryItemNameResolver`.
- **Library name lookup never guesses, and never leaks.** Exact name (case-insensitive) → that node;
  several exact, or only similar names → `LibraryItemCandidates` (max 10, with kind and folder path) for
  the model to put to the editor; nothing → `AccessError`. The search is Umbraco's
  `IEntitySearchService.Search(IEnumerable<UmbracoObjectTypes>, query, …)` — the multi-type overload, safe
  for `ElementContainer`; it includes trashed nodes, so they are filtered out. An asker without the Users
  section only matches nodes their element start nodes don't hide (`NotVisible`); browse-only folders above
  a start node stay findable, and an unknown asker finds nothing.
- **The content tool takes names too (19.0.0, X4): `nodeName` and `user`.** Live test 2026-12-07: "Why can't
  Rita update Blog?" from a dashboard got "send me the GUID keys". `nodeKey` and `userKey` are now optional;
  a key always wins over a name, a name is resolved once at the top of `ExecuteAsync`, and everything after
  runs exactly as for a call by keys (`nodeKey` is threaded as a parameter, like the Library tool). Neither
  key nor name → `AccessError`. `user` is read only for `subject=user`, so a stray name never turns a
  current-user question into a lookup of someone else.
  - `ContentNodeNameResolver` mirrors the Library rules: exact (case-insensitive) → key; several or only
    similar → `ContentNodeCandidates` (max 10, with the pages it sits under, or "Content root"); trashed
    nodes dropped before counting; an asker without the Users section only matches what their content start
    nodes don't hide, read off each search result's own `Path`.
  - `UserNameResolver` matches name, username or email; several exact (two "Rita"s) or only similar →
    `UserCandidates` (name, username, email), never the first match. Between those two steps, a first name
    counts (live check 2026-12-09: "Rita" for the only "Rita Restricted" cost a confirmation round trip): ONE
    user whose name holds the text as a whole word is that user ("Margarita" is not "Rita"); two or more are
    candidates. Content and Library node names keep the stricter exact-or-candidates rule. **Refused without the Users section**
    with `PermissionLookupGuard.OtherSubjectRefusal`, before anything is read (existence is already a lookup
    of others). It searches through `IUserService.FilterAsync` **as the asker**, so Umbraco's own Users-section
    visibility applies (only administrators see administrators). The filter matches names and usernames,
    not emails, so an email also goes through `GetByEmail` — and is kept only when `FilterAsync` on that
    user's username shows the asker that user too; otherwise the email path would get round the visibility.
  - **The Library tool takes `user` too (19.0.0, B6)**, with the same `IUserNameResolver` and the same rules
    (key wins; read only for `subject=user`; refused without the Users section — the tool's guard refuses
    the user subject before the name is read). Both aspects, including the section-wide element-type one.
- **The top of the tree and the recycle bin: `place` (19.0.0, B6, AI issue #13).** Both explain tools take
  `place` = `node` (default) | `root` | `recycle-bin`; with `root` or `recycle-bin` any `nodeKey`/`nodeName`
  is **ignored, never looked up** (the model chose the place on purpose; a lookup could only fail or pick
  the wrong target). Source: base `help-docs/en/concepts.md` "The Default permissions row" (base 76aba98,
  PR #81) and the enforcement in base PR #76 (0e474e3, `AuthorizeRootAccessAsync`/`AuthorizeBinAccessAsync`):
  both places are checked with Umbraco's `HasPathAccess` first (only **root access** reaches `-1` or the
  bin), then every requested verb must be allowed by `ResolveAllAsync(user, VirtualRoot, [VirtualRoot],
  verbs)`. The tools do exactly that:
  - `root` runs the ordinary node/type-create flow at the virtual root with path `[VirtualRoot]` and node
    path `-1`, so the answer is named "Default permissions" / "Default permissions (Library)", start nodes
    block it the usual way, and `suggestFix` simulates on the row when not blocked. The Library root is
    `LibraryNodeKind.Unknown`: no N/A claims there.
  - `recycle-bin` resolves **only** Delete, Move and Read on the row and returns `RecycleBinExplanation`
    (actions "Empty the recycle bin" / "Delete permanently" → Delete; "Restore" → Move + Read, each with
    the subject's result; the per-permission verdicts; `Rule`; `StartNodes`) or, for all-user-groups,
    `RecycleBinRoster` (actions without results — a user's permissions combine across groups, so a
    per-group verdict on a two-permission action would be wrong — plus one `AccessRoster` per permission).
    The bin never carries a fix; the description sends the model to `place=root` with `suggestFix` (same
    row). `type-create` + `recycle-bin` is an `AccessError`; the Library's element-type aspect ignores
    `place` (already section-wide). The wording lives in `Services/RecycleBinAnswers.cs`.
  - `StartNodeReachResolver.GetNodePath` maps `Constants.System.RecycleBinContentKey` /
    `RecycleBinElementKey` to Umbraco's own `RecycleBin*PathPrefix` (`-1,-20` / `-1,-22`), no lookup;
    classifying that path is what blocks a user whose combined start nodes do not include the root.
  - The knowledge gained a "The Default permissions row" section mirroring that `concepts.md` paragraph;
    its last sentence spells out "start nodes are still checked first" for these places (root access only,
    from `HasPathAccess` and the base start-node design spec). The grounding only lists "the top of the tree
    and the recycle bin" among the topics to look up — never the rules.
- **Only the contract is public; the tools and every service are internal (19.0.0).** Public: the three
  args records and their enums, the returned models, `AdvancedPermissionsReadScope`,
  `AdvancedPermissionsKnowledgeSet`, `AdvancedPermissionsAiComposer`. Everything else is `internal`,
  including the internal-only models (`AuditFinding`, `AuditReport`, `RemediationOption`,
  `RemediationActionKind`, `LibraryItemLookup`, `ContentNodeLookup`, `UserLookup`, `PermissionDomain`,
  `LibraryNodeKind`). The tools are
  `internal sealed` **with a public constructor**: a public tool could not stay public anyway, because its
  public constructor cannot take internal services (CS0051), and Microsoft DI only uses public constructors.
  Umbraco still finds them: its `TypeFinder` reads `Assembly.GetTypes()` (every type but nested-private
  ones), and Umbraco AI collects tools, scopes and knowledge sets by `IDiscoverable` + attribute through the
  `TypeLoader`. The scope and knowledge set would work internal too; they stay public as the stable things a
  site refers to. NSubstitute needs `InternalsVisibleTo DynamicProxyGenAssembly2` (csproj) to proxy the
  internal interfaces, and an xUnit theory cannot take an internal type as a parameter (CS0051 on a public
  test method) — pass the enum's name and parse it. `PublicSurfaceTests` holds the exported-type allow-list
  (with the reason per group) and checks each `[AITool]` is a top-level class with exactly one public
  constructor; a new public type has to be added there deliberately.
- **The model-visible type list is guarded.** `ToolSchemaTerminologyTests.ModelVisibleTypes_ListIsComplete`
  reflects over the models namespace and fails if a model type (public or internal) is neither
  terminology-checked nor explicitly excluded with a reason. Adding a returned type therefore forces a decision. This was added
  after the list had quietly fallen behind. The shared `.github/actions/build-package` Test step also reads
  the TRX results and fails unless more than zero tests executed, because a `dotnet test` that runs nothing
  reports success.

- **Namespace collision with `Umbraco.Cms`**: the project namespace is
  `Umbraco.Community.AdvancedPermissions.AI`, so the compiler sees `Umbraco` as a parent namespace.
  Keep all `Umbraco.Cms.*` access in `using` directives (or use `global::Umbraco.Cms...`), never
  inline fully-qualified inside a class declared in this namespace.
- **Versioning**: MinVer, `v`-prefixed tags (`v19.x.x` on `main`, `v18.x.x` on `v18/main`, `v17.x.x` on
  `v17/main`); `MinVerMinimumMajorMinor` is 19.0 here. Cutting a release = pushing a tag;
  `publish.yml` does the rest. Ask before tagging/pushing (maintainer preference; no auto-commit).
- **Reference source**: the Umbraco 19 source is `C:\GitHub\UmbracoVersions\v19\src` (tag
  `release-19.0.0-rc3`; read it, never switch it). The older v17 backoffice clone is on the **D:** drive —
  `D:\github\UmbracoVersions\v17\Umbraco-CMS\src\Umbraco.Web.UI.Client` (a v13 tree sits alongside it).
  An earlier version of this file claimed no clone existed, because only `C:\GitHub` had been checked.
  For backoffice *contracts* rather than UI source, the `Umbraco.Cms.Core` XML docs in the NuGet cache
  are quicker and are versioned to what actually restores
  (`~/.nuget/packages/umbraco.cms.core/<ver>/lib/net11.0/Umbraco.Core.xml`) — that is how the
  `IEntityService` overloads used by `ElementTreeResolver` were confirmed. Never read `node_modules`.
- **Definitions live in the knowledge set; only style lives in the prompt.** The rule for where
  something goes: **if the answer depends on live data it is a tool; if it does not, it is knowledge.**
  The conceptual reference (model, precedence, scopes, the Default permissions row with the root and
  recycle bins, Priority Override, Insert Options, start nodes, backoffice navigation) and the editors guide are knowledge: `Knowledge/ConceptsReference.cs` and
  `Knowledge/EditorsReference.cs` hold the structured records (`PermissionConcepts`, `EditorGuide`, now
  `internal`) and render them to markdown; `AdvancedPermissionsKnowledgeSet` exposes them as two items.
  How Umbraco AI uses it (researched in `Umbraco.AI.Core` 18.3.1): the set is auto-discovered and active
  for **every** chat request on the site — no composer code, no agent setup, no tool scope. Each item's
  name and description are listed in the system prompt under "Available On-Demand Context Resources", and
  the model fetches the body with the built-in `get_context_resource`, a system tool every agent always
  has. So the model **still decides when to fetch**: the always-on `ConceptsGrounding` (~650 tokens)
  keeps only what knowledge *cannot* deliver — terminology and readability rules (they govern every
  sentence, including paraphrases of tool output), the read-only stance, and **a pointer at each item by
  name** (`ConceptsItemName`, `EditorsItemName`). That pointer is load-bearing — the bug it fixes was the
  model answering confidently and wrongly without realising it needed a reference. The item
  descriptions matter for the same reason: they are what the model reads before deciding to fetch. The
  item **keys** (`concepts`, `editors`) seed Umbraco's deterministic resource id: never rename them. A
  test renders every string field of the records, so a field added but not rendered fails.
  `DocumentGrounding` (~300 tokens, tool nudges + `suggestFix`/`GrantedBy`/`Caution` rules) is *appended*
  on document conversations, making those a strict superset, contributed as one part. When adding a
  definition, put it in the knowledge — never back into the prompt (a test enforces this). The terminology
  tests cover the knowledge text too (set and item descriptions, and both bodies).
- **What the package does not control: a boundary, never a description (19.0.0, B7).**
  `PermissionConcepts.NotControlled` ("What Advanced Permissions does not control") names Umbraco's own user
  group settings that decide access without any entry: Document Blueprints ("Select document blueprint start
  node" / "Allow access to all document blueprints"), "Languages" ("Allow access to all languages") and
  "Allow editing shared content", all under the user group's "Assign access" box. The labels are verbatim from
  Umbraco's `Umbraco.Web.UI.Client/src/assets/lang/en.ts` (`release-19.0.0-rc3`: `user_*`, `treeHeaders_languages`,
  `user_assignAccess`, and the help text placing the "Document Blueprints" tree in the Library section); the
  base help docs say nothing about them. **By the user's decision it states only the boundary** (not entries,
  so the Permissions Editor cannot fix it; here is the setting) and never how the settings behave: that is
  Umbraco's knowledge, would contradict Umbraco's docs or a site's own AI context when Umbraco changes, and
  goes stale. **Base 19.0.0 then documented three of these itself, so they are now mirrored, and no
  further than the base goes:** `PermissionConcepts.DocumentBlueprints` ("Creating Document Blueprints", base
  #69: the permission plus Document Blueprint access), `PermissionConcepts.SharedContent` ("Shared content in
  multilingual sites"), and Transfer to Library (Create + Publish on the target folder, in the Library
  Permissions Editor surface), plus the Access Viewer's dimmed Create Document Blueprint cell. The grounding
  and the concepts item description carry the pointer "what the package does not control (Document
  Blueprints, languages)" only.
- **Create Document Blueprint also needs Document Blueprint access, and the content tool says so (19.0.0).**
  Mirrors the base Access Viewer (base #69, `blueprint-access.ts`): `IStartNodeReachResolver.HasDocumentBlueprintAccessAsync`
  reads `GetScopeFor…Async(…, StartNodeTree.DocumentBlueprint)` and maps NoAccess → `false`, NotApplicable or
  an unknown subject → `null` (say nothing), anything else → `true`; All Users is never asked. The Create
  Document Blueprint verdict keeps its **"Allowed"** result (the viewer shows the allowed permission too)
  and gets `AccessVerdict.DocumentBlueprintAccess`, the base's own reasoning text from
  `Services/DocumentBlueprintAnswers.cs`, with the viewer's subject name replaced by "this user" / "this user
  group" (a group also gets `StartNodeReachResolver.GroupNote`). The warning ("won't appear in the
  backoffice") is only for allowed + no access. **No note when content start nodes block the node**: the
  blocked result has its own reason and remedy, and "Allowed here, but…" would contradict it. The access is
  read only when Create Document Blueprint is in the answer. Rosters keep each group's result and list the
  groups without the access in `AccessRoster.NoDocumentBlueprintAccessUserGroups` with
  `DocumentBlueprintAnswers.RosterNote`, on the Create Document Blueprint line only. The description tells
  the model to relay the note and never say the editor can create a blueprint when it says the action won't
  appear (`ExplainAccessBlueprintTests`).
- **Grounding text mirrors the base package UI**: the grounding in
  `Context/AdvancedPermissionsGroundingContributor.cs` hard-codes base-package UI labels and navigation
  (e.g. "Users section", "Content Permissions", "Permissions Editor") so the copilot can explain *how* to
  change permissions in the backoffice. Source of truth is the base repo's
  `src/Umbraco.Community.AdvancedPermissions.Client/help-docs/en/*.md` and `src/.../manifests.ts` (menu/
  section registration). If those labels or the navigation change, update the grounding string and its tests
  to match. The grounding must also **define** the concepts, not just name them — `help-docs/en/concepts.md`
  is the definitional source and settles disputes. Two the copilot got wrong when left undefined: *unset*
  means inherit (there is no `Inherit` state — no entry is stored, and it denies only when nothing up the
  tree allows), and *Priority Override* is a per-entry flag for when a user's **groups** disagree, **not** an
  ancestor-versus-descendant conflict. Insert Options invert the default (creatable unless filtered/denied).
- **Editor-facing terminology**: the copilot must talk like an editor, not the data model. A record is an
  **"entry"** (never a bare "Allow"/"Deny" noun — say "a Deny entry", or say what is denied: "deleting is denied"); an
  action is a **"permission"** ("the Delete permission", not bare "Delete"); the collections are **"user
  groups"** (never "roles"); **"node"** stays as the generic content word. "entry" beats "rule" because the
  base package's `concepts.md` uses "entry" and not "rule". Enforced in the grounding string
  (`AdvancedPermissionsGroundingContributor`) and the baked sentences in `PermissionPresenter`
  (`ToRemediationAsync`, `BuildFriendlyMessage`, `GroupsText`) — keep both in step, with tests.
- **Terminology reaches the schema, and stops at the base package.** Before 17.0.0 the rule covered only
  prose; the *values* said `role`. That was the same fluent counter-example the prose rule exists to
  prevent — the model was ordered never to say "roles" while being made to type `subject: "role"` and
  `roleAlias` — so the model-visible schema was renamed: `ExplainSubject.UserGroup`/`AllUserGroups`,
  `AuditScope.UserGroup`, `UserGroupAlias`, and the returned `UserGroup` / `AllowedUserGroups` /
  `DeniedUserGroups` fields. `ToolSchemaTerminologyTests` reflects over every model-visible type to hold
  it, and `roleAlias`/`all-roles`/`scope=role` are banned phrases in the descriptions.
  **19.0.0 took it one step further:** the content tool's `verb` became `permission` (the Library tool
  already said so; "the Delete permission", never a verb), and `userGroupAlias` became `userGroup` on all
  three tools, since it takes a display name or an alias. The schema names are the camelCase property
  names (`Umbraco.AI.Core.Constants.DefaultJsonSerializerOptions`), so the C# properties are `Permission`
  and `UserGroup`. `ToolSchema_UsesPermissionNotVerb` / `ToolSchema_UsesUserGroupNotAlias` read the schema
  Umbraco AI actually generates (`AIJsonUtilities.CreateJsonSchema` with those options), and
  `ModelVisibleText_NeverSaysVerbOrUserGroupAlias` checks every description, `[Description]`, grounding
  variant, knowledge text and every string literal in the package's IL (where the error messages live) for
  a whole-word "verb" or `userGroupAlias`.
  **The boundary is deliberate**: the base package's API is role-named throughout
  (`AdvancedPermissionEntry.RoleAlias`, `ResolveForRoleAsync`, `ContributingRole`, `EveryoneRoleAlias`),
  so internals that carry one of its values keep the name — `AuditFinding.RoleAlias`,
  `RemediationOption.RoleAlias`, local `roleAliases`, the private `ExplainRoleAsync`/`TypeCreateAllRolesAsync`.
  Neither `AuditFinding` nor `RemediationOption` is ever serialized; the presenter converts them first.
  Renaming those would hide where the value came from. When adding a tool arg or a returned field, use
  "user group" and "permission"; when calling the base package, "role" and "verb" are correct (internal
  parameters such as `verb` and `userGroupAlias`, after the name has been resolved to an alias, stay).
- **Scope strings are label + meaning, both sourced**: `GetScopeText` pairs the Permissions Editor's own
  dropdown label (base repo `src/.../localization/en.ts` → `scope_thisNodeOnly` etc.) with the plain-English
  meaning taken verbatim from the base repo's `help-docs/en/concepts.md` — e.g. "This node only (the node
  itself, not its children)". The label anchors the copilot to what the editor sees on screen; the meaning
  spares them from knowing what it reaches. Never invent either half. `GetScopeLabel`/`GetScopeGloss` are
  the private halves; the grounding carries the same three meanings.
- **A remediation must explain itself**: removing a Deny entry only grants access because something *else*
  already allows it (an unset permission inherits, and denies only when nothing up the tree allows it), so
  `PermissionRemediator` captures the deciding Allow from the
  confirming re-resolution into `RemediationOption.GrantedBy`, and the presenter renders it as the
  "…because the X user group has an Allow entry …" clause. Never let the copilot assert a removal "would
  then be allowed" without that clause. `AccessRemediation.Caution` carries the Priority Override warning
  (it wins even over a Deny entry, so reviewers see a Deny that is silently not in effect) — the grounding
  requires relaying it and treating removal as the preferred fix.
