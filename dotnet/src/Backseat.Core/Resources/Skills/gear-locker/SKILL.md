---
name: gear-locker
description: Save, replace, or remove the player's equipped Path of Exile 2 gear in Backseat's Gear Locker when they say they equipped, swapped, or removed an item, using the clipboard item or a screenshot of the item tooltip.
disable-slash-command: true
metadata:
  owner: backseat
  version: "1"
---

# Gear Locker

## When to use
- The player says they equipped, replaced, swapped, or removed gear ("I just put on this helmet", "take my second ring out").
- Equipping a recommended clipboard item or saying the "old" item was replaced counts as an equip.
- Not for "is this an upgrade?" unless they also say they equipped it.

## How
1. write_file one JSON op file into {{INBOX_DIR}} named op-<n>.json.
2. run_command: {{RUN_PREFIX}}{{BACKSEAT_MEM}} apply "<that file>"
3. Read the one-line JSON stdout. Do not rely on PowerShell exit codes above 1, because Windows PowerShell 5.1 collapses every non-zero exit code to 1.

## Ops
- Item is in the clipboard text of this turn: {"op":"gear.set","from_clipboard":1}
  (1 is the clipboard item number in this turn). Never retype clipboard text.
- Item is only visible in a screenshot:
  {"op":"gear.set","slot":"Weapon","item":{"item_class":"Wands","rarity":"Rare","name":"Brimstone Weaver","base":"Withered Wand","implicits":[],"mods":["+3 to Level of all Chaos Spell Skills","98% increased Chaos Damage"]}}
  Copy each mod line exactly as shown. Leave out any line you cannot read. Never guess numbers.
- Remove: {"op":"gear.remove","slot":"Ring 2"}
- Slots: {{SLOTS}}. Omit "slot" to let Backseat choose (rings and charms rotate).
- When the player equips a recommended item or replaces the "old" item in a slot, emit gear.set for the new item with that slot so the previous item is overwritten and never left stale in Character Memory.

## Result JSON
- `"ok":true`: saved.
- `"code"` in `invalid_json`, `validation_error`, `bad_inbox_path`: fix the JSON once and retry.
- `"code":"needs_confirmation"`: ask the player to confirm, then rerun with `--confirm`.
- `"code"` in `not_applicable`, `clipboard_unavailable`, `profile_mismatch`, `history_conflict`, `history_pruned`: tell the player briefly.
- Any other error: say it was not saved.

## Speaking
If the player also asked a question, answer it first. Then confirm in under eight words, for example "Saved Brimstone Weaver as your weapon."
