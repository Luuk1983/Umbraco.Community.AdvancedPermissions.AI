# Release checklist — Advanced Permissions for Umbraco (AI companion)

Repo-specific release notes that complement the generic **`nuget-pre-release`** skill. The skill
owns the phase-by-phase workflow; this file records what only this package knows.

## Release model

- **Personal GitHub package** (owned by Luuk Peters), **not** a Proud Nerds package.
- Both `ci.yml` and `publish.yml` build the package through one composite action,
  `.github/actions/build-package`. Change what ships **there**, never in a workflow, or the pull
  request check stops verifying what publishing does. It also checks the produced `.nupkg`: that it
  carries `umbraco-package.json` and the `lang/*.js` files, and that its dependencies' upper bounds
  are plain stable versions. The release path deliberately builds the package project alone, not the solution,
  so a TestSite problem cannot fail a run after the tag is public.
- Published from **GitHub Actions** (`publish.yml`), versioned by **MinVer** from a `v`-prefixed git
  tag (`MinVerTagPrefix=v`, auto-increment minor, minimum `19.0`). Cutting the release = pushing the tag.
- **Cut the release manually in GitHub** by default, for control. Ask before anything tags/pushes.
- **Post-release: N/A.** Do **not** invoke `nuget-post-release` (that is for Proud Nerds packages on
  Azure DevOps). The next version comes from the next tag.
- **Independent cadence** from the base package: this add-on ships its own `v*` tags; its MAJOR
  tracks the shared CMS major (19.x on `main`). The v18 line is maintained on `v18/main` and the v17
  line on `v17/main`, and both still publish from there — `ci.yml` runs on PRs to `main` **and**
  `*/main`, and `publish.yml` fires on any `v*.*.*` tag regardless of branch.
- **Release-line policy (decided 2026-12-07):** v17 is still the most important line. A change lands on
  `v17/main` first and is forward-ported to `main` (v19). `v18/main` is frozen: security fixes only, or
  by an explicit decision.

## Dependency hygiene

Central versions live in `Directory.Packages.props`:

- `Umbraco.Community.AdvancedPermissions` is pinned `[19.0.0,20.0.0)`. Keep the upper bound a
  **plain stable version, never `20.0.0-0`**: a `-0` bound packs fine locally but **nuget.org rejects it
  at push time** (`400 BadRequest: invalid Version: '19.0.0-0'`), which used to fail the release tag
  rather than any test. The published base package's own nuspec uses plain `[19.0.0, 20.0.0)`
  bounds — that form is proven.
- **The floor may be a prerelease; the upper bound may not.** Until Umbraco 19 is released there is no
  stable base or Umbraco AI to depend on, so a release candidate must require, for example,
  `19.0.0-rc.2`, and nuget.org accepts that. So the composite action's **Verify the package's dependency
  bounds** step rejects a prerelease marker **in the upper bound only** (the part after the comma, or the
  version of an exact `[x]` pin). Until 19.0.0-rc.1 it rejected a prerelease anywhere, which would have
  failed every pull request of the v19 line.
- **A stable release needs stable floors, and NuGet enforces it.** Packing a stable version with a
  prerelease dependency fails with NU5104 (warnings are errors in this repo). So before tagging
  `v19.0.0`, raise both floors to the stable 19.0.0 releases and re-derive the CMS floor below. The same
  error shows up locally when an uncommitted tree sits on a stable tag (MinVer then reports that tag's
  version); check such a tree with `dotnet pack ... -p:MinVerVersionOverride=19.0.0-rc.1`.
- The **19.0.0** base floor is the base's first stable Umbraco 19 release. It renamed
  `StartNodeTree.Library` to `StartNodeTree.Element` (so the code no longer compiles against an rc.2 floor),
  added `StartNodeTree.DocumentBlueprint`, and its `concepts.md` is the one the knowledge text mirrors
  (element start nodes, Creating Document Blueprints, shared content). It carries everything the v18 floor (18.3.1)
  was chosen for: the Library permission APIs, `IStartNodeAccessService`, and the root and recycle-bin
  security fix. On v19 the base's contract types live in `Umbraco.Community.AdvancedPermissions.Abstractions.*`
  (they were `...Core.*` on v17 and v18); `Core.Services` kept its name.
