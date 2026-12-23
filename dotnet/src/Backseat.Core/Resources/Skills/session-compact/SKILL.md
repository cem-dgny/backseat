---
name: session-compact
description: Compact the current Backseat gaming chat into a short session handoff and continue in a fresh warm session without losing the player's current goal.
disable-slash-command: true
metadata:
  owner: backseat
  version: "1"
---

# Session Compact

## When to use
The player asks you to compact, refresh, or "start a fresh chat but remember where we are".
Run: {{RUN_PREFIX}}{{BACKSEAT_MEM}} session compact
Backseat compacts right after this answer. Reply in under eight words, for example "Okay, compacting after this."

<!-- backseat:compaction-request:start -->
[BACKSEAT COMPACTION REQUEST]
Do not call any tools. Do not address the player. Reply with exactly one JSON object and nothing else:
{"current_goal":[],"recent_decisions":[],"open_questions":[],"active_warnings":[],"memory_facts":[],"journal_entries":[]}
Rules:
- current_goal (0-2), recent_decisions (0-5), open_questions (0-3), active_warnings (0-3): immediate live state for resuming this conversation.
- memory_facts (0-5): ONLY durable facts worth keeping in MEMORY.md across sessions (player preferences, spoiler rules, long-term build choices, lessons learned). Never copy equipped gear, active gems, zone, PoB2 stats, or facts already in DURABLE MEMORY.
- journal_entries (0-5): ONLY concrete dated milestones from this chat (boss defeated, act completed, major build milestone).
- Each item is one plain sentence under 140 characters. No markdown, no em dashes, no secrets.
- Use an empty list when nothing applies.
[/BACKSEAT COMPACTION REQUEST]
<!-- backseat:compaction-request:end -->
