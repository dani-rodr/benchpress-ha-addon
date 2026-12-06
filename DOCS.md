# Benchpress Notify

Pushes Benchpress run results, review events and live queue countdowns to your phone through the Home Assistant
companion app.

## First-time setup

1. On your PC, in a clone of this repo, run `mise run auth`. Open the URL it prints and sign in to Benchpress.
2. Copy the printed `benchpress_client_id` and `benchpress_refresh_token` into the options below, set
   `project_id` and `notify_service`, save, and (re)start the add-on.

The pasted refresh token works **once**: Benchpress rotates it on every refresh. The add-on copies it into
`/data/benchpress.json` and keeps the current token there. Don't use the same token anywhere else, or the two copies
will log each other out. If the sign-in ever stops working, the add-on pushes *"sign-in expired"* and creates a
Home Assistant notification. Run `mise run auth` again and paste the new values.

## Options

| Option | Default | Description |
|---|---|---|
| `benchpress_client_id` | `""` | OAuth client id from `mise run auth`. |
| `benchpress_refresh_token` | `""` | Refresh token from `mise run auth`. Only read when it changes. |
| `project_id` | `""` (required) | The Benchpress project to watch: the UUID in the project's URL on benchpress.g2i.ai. |
| `notify_service` | `""` (required) | Your phone's `notify.*` service without the `notify.` part, e.g. `mobile_app_pixel_8`. |
| `poll_interval_seconds` | `180` | Seconds between polls (60–3600). |
| `title_prefix` | `CQ` | Notification titles look like `CQ: <task-slug>`. |
| `notification_group` | `claude-cq` | Android notification group, and prefix of the notification tags (`<group>-runs-<slug>`, `<group>-review-<slug>`). |
| `click_action` | `app://com.anthropic.claude` | What tapping a notification opens. |
| `live_countdown` | `true` | Show the pinned queue/running countdown for tasks with active runs. |
| `log_level` | `info` | `debug`, `info`, `warning` or `error`. |

## Behaviour

- **First start** marks all existing Benchpress notifications as seen and sends nothing.
- **Runs**: when every run of a launch has settled, one push with the counts (`3 runs done: 2 pass, 1 fail`), or the
  calibration result. A paused run gets its own push. Platform errors end with *"Needs a look."*
- **Feed**: review decisions, comments, reviewer (un)assigned, review sent/withdrawn, submit reminders, pack
  qualified, checks ready. Your own actions and items already read on Benchpress are skipped.
- **Countdown** (Android): `CQ #4: <slug>`, then `3 runs queued, 2 ahead. Starts ~14:05` with a timer, then
  `CQ: <slug> · running` with `1 running, 2/3 done`. Updates are silent, and the final "runs done" push alerts.
  **Dismiss** removes it until that task's runs finish. A countdown also ends after 24 h.
- **Errors**: back off up to 30 min. After 5 failed polls in a row it pushes *"lost track, check manually"*.
- **Away**: after 2 h or more without a good poll (add-on or HA was down), the backlog becomes one catch-up push.

The Dismiss button works without any helper or automation: the add-on listens for `mobile_app_notification_action`
events on the HA websocket. If you used `bp-notify.py` before, the `input_text.bp_notify_dismissed` helper and its
automation are no longer needed.

## Files in `/data`

| File | Contents |
|---|---|
| `options.json` | the options above (written by Home Assistant) |
| `benchpress.json` | OAuth client id, the current refresh token, and a hash of the last pasted one |
| `state.json` | monitor cursor, task slugs, active runs, seen notification ids, countdown state |

Deleting `state.json` makes the next start behave like a first start (no pushes for old events).
