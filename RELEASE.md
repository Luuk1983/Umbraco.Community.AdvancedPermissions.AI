# Release checklist — Advanced Permissions for Umbraco (AI companion)

Repo-specific release notes that complement the generic **`nuget-pre-release`** skill. The skill
owns the phase-by-phase workflow; this file records what only this package knows.

## Release model

- **Personal GitHub package** (owned by Luuk Peters), **not** a Proud Nerds package.
- Published from **GitHub Actions** (`publish.yml`), versioned by **MinVer** from a `v`-prefixed git
  tag (`MinVerTagPrefix=v`, auto-increment minor, minimum `17.0`). Cutting the release = pushing the tag.
- **Cut the release manually in GitHub** by default, for control. Ask before anything tags/pushes.
- **Post-release: N/A.** Do **not** invoke `nuget-post-release` (that is for Proud Nerds packages on
  Azure DevOps). The next version comes from the next tag.
- **Independent cadence** from the base package: this add-on ships its own `v*` tags; its MAJOR
  tracks the shared CMS major (17.x).

## Dependency hygiene

Central versions live in `Directory.Packages.props`:

- `Umbraco.Community.AdvancedPermissions` is pinned `[17.5.1,18.0.0)` (17.5.0 brings `IStartNodeAccessService`; 17.5.1 is the root and recycle bin security fix, so installs never land on a base without it) — keep the floor at a released
  stable base version and keep the upper bound a **plain stable version, never `18.0.0-0`**: a `-0`
  bound packs fine locally but **nuget.org rejects it at push time**
  (`400 BadRequest: invalid Version: '18.0.0-0'`), which fails the release tag, not any test. The
  published base package's own nuspec uses plain `[17.4.0, 18.0.0)` bounds — that form is proven.
- `Umbraco.AI.Startup` (the package's only other dependency) is pinned `[17.2.0,18.0.0)` — same plain
  upper bound; Umbraco.AI majors track the CMS major. The **17.2.0** floor is the first v17 release with
  knowledge sets, which the package's reference text ships as. It must be **Startup, not `Umbraco.AI.Core`**:
  Core alone packs fine, but it ships a property value converter that Umbraco type-scans and that
  needs `IAIContextService`, which only Startup's composer registers — so a site without the Umbraco AI
  runtime failed to boot in Development. Startup flows Core, which the code compiles against. Not the
  `Umbraco.AI` meta package either: it also pins the backoffice static assets, and our low floor would
  hold that UI back while another package lifts the runtime. Check the packed nuspec names
  `Umbraco.AI.Startup` before tagging. The `Umbraco.AI.*` TestSite packages are pinned to the 17.x line
  but never flow into the nupkg.
- The package declares **no** direct `Umbraco.Cms.*` — its floor is implicit and **computed** from the
  dependencies' nuspecs. Today that is **17.4.0**: `Umbraco.AI.Startup` 17.2.0 (what our floor resolves
  to, along with the `Core`/`Persistence`/`Web` 17.2.0 it pins) requires
  `Umbraco.Cms.* [17.4.0, 17.999.999)` and the base package 17.5.1 requires `[17.4.0, 18.0.0)`, so the
  floor is 17.4.0. Re-derive it each release rather than repeating it (it was documented as 17.4.2 for a
  while, which was wrong), and keep the README's Requirements section in step. The only explicit
  `Umbraco.Cms` pin (TestSite) must stay at or above that floor.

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

`publish.yml` pushes to NuGet and **creates no GitHub release**. Pushing a tag publishes the package and
nothing else; a GitHub release is made by hand in the GitHub UI, and only for versions worth listing —
a release per tag would fill the list with every beta and rc. Use the UI's "Generate release notes" for
the body (it summarises merged PRs since the previous release you pick), then curate it. No
`CHANGELOG.md`, no `<PackageReleaseNotes>`.

## First-publish prerequisites (one-time repo settings)

`publish.yml` uses NuGet **trusted publishing** (`NuGet/login@v1`) and a `production` environment:

- Configure a trusted-publishing policy for `Umbraco.Community.AdvancedPermissions.AI` on nuget.org
  bound to this repo's `publish.yml`. Because the package ID has **never been published**, there is
  no package to attach a policy to — it must be created **in advance** using nuget.org's
  package-ID-**pattern** form, before the first push. Getting this wrong fails the release tag.
- Create a `production` GitHub environment and the `NUGET_USER` secret (both exist).
- Optional but cheap insurance: push a prerelease tag first (e.g. `v17.0.0-rc.1`) to prove the whole
  pipeline — trusted publishing, environment gate, push — before the real `v17.0.0`. The rc gets no
  GitHub release, so it stays out of the release list.

## Documentation to keep in sync

- `README.md` — the copilot tools and example prompts; keep in step with the actual `[AITool]`s
  (currently **two**: `uap_explain_access`, `uap_audit_permissions`), and with the knowledge set's two
  items ("Permission concepts", "Permission editors and viewers"). Prerequisites must state the correct
  Umbraco floor (**17.4.0+**) and `Umbraco.AI` version (**17.2.0+**). The
  **Setting up Umbraco AI** section is the most load-bearing part of the README — the tools are
  auto-discovered but do nothing until the chat agent's Governance allows the
  `advanced-permissions:read` scope. Re-check that flow against the AI section's UI each release.
  Keep Mermaid out of the README: it is the packed `PackageReadmeFile`, and NuGet.org renders Mermaid
  as raw code. Diagrams live in `docs/architecture.md`.
- `docs/architecture.md` — layering diagram, request trace, and the grounding split. Update the tool
  count and the grounding token figures when either changes.
- **Backoffice localization** ships as `wwwroot/App_Plugins/.../lang/*.js` (en + nl). **One
  label/description pair per tool** — a new `[AITool]` needs a new pair in *both* files or its raw
  key shows in Umbraco AI's "Select Tools" dialog. Nothing compiles these; nothing fails without them.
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

When inspecting the `.nupkg`: README + `package_logo_128x128.png` packed; `Umbraco.AI.Startup` +
`Umbraco.Community.AdvancedPermissions` declared as dependencies (no bundled DLLs); and
`wwwroot/.../umbraco-package.json` version synced by the MinVer build target.
