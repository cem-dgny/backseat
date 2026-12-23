using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Backseat.Core.Poe2;

/// <summary>
/// XXE-safe Path of Building 2 XML parser. Accepts both v1 and v2 root layouts,
/// ignores range annotations, and enforces a hard input byte cap.
/// </summary>
public static class Pob2XmlParser
{
    private static readonly Regex InlineTagRegex = new(@"\{[^{}]*\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ExcessiveBlankLinesRegex = new(@"\n{3,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] IgnoredMetadataPrefixes =
    [
        "Unique ID:",
        "Sockets:",
        "LevelReq:",
        "Implicits:",
        "League:",
        "Selected Variant:",
        "Variant:",
        "Has Alt Variant:",
        "Prefix:",
        "Suffix:",
        "Armour:",
        "Evasion:",
        "Evasion Rating:",
        "Energy Shield:",
        "EnergyShieldBasePercentile:",
        "ArmourBasePercentile:",
        "EvasionBasePercentile:",
        "Catalyst:",
        "CatalystQuality:",
    ];

    private static readonly string[] IgnoredMetadataExactLines =
    [
        "Searing Exarch Item",
        "Eater of Worlds Item",
        "Mirrored",
        "Split",
    ];

    private static readonly string[] NonModPrefixes =
    [
        "Item Class:",
        "Rarity:",
        "Item Level:",
        "Quality:",
        "Sockets:",
        "LevelReq:",
        "Implicits:",
        "Level:",
        "Str:",
        "Dex:",
        "Int:",
        "Requires:",
        "Requirement:",
        "Requirements:",
        "Physical Damage:",
        "Elemental Damage:",
        "Fire Damage:",
        "Cold Damage:",
        "Lightning Damage:",
        "Chaos Damage:",
        "Critical Strike Chance:",
        "Attacks per Second:",
        "Weapon Range:",
        "Armour:",
        "Evasion:",
        "Evasion Rating:",
        "Energy Shield:",
        "Spirit:",
        "Stack Size:",
        "Limited to:",
        "Radius:",
        "Experience:",
        "Catalyst:",
        "CatalystQuality:",
        "Unique ID:",
        "League:",
        "Selected Variant:",
        "Variant:",
        "Has Alt Variant:",
        "Prefix:",
        "Suffix:",
        "Note:",
    ];

    private static readonly string[] NonModExactLines =
    [
        "Mirrored",
        "Split",
        "Corrupted",
        "Unidentified",
        "Searing Exarch Item",
        "Eater of Worlds Item",
    ];

    public static Pob2BuildSnapshot Parse(
        string? xml,
        string profileKey = "",
        string sourceKind = "xml_file",
        string sourcePath = "",
        string sourceLabel = "",
        DateTimeOffset syncedAtUtc = default,
        string contentSha256 = "")
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            throw new FormatException("PoB2 XML is empty.");
        }

        if (xml.Length > 0 && xml[0] == '\uFEFF')
        {
            xml = xml[1..];
        }

