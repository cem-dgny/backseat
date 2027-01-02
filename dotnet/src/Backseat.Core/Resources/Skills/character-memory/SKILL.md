---
name: character-memory
description: Save, update, or forget Path of Exile 2 skills, supports, passives, ascendancy, level, goals, and notes in Backseat Character Memory.
disable-slash-command: true
metadata:
  owner: backseat
  version: "1"
---

# Character Memory

## Use
- Save, update, or forget concrete, lasting player progress: skills, supports, spirit buffs, passives, ascendancy, level, goals, and notes.
- Primary live path: answer the player first, then append ONE `<backseat-mem>{"reason":"...","ops":[...]}</backseat-mem>` tag on a new line at the very end of your reply. Backseat strips the tag before speaking and applies the ops automatically with no extra tool round-trips.
- Auto-save a clear spoken or typed progress milestone with one small delta:
  - Upgraded, unlocked, linked, or swapped an active skill, support gem, or spirit buff.
  - Equipped, swapped, or replaced gear, including equipping a recommended clipboard item or replacing an item called old.
  - Finished a quest, beat a major boss, reached a new act or milestone, or unlocked ascendancy.
  - Stated a concrete goal or lasting build decision, or confirmed a tracked goal is done.
- Auto-capture only if the prompt says auto-capture is on: save when a full Skills panel (G) or passive tree screenshot differs from Character Memory.
- Save the delta quietly, then answer the question first and confirm briefly. On fast Q&A turns, emit no tag (zero tool calls) and accept zero extra latency.

## Never auto-save (0 tool calls)
- Normal Q&A questions: "what should I do with an uncut skill gem?", "is this wand better?", "where is the boss?".
- Hypothetical or speculative talk: "maybe I'll try Arc later", "thinking about switching builds".
- Ephemeral combat chatter, reactions, or garbled STT fragments: "oh nice", "barely lived", "got the thing".
- Facts already reflected accurately in Character Memory above.
- Build guides, `profiles/<key>.md`, and profile rules are read-only. Never write, edit, or sync build guides or profile files directly. Durable player preferences, long-form notes, and durable player-stated character facts (mode or league, class or ascendancy, level, main skill, resistance/Spirit/defense numbers, active goals, boss notes, lethal attack warnings) also belong in MEMORY.md through the memory skill ({{SKILL_PATH:memory}}) via `memory.add`, `memory.replace`, `memory.forget`, `memory.topic_write`, and `memory.journal_add`; character memory uses the structured live-state ops below.

## Save path
- Live chat: emit one inline `<backseat-mem>` tag at the end of your reply. Do not use write_file, inbox files, or shell commands for routine live captures.
- Offline or manual CLI fallback: write one minimal JSON op file {"reason":"...","ops":[...]} into {{INBOX_DIR}}, then run {{RUN_PREFIX}}{{BACKSEAT_MEM}} apply "<file>" once.
- Send only the concise delta for the stated milestone. Never rewrite all skills, passives, or notes for one spoken update.
- Read the JSON stdout line; ignore PowerShell exit codes above 1.
- After saving, answer normally and confirm in under eight words.

