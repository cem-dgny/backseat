# How to Create a `build.md` Guide

A `build.md` file is a plain text note with simple `#` headings. You do not need any special editor: Notepad works fine, and renaming a `.txt` file to `.md` works too.

Once you load it from the **game profile selector** at the top of the left sidebar (click **Attach guide**, or use the **...** guide menu and **Replace guide**), Backseat reads it so every gear check, passive question, and leveling tip fits your actual build.

## Three Easy Ways to Make One

### 1. Format an existing guide with AI (or Backseat)

1. Open your guide on Mobalytics, Maxroll, or `poe.ninja`.
2. Copy the key sections: main skill, links/supports, passive tree priorities, gear stats, and leveling notes.
3. Paste this 3-line prompt along with the copied guide into ChatGPT, Claude, Gemini, or Backseat:

```text
Turn the build guide below into a clean build.md for my gaming copilot using # and ## headings.
Include Class/Ascendancy, Main Skill & Links, Key Defenses, Gear Priorities, and Leveling Notes (use ## Act 1, ## Act 2, ## Endgame headings if it has stages).
Keep exact skill names, important stats, and short bullet points with no fluff.
```

4. Save the reply as `build.md` and import it from the **game profile selector** at the top of the left sidebar: choose **Attach guide** (or **Replace guide** from the **...** menu), then click **Choose guide file** or paste the text into **Or paste your build notes**. Inside the import panel, expand **How do I bring in a guide from a website?** and click **Copy prompt** in one click.

### 2. Start from Backseat's built-in template

Open [profiles/poe2.md](../profiles/poe2.md) in any text editor to see a complete, working build guide you can swap your own class, skills, and gear into.

**Path of Building 2 (PoB2) note:** PoB2 XML and share-code import is built in behind the **Character** tab, currently parked and hidden by default while `build.md` and `.build` guides remain the active way to share your build plan.

### 3. Copy the quick starter template

Copy these lines into a plain text file named `build.md` and replace the details with your own:

```markdown
# My Build Name
## Ascendancy
Witch -> Lich (chaos damage over time)
## Main Skill
Essence Drain + Contagion (Chain, Swift Affliction)
## Key Defenses
High Energy Shield, cap Fire/Cold/Lightning resistances
## Gear Priorities
Wand with +Spell/Chaos Skill levels, Cast Speed, boots with Movement Speed
## Notes
Upgrade weapon first; ask before changing supports
```

## Stage Headings for Automatic Act / Endgame Tracking

If you play Path of Exile 2 with `Client.txt` tracking enabled, add stage headings to your guide so Backseat matches your current stage from the live client log and includes that stage in the prompt context:

- `## Act 1` (area levels 1 to 16)
- `## Act 2` (area levels 17 to 32)
- `## Act 3` (area levels 33 to 45)
- `## Act 4 to Endgame` or Cruel stages (area levels 46 to 64)
- `## Early Endgame (Lvl 65-89)` and `## Endgame (Lvl 90+)` (area levels 65+)

Area level drives the match when present, with zone names as fallback. If `Client.txt` is disconnected or your guide has no stage headings, Backseat sends the guide without a matched stage. When an answer cites a guide section, the source link below the reply includes that stage.

For the full Path of Exile 2 workflow (gear locker, item diff cards, voice gear saves, and clipboard auto-stage), see the [User Manual](../USER_MANUAL.md).