        if (Encoding.UTF8.GetByteCount(xml) > Pob2Limits.MaxXmlBytes)
        {
            throw new FormatException("PoB2 XML exceeds the 10 MiB limit.");
        }

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = Pob2Limits.MaxXmlBytes,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var stringReader = new StringReader(xml);
            using var reader = XmlReader.Create(stringReader, settings);
            doc = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new FormatException("PoB2 XML is malformed: " + ex.Message, ex);
        }

        XElement? root = doc.Root;
        if (root is null
            || (!NameIs(root, "PathOfBuilding") && !NameIs(root, "PathOfBuilding2")))
        {
            throw new FormatException("File is not a Path of Building 2 XML export.");
        }

        Pob2BuildInfo build = ParseBuild(root);
        Pob2SkillsSection skills = ParseSkills(root);
        Pob2ItemsSection items = ParseItems(root);
        Pob2TreeSection tree = ParseTree(root);
        string notes = ParseNotes(root);

        return new Pob2BuildSnapshot
        {
            SchemaVersion = 1,
            ProfileKey = profileKey ?? "",
            SourceKind = string.IsNullOrWhiteSpace(sourceKind) ? "xml_file" : sourceKind,
            SourcePath = sourcePath ?? "",
            SourceLabel = sourceLabel ?? "",
            SyncedAtUtc = syncedAtUtc == default ? DateTimeOffset.UtcNow : syncedAtUtc,
            ContentSha256 = contentSha256 ?? "",
            Build = build,
            Skills = skills,
            Items = items,
            Tree = tree,
            NotesExcerpt = notes,
        };
    }

    private static Pob2BuildInfo ParseBuild(XElement root)
    {
        XElement? buildEl = ChildElement(root, "Build");
        if (buildEl is null)
        {
            return new Pob2BuildInfo();
        }

        int level = IntAttr(buildEl, "level", 0);
        string className = (Attr(buildEl, "className") ?? "").Trim();
        string ascendClassName = (Attr(buildEl, "ascendClassName") ?? "").Trim();
        if (string.Equals(ascendClassName, "None", StringComparison.OrdinalIgnoreCase))
        {
            ascendClassName = "";
        }

        int mainSocketGroup = IntAttr(buildEl, "mainSocketGroup", 1);
        if (mainSocketGroup <= 0)
        {
            mainSocketGroup = 1;
        }

        string targetVersion = (Attr(buildEl, "targetVersion") ?? "").Trim();
        Pob2BuildStats stats = new();

        foreach (XElement statEl in ChildElements(buildEl, "PlayerStat"))
        {
            string statName = (Attr(statEl, "stat") ?? "").Trim();
            string statValue = (Attr(statEl, "value") ?? "").Trim();
            if (statName.Length == 0 || statValue.Length == 0)
            {
                continue;
            }

            if (!double.TryParse(
                    statValue,
                    NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture,
                    out double value)
                || !double.IsFinite(value))
            {
                continue;
            }

            string key = NormalizeStatKey(statName);
            stats = key switch
            {
                "life" => stats with { Life = value },
                "energyshield" => stats with { EnergyShield = value },
                "mana" => stats with { Mana = value },
                "spirit" => stats with { Spirit = value },
                "armour" or "armor" => stats with { Armour = value },
                "evasion" => stats with { Evasion = value },
                "blockchance" => stats with { BlockChance = value },
                "fireresist" => stats with { FireResist = value },
                "coldresist" => stats with { ColdResist = value },
                "lightningresist" => stats with { LightningResist = value },
                "chaosresist" => stats with { ChaosResist = value },
                "combineddps" => stats with { CombinedDps = value },
                "totaldps" => stats with { TotalDps = value },
                "fulldps" => stats with { FullDps = value },
                "str" => stats with { Str = value },
                "dex" => stats with { Dex = value },
                "int" => stats with { Int = value },
                _ => stats,
            };
        }

        return new Pob2BuildInfo
        {
            Level = level,
            ClassName = className,
            AscendClassName = ascendClassName,
            MainSocketGroup = mainSocketGroup,
            TargetVersion = targetVersion,
            Stats = stats,
        };
    }

    private static Pob2SkillsSection ParseSkills(XElement root)
    {
        XElement? skillsEl = ChildElement(root, "Skills");
        if (skillsEl is null)
        {
            return new Pob2SkillsSection();
        }

        int activeSkillSetId = IntAttr(skillsEl, "activeSkillSet", 1);
        List<XElement> skillSets = ChildElements(skillsEl, "SkillSet").ToList();
        XElement skillContainer = skillsEl;
        int resolvedSkillSetId = activeSkillSetId;
        string skillSetTitle = "";

        if (skillSets.Count > 0)
        {
            XElement? match = null;
            foreach (XElement set in skillSets)
            {
                if (IntAttr(set, "id", -1) == activeSkillSetId)
                {
                    match = set;
                    break;
                }
            }

            match ??= skillSets[0];
            skillContainer = match;
            resolvedSkillSetId = IntAttr(match, "id", activeSkillSetId);
            skillSetTitle = (Attr(match, "title") ?? "").Trim();
        }

        var groups = new List<Pob2SkillGroup>();
        int skillIndex = 0;
        foreach (XElement skillEl in ChildElements(skillContainer, "Skill"))
        {
            skillIndex++;
            bool enabled = BoolAttr(skillEl, "enabled", true);
            string slot = (Attr(skillEl, "slot") ?? "").Trim();
            string label = (Attr(skillEl, "label") ?? "").Trim();
            bool includeInFullDps = BoolAttr(skillEl, "includeInFullDPS", false);

            var activeGems = new List<Pob2GemInfo>();
            var supportGems = new List<Pob2GemInfo>();
            foreach (XElement gemEl in ChildElements(skillEl, "Gem"))
            {
                string nameSpec = (Attr(gemEl, "nameSpec") ?? "").Trim();
                string skillId = (Attr(gemEl, "skillId") ?? "").Trim();
                string gemId = (Attr(gemEl, "gemId") ?? "").Trim();
                string name = nameSpec;
                if (name.Length == 0)
                {
                    name = skillId;
                }

                if (name.Length == 0)
                {
                    name = gemId;
                }

                if (name.Length == 0)
                {
                    name = (Attr(gemEl, "name") ?? "").Trim();
                }

                int level = IntAttr(gemEl, "level", 0);
                int quality = IntAttr(gemEl, "quality", 0);
                bool gemEnabled = BoolAttr(gemEl, "enabled", true);
                int count = IntAttr(gemEl, "count", 1);
                if (count < 1)
                {
                    count = 1;
                }

                bool isSupport;
                string? supportAttr = Attr(gemEl, "support");
                if (supportAttr is not null
                    && bool.TryParse(supportAttr.Trim(), out bool explicitSupport))
                {
                    isSupport = explicitSupport;
                }
                else
                {
                    isSupport = skillId.Contains("Support", StringComparison.OrdinalIgnoreCase)
                        || gemId.Contains("Support", StringComparison.OrdinalIgnoreCase);
                }

                var gem = new Pob2GemInfo
                {
                    Name = name,
                    Level = level,
                    Quality = quality,
                    Enabled = gemEnabled,
                    IsSupport = isSupport,
                    Count = count,
                };
                if (isSupport)
                {
                    supportGems.Add(gem);
                }
                else
                {
                    activeGems.Add(gem);
                }
            }

            groups.Add(new Pob2SkillGroup
            {
                Index = skillIndex,
                Slot = slot,
                Label = label,
                Enabled = enabled,
                IncludeInFullDps = includeInFullDps,
                ActiveGems = activeGems,
                SupportGems = supportGems,
            });
        }

        return new Pob2SkillsSection
        {
            ActiveSkillSetId = resolvedSkillSetId,
            ActiveSkillSetTitle = skillSetTitle,
            Groups = groups,
        };
    }

    private static Pob2ItemsSection ParseItems(XElement root)
    {
        XElement? itemsEl = ChildElement(root, "Items");
        if (itemsEl is null)
        {
            return new Pob2ItemsSection();
        }

        int activeItemSetId = IntAttr(itemsEl, "activeItemSet", 1);
        bool useSecondWeaponSet = BoolAttr(itemsEl, "useSecondWeaponSet", false);

        var parsedItems = new Dictionary<int, RawItemData>();
        foreach (XElement itemEl in itemsEl.Descendants().Where(e => NameIs(e, "Item")))
        {
            int id = IntAttr(itemEl, "id", 0);
            if (id <= 0)
            {
                continue;
            }

            string rawText = string.Concat(itemEl.Nodes().OfType<XText>().Select(node => node.Value));
            parsedItems[id] = ParseRawItem(rawText);
        }

        XElement itemContainer = itemsEl;
        int resolvedItemSetId = activeItemSetId;
        string itemSetTitle = "";
        List<XElement> itemSets = ChildElements(itemsEl, "ItemSet").ToList();
        if (itemSets.Count > 0)
        {
            XElement? match = null;
            foreach (XElement set in itemSets)
            {
                if (IntAttr(set, "id", -1) == activeItemSetId)
                {
                    match = set;
                    break;
                }
            }

            match ??= itemSets[0];
            itemContainer = match;
            resolvedItemSetId = IntAttr(match, "id", activeItemSetId);
            itemSetTitle = (Attr(match, "title") ?? "").Trim();
        }

        var equipped = new List<Pob2EquippedItem>();
        foreach (XElement slotEl in ChildElements(itemContainer, "Slot"))
        {
            string slotName = (Attr(slotEl, "name") ?? "").Trim();
            int itemId = IntAttr(slotEl, "itemId", 0);
            if (itemId <= 0 || !parsedItems.TryGetValue(itemId, out RawItemData? rawItem))
            {
                continue;
            }

            equipped.Add(BuildEquippedItem(slotName, itemId, rawItem));
        }

        return new Pob2ItemsSection
        {
            ActiveItemSetId = resolvedItemSetId,
            ActiveItemSetTitle = itemSetTitle,
            UseSecondWeaponSet = useSecondWeaponSet,
            Equipped = equipped,
        };
    }

    private static Pob2TreeSection ParseTree(XElement root)
    {
        XElement? treeEl = ChildElement(root, "Tree");
        if (treeEl is null)
        {
            return new Pob2TreeSection();
        }

        int activeSpec = IntAttr(treeEl, "activeSpec", 1);
        List<XElement> specs = ChildElements(treeEl, "Spec").ToList();
        XElement? specEl = null;
        int specIndex = 1;
        if (specs.Count > 0)
        {
            if (activeSpec < 1 || activeSpec > specs.Count)
            {
                activeSpec = 1;
            }

            specEl = specs[activeSpec - 1];
            specIndex = activeSpec;
        }

        string title = "";
        string treeVersion = "";
        int classId = 0;
        int ascendClassId = 0;
        var nodeIds = new SortedSet<int>();
        var sockets = new HashSet<XElement>();

        if (specEl is not null)
        {
            title = (Attr(specEl, "title") ?? "").Trim();
            treeVersion = (Attr(specEl, "treeVersion") ?? "").Trim();
            classId = IntAttr(specEl, "classId", 0);
            ascendClassId = IntAttr(specEl, "ascendClassId", 0);
            string nodesAttr = Attr(specEl, "nodes") ?? "";

            foreach (string token in nodesAttr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int nodeId) && nodeId > 0)
                {
                    nodeIds.Add(nodeId);
                }
            }

            foreach (XElement socket in specEl.Descendants().Where(e => NameIs(e, "Socket")))
            {
                sockets.Add(socket);
            }
        }

        XElement? treeSockets = ChildElement(treeEl, "Sockets");
        if (treeSockets is not null)
        {
            foreach (XElement socket in treeSockets.Descendants().Where(e => NameIs(e, "Socket")))
            {
                sockets.Add(socket);
            }
        }

        int jewelSocketCount = 0;
        foreach (XElement socket in sockets)
        {
            if (IntAttr(socket, "itemId", 0) > 0)
            {
                jewelSocketCount++;
            }
        }

        return new Pob2TreeSection
        {
            ActiveSpecIndex = specIndex,
            ActiveSpecTitle = title,
            TreeVersion = treeVersion,
            ClassId = classId,
            AscendClassId = ascendClassId,
            AllocatedNodeIds = nodeIds.ToList(),
            AllocatedNodeCount = nodeIds.Count,
            JewelSocketCount = jewelSocketCount,
        };
    }

    private static string ParseNotes(XElement root)
    {
        XElement? notesEl = ChildElement(root, "Notes");
        if (notesEl is null)
        {
            return "";
        }

        string notes = ItemParser.NormalizeLineEndings(notesEl.Value ?? "").Trim();
        if (notes.Length == 0)
        {
            return "";
        }

        notes = ExcessiveBlankLinesRegex.Replace(notes, "\n\n");
        if (notes.Length > Pob2Limits.MaxNotesExcerptChars)
        {
            notes = notes[..Pob2Limits.MaxNotesExcerptChars];
        }

        return notes;
    }

    private static RawItemData ParseRawItem(string raw)
    {
        string normalized = ItemParser.NormalizeLineEndings(raw ?? "").Trim();
        string[] lines = normalized.Split('\n');
        string rarity = "";
        string explicitClass = "";
        int rarityIndex = -1;
        int classIndex = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            string cleaned = StripInlineTags(lines[i]).Trim();
            if (cleaned.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase))
            {
                rarity = cleaned["Rarity:".Length..].Trim();
                rarityIndex = i;
            }
            else if (cleaned.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase))
            {
                explicitClass = cleaned["Item Class:".Length..].Trim();
                classIndex = i;
            }
        }

        var headerIndices = new HashSet<int>();
        string name = "";
        string baseType = "";
        if (rarityIndex >= 0)
        {
            var headerValues = new List<string>(2);
            for (int i = rarityIndex + 1; i < lines.Length; i++)
            {
                string cleaned = StripInlineTags(lines[i]).Trim();
                if (IsSeparator(cleaned))
                {
                    break;
                }

                if (cleaned.Length == 0 || IsIgnoredMetadataLine(cleaned))
                {
                    continue;
                }

                headerIndices.Add(i);
                headerValues.Add(cleaned);
                if (headerValues.Count == 2)
                {
                    break;
                }
            }

            if (headerValues.Count > 0)
            {
                name = headerValues[0];
            }

            if (headerValues.Count > 1)
            {
                baseType = headerValues[1];
            }
            else if (headerValues.Count == 1)
            {
                baseType = headerValues[0];
            }
        }

        if (rarityIndex >= 0)
        {
            headerIndices.Add(rarityIndex);
        }

        if (classIndex >= 0)
        {
            headerIndices.Add(classIndex);
        }

        var bodyLines = new List<string>();
        bool lastWasSeparator = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (headerIndices.Contains(i))
            {
                continue;
            }

            string cleaned = StripInlineTags(lines[i]).Trim();
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (IsSeparator(cleaned))
            {
                if (bodyLines.Count > 0 && !lastWasSeparator)
                {
                    bodyLines.Add("--------");
                    lastWasSeparator = true;
                }

                continue;
            }

            if (IsIgnoredMetadataLine(cleaned))
            {
                continue;
            }

            bodyLines.Add(cleaned);
            lastWasSeparator = false;
        }

        while (bodyLines.Count > 0 && bodyLines[^1] == "--------")
        {
            bodyLines.RemoveAt(bodyLines.Count - 1);
        }

        var keyMods = new List<string>();
        foreach (string line in bodyLines)
        {
            if (line == "--------")
            {
                continue;
            }

            if (IsNonModLine(line))
            {
                continue;
            }

            if (keyMods.Count >= Pob2Limits.MaxModsPerItemInSnapshot)
            {
                break;
            }

            if (!keyMods.Contains(line, StringComparer.Ordinal))
            {
                keyMods.Add(line);
            }
        }

        return new RawItemData(rarity, name, baseType, explicitClass, bodyLines, keyMods);
    }

    private static Pob2EquippedItem BuildEquippedItem(string slot, int itemId, RawItemData raw)
    {
        string itemClass = raw.ExplicitClass;
        if (itemClass.Length == 0)
        {
            itemClass = InferItemClass(slot, raw.BaseType);
        }

        var rawLines = new List<string>
        {
            $"Item Class: {itemClass}",
            $"Rarity: {raw.Rarity}",
        };
        if (raw.Name.Length > 0)
        {
            rawLines.Add(raw.Name);
        }

        if (raw.BaseType.Length > 0 && !string.Equals(raw.BaseType, raw.Name, StringComparison.Ordinal))
        {
            rawLines.Add(raw.BaseType);
        }

        if (raw.BodyLines.Count > 0)
        {
            rawLines.Add("--------");
            rawLines.AddRange(raw.BodyLines);
        }

        return new Pob2EquippedItem
        {
            Slot = slot,
            ItemId = itemId,
            Rarity = raw.Rarity,
            Name = raw.Name,
            BaseType = raw.BaseType,
            ItemClass = itemClass,
            KeyMods = raw.KeyMods,
            RawText = string.Join("\n", rawLines).Trim(),
        };
    }

    private static string InferItemClass(string slot, string baseType)
    {
        string slotLower = (slot ?? "").ToLowerInvariant();
        string baseLower = (baseType ?? "").ToLowerInvariant();

        if (slotLower.Contains("helmet", StringComparison.Ordinal))
        {
            return "Helmets";
        }

        if (slotLower.Contains("body armour", StringComparison.Ordinal))
        {
            return "Body Armours";
        }

        if (slotLower.Contains("glove", StringComparison.Ordinal))
        {
            return "Gloves";
        }

        if (slotLower.Contains("boot", StringComparison.Ordinal))
        {
            return "Boots";
        }

        if (slotLower.Contains("amulet", StringComparison.Ordinal))
        {
            return "Amulets";
        }

        if (slotLower.Contains("belt", StringComparison.Ordinal))
        {
            return "Belts";
        }

        if (slotLower.Contains("ring", StringComparison.Ordinal))
        {
            return "Rings";
        }

        if (slotLower.Contains("charm", StringComparison.Ordinal))
        {
            return "Charms";
        }

        if (slotLower.Contains("flask", StringComparison.Ordinal))
        {
            if (baseLower.Contains("life", StringComparison.Ordinal))
            {
                return "Life Flasks";
            }

            if (baseLower.Contains("mana", StringComparison.Ordinal))
            {
                return "Mana Flasks";
            }

            return "Flasks";
        }

        if (baseLower.Contains("crossbow", StringComparison.Ordinal))
        {
            return "Crossbows";
        }

        if (baseLower.Contains("bow", StringComparison.Ordinal))
        {
            return "Bows";
        }

        if (baseLower.Contains("quarterstaff", StringComparison.Ordinal))
        {
            return "Quarterstaves";
        }

        if (baseLower.Contains("warstaff", StringComparison.Ordinal))
        {
            return "Warstaves";
        }

        if (baseLower.Contains("staff", StringComparison.Ordinal))
        {
            return "Staves";
        }

        if (baseLower.Contains("wand", StringComparison.Ordinal))
        {
            return "Wands";
        }

        if (baseLower.Contains("sceptre", StringComparison.Ordinal)
            || baseLower.Contains("scepter", StringComparison.Ordinal))
        {
            return "Sceptres";
        }

        if (baseLower.Contains("spear", StringComparison.Ordinal))
        {
            return "Spears";
        }

        if (baseLower.Contains("flail", StringComparison.Ordinal))
        {
            return "Flails";
        }

        if (baseLower.Contains("dagger", StringComparison.Ordinal))
        {
            return "Daggers";
        }

        if (baseLower.Contains("claw", StringComparison.Ordinal))
        {
            return "Claws";
        }

        if (baseLower.Contains("trap", StringComparison.Ordinal))
        {
            return "Traps";
        }

        if (baseLower.Contains("fishing rod", StringComparison.Ordinal))
        {
            return "Fishing Rods";
        }

        if (baseLower.Contains("buckler", StringComparison.Ordinal))
        {
            return "Bucklers";
        }

        if (baseLower.Contains("quiver", StringComparison.Ordinal))
        {
            return "Quivers";
        }

        if (baseLower.Contains("focus", StringComparison.Ordinal)
            || baseLower.Contains("foci", StringComparison.Ordinal))
        {
            return "Focus";
        }

        if (baseLower.Contains("shield", StringComparison.Ordinal))
        {
            return "Shields";
        }

        bool twoHand = baseLower.Contains("two hand", StringComparison.Ordinal)
            || baseLower.Contains("two-hand", StringComparison.Ordinal);
        if (baseLower.Contains("sword", StringComparison.Ordinal))
        {
            return twoHand ? "Two Hand Swords" : "One Hand Swords";
        }

        if (baseLower.Contains("axe", StringComparison.Ordinal))
        {
            return twoHand ? "Two Hand Axes" : "One Hand Axes";
        }

        if (baseLower.Contains("mace", StringComparison.Ordinal))
        {
            return twoHand ? "Two Hand Maces" : "One Hand Maces";
        }

        if (slotLower.Contains("weapon", StringComparison.Ordinal))
        {
            return "Weapons";
        }

        if (slotLower.Contains("offhand", StringComparison.Ordinal))
        {
            return "Shields";
        }

        return "";
    }

    private static bool IsSeparator(string line)
    {
        if (line.Length < 8)
        {
            return false;
        }

        foreach (char ch in line)
        {
            if (ch != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIgnoredMetadataLine(string line)
    {
        foreach (string prefix in IgnoredMetadataPrefixes)
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string exact in IgnoredMetadataExactLines)
        {
            if (string.Equals(line, exact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNonModLine(string line)
    {
        foreach (string prefix in NonModPrefixes)
        {
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string exact in NonModExactLines)
        {
            if (string.Equals(line, exact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string StripInlineTags(string line)
    {
        if (string.IsNullOrEmpty(line) || line.IndexOf('{') < 0)
        {
            return line;
        }

        return InlineTagRegex.Replace(line, "");
    }

    private static string NormalizeStatKey(string stat)
    {
        var builder = new StringBuilder(stat.Length);
        foreach (char ch in stat)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    private static IEnumerable<XElement> ChildElements(XElement parent, string localName) =>
        parent.Elements().Where(element => NameIs(element, localName));

    private static XElement? ChildElement(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(element => NameIs(element, localName));

    private static bool NameIs(XElement element, string localName) =>
        string.Equals(element.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase);

    private static string? Attr(XElement element, string localName) =>
        element.Attributes()
            .FirstOrDefault(attribute => string.Equals(attribute.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
            ?.Value;

    private static int IntAttr(XElement element, string localName, int fallback)
    {
        string? value = Attr(element, localName);
        if (value is null)
        {
            return fallback;
        }

        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : fallback;
    }

    private static bool BoolAttr(XElement element, string localName, bool fallback)
    {
        string? value = Attr(element, localName);
        if (value is null)
        {
            return fallback;
        }

        string trimmed = value.Trim();
        if (bool.TryParse(trimmed, out bool parsed))
        {
            return parsed;
        }

        if (trimmed == "1")
        {
            return true;
        }

        if (trimmed == "0")
        {
            return false;
        }

        return fallback;
    }

    private sealed record RawItemData(
        string Rarity,
        string Name,
        string BaseType,
        string ExplicitClass,
        List<string> BodyLines,
        List<string> KeyMods);
}
