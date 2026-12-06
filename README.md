# Benchpress Notify: Home Assistant add-on

[![Open your Home Assistant instance and show the add add-on repository dialog with this repository URL pre-filled.](https://my.home-assistant.io/badges/supervisor_add_addon_repository.svg)](https://my.home-assistant.io/redirect/supervisor_add_addon_repository/?repository_url=https%3A%2F%2Fgithub.com%2Fdani-rodr%2Fbenchpress-ha-addon)

[Benchpress](https://benchpress.g2i.ai/) has no push notifications. This add-on polls the Benchpress API from your
Home Assistant server and pushes the events that matter to your phone through the HA companion app:

- **Runs finished**: one push per launch once every run has settled (`5 runs done: 3 pass, 1 fail, 1 timed out`,
  calibration results, regrades), and a push when a run pauses.
- **Reviews**: decisions (approved / changes requested / rejected), reviewer comments, reviewer assigned/unassigned,
  review sent/withdrawn, pack qualified, prompt/verifier checks ready.
- **Live queue countdown**: a pinned Android live update for every task with queued or running runs. It shows the
  queue position and start ETA, then a running timer with done counts, plus *Benchpress* and *Dismiss* buttons.
- **Catch-up**: if the add-on was down for 2 h or more, the backlog arrives as one summary push.

It is a C# (.NET 10) port of `scripts/bp-notify.py` from the `ai-gemini-code-quality` workspace, and replaces it.
It sends the same tags, wording and payloads, so the phone behaves the same.

Privacy: pushes contain only task slugs, statuses and counts. They never contain ticket text, comment bodies,
reviewer names or tokens. The add-on is read-only on Benchpress (OAuth scope `read`), so it never marks anything read.

## Install

1. Click the badge above, or in HA go to *Settings → Add-ons → Add-on Store → ⋮ → Repositories* and add
   `https://github.com/dani-rodr/benchpress-ha-addon`.
2. Install **Benchpress Notify**. HA builds the image on the server, which takes a few minutes the first time.
3. Sign in once on your PC (needs [mise](https://mise.jdx.dev/)):
   ```sh
   mise install
   mise run auth
   ```
   Open the printed URL, sign in, and copy the `benchpress_client_id` and `benchpress_refresh_token` it prints.
4. Paste both into the add-on's *Configuration* tab. Set `project_id` (the project UUID from its Benchpress URL)
   and `notify_service` (your phone's `notify.mobile_app_*` service, without `notify.`), save, and start the add-on.

See [DOCS.md](DOCS.md) for every option and how it behaves.

## How it works

```mermaid
flowchart LR
  BP[Benchpress /api/v1] -- monitor delta, runs/status, notifications --> P[Poller every 180 s]
  P -- notify.mobile_app_* --> SV[Supervisor → HA Core] --> Phone
  Phone -- Dismiss tap: mobile_app_notification_action --> WS[HA websocket] --> P
  P <--> D[(/data: state.json, benchpress.json)]
```

- **Auth**: Benchpress's own OAuth 2.1 server (PKCE, public client). Refresh tokens rotate on every use, so the token
  you paste only works once. The add-on copies it to `/data/benchpress.json` on first start and keeps each rotated
  token there. Pasting a different token later replaces the stored one.
- **Home Assistant**: calls go through the Supervisor proxy (`homeassistant_api: true`, `SUPERVISOR_TOKEN`). No
  long-lived token is needed.

## Development

All tooling goes through mise (`mise.toml` pins .NET 10 LTS):

| Task | What it does |
|---|---|
| `mise run build` | build the solution |
| `mise run test` | unit tests (xUnit v3, Microsoft Testing Platform) |
| `mise run format` | `dotnet format` |
| `mise run publish` | trimmed single-file binary for `linux-musl-x64` into `./publish` |
| `mise run auth` | one-time Benchpress sign-in, prints the values for the options |
| `mise run once` | one poll against real Benchpress; prints what would be pushed and saves nothing (except the rotated token) |
| `mise run docker` | build the add-on image for amd64 the way HA does |

Outside the add-on, options come from env vars (`BP_CLIENT_ID`, `BP_REFRESH_TOKEN`, `BP_PROJECT_ID`, `BP_NOTIFY_SERVICE`, …, see
`src/BenchpressNotify/Config/AddonOptions.cs`). Files go to `BP_DATA_DIR` (default `./data`, git-ignored), and HA is
reached with `HA_URL` + `HA_TOKEN`. `dotnet run --project src/BenchpressNotify -- run --dry-run` loops without pushing.

## Layout

| Path | Purpose |
|---|---|
| `config.yaml`, `build.yaml`, `repository.yaml` | add-on manifest, per-arch base images, store metadata |
| `Dockerfile` | multi-stage: .NET SDK (musl) publish → HA base image |
| `rootfs/etc/services.d/benchpress_notify/run` | s6 service that starts the binary |
| `src/BenchpressNotify/Benchpress` | OAuth, token store, REST client, API models |
| `src/BenchpressNotify/Polling` | monitor reader, run tracker, feed reader, countdown, poll loop, wording |
| `src/BenchpressNotify/HomeAssistant` | notify/persistent_notification calls, websocket listener for Dismiss |
| `tests/BenchpressNotify.Tests` | unit tests |