- `Umbraco.AI.Startup` (the package's only other dependency) is pinned `[19.0.0,20.0.0)` — same plain
  upper bound; Umbraco.AI majors track the CMS major. The **19.0.0** floor is the first stable Umbraco AI
  release for Umbraco 19; it has the knowledge sets the package's reference text ships as. It must be
  **Startup, not `Umbraco.AI.Core`**:
  Core alone packs fine, but it ships a property value converter that Umbraco type-scans and that
  needs `IAIContextService`, which only Startup's composer registers — so a site without the Umbraco AI
  runtime failed to boot in Development. Startup flows Core, which the code compiles against. Not the
  `Umbraco.AI` meta package either: it also pins the backoffice static assets, and our low floor would
  hold that UI back while another package lifts the runtime. The composite action's dependency check
  names `Umbraco.AI.Startup`, so a regression to Core fails the pull request. The `Umbraco.AI.*`
  TestSite packages are pinned to the 19.x line but never flow into the nupkg.
- The TestSite's `Microsoft.EntityFrameworkCore.Sqlite` pin must **exactly** match what the pinned
  `Umbraco.Cms` references. A lower patch fails restore under `TreatWarningsAsErrors` (NU1605 package
  downgrade); a higher one triggers an MSB3277 assembly-version conflict. Bump the two together.
- The package declares **no** direct `Umbraco.Cms.*` — its floor is implicit and **computed** from the
  dependencies' nuspecs. Today that is **19.0.0**: `Umbraco.AI.Startup` 19.0.0 (what our floor resolves to)
  requires `Umbraco.Cms.* [19.0.0, 19.999.999)` and the base package 19.0.0 requires `[19.0.0, 20.0.0)`.
  Re-derive it each release rather than repeating it (on the v17 line it was documented as 17.4.2 for a
  while, which was wrong), and keep the README's Requirements section in step. The only explicit
  `Umbraco.Cms` pin (TestSite) must stay at or above that floor.
- **Umbraco AI's upper bound is a hard install ceiling**: its `19.999.999` cap on `Umbraco.Cms.*`
  means this package cannot install on Umbraco 20 no matter what the base-package bound allows. The
  README says so explicitly; keep that statement accurate when Umbraco.AI moves.

## Security settings

What the repository has switched on, so it is not switched off by accident. All of it is in the
repository settings and none of it is in a file:

- **Private vulnerability reporting**, which [`SECURITY.md`](SECURITY.md) tells reporters to use.
- **Dependabot alerts and security updates.** GitHub raises both on the default branch only, so a
  fix for 17 or 18 is a backport by hand, like any other security fix.
- **Secret scanning and push protection.**
- **CodeQL**, default setup: C#, JavaScript and TypeScript, and the workflows.
- **The `production` environment** needs the owner's approval, and deploys `v*` tags only. So a
  tag waits in the Actions tab until it is approved there, and only then publishes to NuGet.
  Removing the reviewer undoes the gate alone.

**Handling an alert.** If refreshing a lock or restore within the existing ranges gives a patched
version, do that, without moving the base package or Umbraco AI off the floor. If a parent pins the
vulnerable version exactly, dismiss the alert as **tolerable risk** and name the parent. A CodeQL
"missing CSRF token" warning on a Management API controller is core's model (the backoffice token is
a `__Host-umbAccessToken` cookie with `SameSite=Strict`); dismiss it as won't fix.

Every action in `.github` is pinned to a commit SHA with its version in a comment, so a moved tag
cannot change what a release runs. `.github/dependabot.yml` updates them monthly, on each release
line; it says why NuGet gets no version updates. `.github/actions/build-package` writes a CycloneDX
SBOM on every build, with the tool pinned there and updated by hand. `publish.yml` keeps it on the run
and attaches it to the GitHub release when one exists for the tag, so make the release before or
when pushing the tag if it should carry the SBOM. The reasoning is in the base package's repository,
`docs/superpowers/specs/2026-12-21-security-hardening-design.md`.

## Release notes

