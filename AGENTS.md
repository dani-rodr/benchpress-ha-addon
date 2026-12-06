# AGENTS.md

Guidance for AI coding agents working in this repo.

## What this is

A Home Assistant add-on (C#, .NET 10) that polls the Benchpress REST API and pushes notifications through HA.
It is a port of `~/ai-gemini-code-quality/scripts/bp-notify.py`. When behaviour is unclear, that script and
`~/ai-gemini-code-quality/NOTIFICATIONS.md` are the reference. User-facing docs are in `README.md` and `DOCS.md`
(the add-on's Documentation tab).

## Commands (always through mise)

- `mise run build`, `mise run test`, `mise run format`
- `mise run docker`: builds the add-on image the way HA does. Run it after touching `Dockerfile`, `build.yaml`,
  the `.csproj`, or anything that affects trimming.
- `mise run once`: polls real Benchpress. Needs `BP_CLIENT_ID` and `BP_REFRESH_TOKEN`, and **consumes and rotates**
  the refresh token (saved to `./data/benchpress.json`). Run it only when the user asks.
- Never run `mise run auth` yourself. It needs the user's browser sign-in.

## Rules

- **Read-only on Benchpress.** Only GET endpoints plus `POST /runs/status` (a read). Never mark notifications read,
  never launch or cancel anything. The OAuth scope is `read`.
- **Privacy**: pushes and logs carry only slugs, statuses and counts. Never put ticket text, comment bodies,
  reviewer names, tokens or the full options in a push or a log line.
- **Token rotation**: a refresh token dies when used. Save the rotated token before using the new access token
  (`AccessTokens.RefreshAsync`). Never use the same token in two places.
- **Stay on .NET 10** until the HA host's VM CPU type is x86-64-v2 or newer. .NET 11 requires x86-64-v2, and the
  user's HA OS VM (KVM, `kvm64` CPU) is v1: the .NET 11 SDK segfaulted (exit 139) while HA built the image.
- **Trimming**: the binary is published trimmed (`PublishTrimmed`), and reflection-based JSON is off. New JSON types
  need a `[JsonSerializable]` entry in the right `JsonSerializerContext`. `TreatWarningsAsErrors` is on, so trim
  warnings (IL2026 and similar) fail the build.
- **Wording and tags** match bp-notify.py (`<group>-runs-<slug>`, `<group>-review-<slug>`, `<prefix>: <slug>`).
  The phone's notification replacement depends on the tags, so don't change them casually.
- **Options**: a new option goes in `config.yaml` (`options` + `schema`), `AddonOptions` (with the same default),
  `AddonOptions.EnvNames`, and the `DOCS.md` table. `AddonOptionsTests` checks the first three agree.
- Tests use `FakeApi`/`Harness` (`tests/BenchpressNotify.Tests/Fakes.cs`) and a `FakeTimeProvider`. Tests make no
  network calls.

## Releasing a version

Bump these together (a test checks that they match): `version` in `config.yaml` and `<Version>` in
`Directory.Build.props`. Then add a `## <version>` entry at the top of `CHANGELOG.md`, run `mise run test` and
`mise run docker`, and commit. HA offers the update once the commit is pushed to `main`.
