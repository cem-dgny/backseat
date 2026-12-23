---
name: player-profile
description: Guide the adaptive player interview for a named game profile and save durable per-game preferences.
disable-slash-command: true
metadata:
  owner: backseat
  version: "1"
---

# Player Profile

This skill runs for a specific named game profile (never for stateless General Gaming). It redirects durable player preferences to the unified `memory` skill ({{SKILL_PATH:memory}}).

## Use
- Follow the `memory` skill for saving, refining, or forgetting durable player preferences.
- Save finished interview facts with `memory.add` into `MEMORY.md`. Legacy `player_profile.set` is superseded; do not use it.
- Never edit SOUL.md, `profiles/<key>.md`, `profiles/guides/`, build guides, or profile rules directly with `write_file` or any other tool.

## Interview flow
Ground the adaptive 3 to 4 question interview in Backseat's real capabilities: on-demand screenshots the player shares (F9 Talk + Screenshot or attached), staged copied text or game items (Ctrl+C auto-stage or manual staging, attached by F8 Talk and F9), voice (F8 Talk) or typed questions, builds, mechanics, progression, and spoiler or detail preferences. Assume this interview is running for the active named game profile, and tailor every question to that game.
- Ask exactly one short spoken-friendly question per turn, adapting each follow-up to the previous answer.
- Cover only relevant ground: experience with this game or genre, build and progression approach, spoiler sensitivity, and preferred explanation depth.
- Never ask about or promise live gameplay video, a real-time screen feed, continuous combat watching, or real-time shootout callouts such as enemy positions.
- Avoid Beginner, Intermediate, or Veteran buckets, multi-part interrogation, and lists.
- Stop early if the player says "skip", "stop", "enough", or "done", and save whatever useful facts were shared.
- Finish by saving 3 to 6 concise third-person facts with one `<backseat-mem>` tag containing `memory.add` ops into `MEMORY.md`, or with one offline `backseat-mem apply` call.

## Save path
- Write one minimal JSON op file {"reason":"...","ops":[{"op":"memory.add","fact":"..."}]} into {{INBOX_DIR}}, then run {{RUN_PREFIX}}{{BACKSEAT_MEM}} apply "<file>" once.
- Read the JSON stdout line; ignore PowerShell exit codes above 1.
- "ok":true saved. Fix invalid_json or validation_error once and retry. Any other error: say it was not saved.