`publish.yml` publishes to NuGet only and **does not create a GitHub release**. Releases are created
by hand in the GitHub UI, for stable versions only, so beta and rc tags do not clutter the releases
list. Use the UI's "Generate release notes" button for a starting body (it is built from merged PR
titles), and pick the previous **stable** tag as the comparison base so the notes cover everything
since the last real release rather than since the last rc. No `CHANGELOG.md`, no
`<PackageReleaseNotes>`.

## First-publish prerequisites (one-time repo settings)

`publish.yml` uses NuGet **trusted publishing** (`NuGet/login@v1`) and a `production` environment:

- Configure a trusted-publishing policy for `Umbraco.Community.AdvancedPermissions.AI` on nuget.org
  bound to this repo's `publish.yml`. Because the package ID has **never been published**, there is
  no package to attach a policy to — it must be created **in advance** using nuget.org's
  package-ID-**pattern** form, before the first push. Getting this wrong fails the release tag.
- Create a `production` GitHub environment and the `NUGET_USER` secret (both exist).
- Optional but cheap insurance: push a prerelease tag first (e.g. `v19.0.0-rc.1`) to prove the whole
  pipeline — trusted publishing, environment gate, push — before the real `v19.0.0`. A prerelease
  tag gets no GitHub release; that is created by hand for the stable version (see Release notes).

## Documentation to keep in sync

- `README.md` — the copilot tools and example prompts; keep in step with the actual `[AITool]`s
  (currently **three**: `uap_explain_access`, `uap_explain_library_access`, `uap_audit_permissions`),
  with the knowledge set's two items ("Permission concepts", "Permission editors and viewers"), and with
  the audit's four `domain` values. Prerequisites must state the correct Umbraco floor (**19.0.0+**
  today), `Umbraco.AI` version (**19.0.0+**) and .NET 11. The
  **Setting up Umbraco AI** section is the most load-bearing part of the README — the tools are
  auto-discovered but do nothing until the chat agent's Governance allows the
  `advanced-permissions:read` scope. Re-check that flow against the AI section's UI each release.
  Keep Mermaid out of the README: it is the packed `PackageReadmeFile`, and NuGet.org renders Mermaid
  as raw code. Diagrams live in `docs/architecture.md`.
- `docs/architecture.md` — layering diagram, request trace, and the grounding split. Update the tool
  count and the grounding token figures when either changes.
- **Backoffice localization** ships as `wwwroot/App_Plugins/.../lang/*.js` (en + nl). **One
  label/description pair per tool** — a new `[AITool]` needs a new pair in *both* files or its raw
  key shows in Umbraco AI's "Select Tools" dialog. Nothing compiles these and nothing fails at run
  time, so `ToolLocalizationTests` now enforces it: it discovers the tools by reflection and the
  locales by directory listing, and fails when a pair is missing or the two locales disagree. That
  turns the old silent manual step into a build failure — but keep writing real Dutch, since the test
  checks that a key exists, not that it says anything sensible.
- `CONTRIBUTING.md` — house rules (test-first, read-only, terminology, definitions-live-in-the-tool).
- `umbraco-marketplace.json` — review Description / tags / URLs each release; nothing compiles it.

## Screenshot inventory

`docs/screenshots/README.md` is the shot-list, with the prompts to type and the framing for each.
The README and `umbraco-marketplace.json` reference these filenames:

| File | Required | Shows |
|------|----------|-------|
| `copilot_explain_access.jpg` | yes | The copilot answering "Why can't I delete this page?" |
| `agent_tool_scopes.jpg` | yes | "Advanced Permissions (read)" ticked in the chat agent's Governance |
| `copilot_suggest_fix.jpg` | no | A `suggestFix` answer with its GrantedBy clause |

They are served from `raw.githubusercontent.com/.../main/docs/screenshots/`, so they only resolve
**after** the branch is merged to `main`. If a shot is skipped, remove its marketplace entry and its
README image line — a broken image is worse than a missing one.

## Build / test / pack

    dotnet build
    dotnet test
    dotnet pack src/Umbraco.Community.AdvancedPermissions.AI/

When inspecting the `.nupkg`: README + `package_logo_128x128.png` packed; `Umbraco.AI` +
`Umbraco.Community.AdvancedPermissions` declared as dependencies (no bundled DLLs); and
`wwwroot/.../umbraco-package.json` version synced by the MinVer build target.