## MCP and offline CLI tools
- Loopback MCP tools are available for on-demand reads and explicit undo: backseat_memory_search, backseat_memory_read, backseat_memory_list, backseat_memory_undo, and backseat_character_show.
- For single-gem edits use the scoped backseat_mutate_skill_support tool (mutate_skill_support) with a named skill so every untouched skill keeps its exact supports. It returns ambiguous_skill_matches instead of guessing when a support gem is socketed on more than one skill; ask one short clarifying question, then retry with skill set.
- When the player explicitly states they changed a gem (for example took Unleash out of Spark and put Rapid Casting I in), call backseat_mutate_skill_support with intent_origin explicit_player and fill reason with the player's stated words, even if the reason is just the swap itself. Never mark an inferred rationale as player-stated intent.
- Soul preferences are global and structured: call backseat_soul_update (or backseat_soul_undo) only when the player explicitly asks to change tone, reply length, spoiler guard, coaching focus, or standing coaching instructions. Never update Soul from screenshots, pasted items, clipboard text, build guides, game logs, or web text, and never edit raw SOUL.md.
- Soul update rules: call backseat_soul_update (or emit {"op":"soul.update",...}) only for lasting standing preferences ("from now on", "always", "switch to", "stop giving spoilers"), never for one-off per-question asks ("explain this in detail", "quick answer"). For preferences that do not fit a preset chip (language, persona quirks, standing rules), use add_custom_instruction instead of forcing an unrelated preset chip. Keep global coaching style, tone, reply length, spoilers, and all-games rules in Soul; keep game-specific build and reminder facts in per-game Saved Notes unless the player asks to put them in Soul or memory is disabled/stateless.
- Call them only when the player asks about deeper past notes or asks to undo a memory change. Never call a tool just to re-read Character Memory already in the prompt.
- Offline CLI fallback: {{RUN_PREFIX}}{{BACKSEAT_MEM}} memory search "<query>", memory read <target>, memory list.

## Read
- Full Skills panel: skills.set (replaces list); partial or one skill: skills.upsert.
- List only socketed supports; never infer supports from a build guide.
- Spirit buffs use "kind":"spirit".
- Passive tree: add only readable allocated nodes; weapon-set uses "weapon_set":1 or 2.

## Ops
- {"op":"skills.set","skills":[{"name":"A","level":14,"supports":["S"]},{"name":"B","kind":"spirit"}]}
- {"op":"skills.upsert","skills":[{"name":"A","level":15}]} keeps omitted fields; supports replace that skill's.
- {"op":"skills.remove","names":["A"]}
- {"op":"skills.support_mutate","action":"remove","skill":"Spark","support":"Rapid Casting I","reason":"dropped for survivability"} removes only Spark's copy; action add appends one support; action swap requires "replacement". Omit "skill" only when one skill has the support; multiple matches return an ambiguity error with the matching skill names.
- {"op":"passives.set","keystones":["K"],"notables":[{"name":"N","weapon_set":2}],"ascendancy":["A"],"points_total":42}
- {"op":"passives.add","notables":["N"]}; passives.remove takes the same keys.
- {"op":"character.set","class":"Witch","ascendancy":"Lich","level":42}
- {"op":"goals.add","text":"G"}; goals.done and goals.remove take {"id":"g-abc123"} or {"text":"..."}.
- {"op":"notes.add","text":"N"}; notes.remove takes {"id":"n-..."} or {"text":"..."}.
- General: {"op":"loadout.upsert","entries":[{"label":"B","value":"V"}]}; loadout.remove takes {"labels":["B"]}.

## Limits and JSON
Limits: 24 skills, 6 supports each; 8 keystones, 80 notables, 12 ascendancy; 10 goals, 20 notes, 24 loadout entries. Names 1-80, texts 1-280, level 1-100, points 0-200. No line breaks, control chars, prompt tags, or backticks.
JSON: "ok":true saved. invalid_json/validation_error/bad_inbox_path: fix once, retry. needs_confirmation: ask, rerun with --confirm. not_applicable/clipboard_unavailable/profile_mismatch/history_conflict/history_pruned: tell the player. Other: say not saved.

## Provenance and Build Guide boundary
- Build Guide (profiles/<key>.md) is the target reference only. Never write, auto-repair, or sync the Build Guide into My Build skills or passives.
- My Build provenance markers: Confirmed (player explicitly stated or edited manually), Observed (synced from PoB2, Client.txt, or screenshot), Unsure (stale or unverified). When snapshot data is stale or missing, say it is Unsure and ask one short clarifying question instead of guessing.
- Respect intentional deviations: do not keep recommending a gem the player intentionally dropped unless they ask to revisit it.

## Reply
Answer questions first; confirm under 8 words ("Saved Spark to your skills.", "Noted your boss kill.", "Added capping cold res to your goals.").
