# Changelog

## 0.1.0

- First version: C# (.NET 11) port of `bp-notify.py` as a Home Assistant add-on.
- Pushes finished/paused runs, review feed events, and a catch-up summary after downtime.
- Live queue/running countdown for every task with active runs. Dismiss is handled over the HA websocket, so no
  helper or automation is needed.
- Benchpress sign-in is seeded from the options (`mise run auth`). Rotated refresh tokens are kept in `/data`.
