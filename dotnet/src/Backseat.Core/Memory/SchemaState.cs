using System.Text.Json.Nodes;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

/// <summary>
/// Initial-state construction and normalization for backseat.character/v1.
/// Mirrors initial_state and normalize_state in Python memory/schema.py.
/// </summary>
public static class SchemaState
{
    public const string SchemaId = "backseat.character/v1";

    public static JsonObject InitialState(string schemaKey, string profileKey)
    {
        GameSchema schema = MemSchema.GetSchema(schemaKey);
        JsonObject character;
        JsonObject state;
        if (schema.Key == "poe2")
        {
            character = new JsonObject
            {
                ["name"] = "",
                ["class"] = "",
                ["ascendancy"] = "",
                ["level"] = null,
                ["league"] = "",
            };
            state = new JsonObject
            {
                ["schema"] = SchemaId,
                ["game"] = schema.Key,
                ["profile"] = profileKey,
                ["rev"] = 0,
                ["updated_at"] = "",
                ["character"] = character,
                ["goals"] = new JsonArray(),
                ["notes"] = new JsonArray(),
                ["skills"] = new JsonArray(),
                ["passives"] = new JsonObject
                {
                    ["keystones"] = new JsonArray(),
                    ["notables"] = new JsonArray(),
                    ["ascendancy"] = new JsonArray(),
                    ["points_total"] = null,
                    ["source"] = "",
                    ["updated_at"] = "",
                },
            };
        }
        else
        {
            character = new JsonObject
            {
                ["name"] = "",
                ["class"] = "",
                ["ascendancy"] = "",
                ["level"] = null,
                ["league"] = "",
                ["summary"] = "",
            };
            state = new JsonObject
            {
                ["schema"] = SchemaId,
                ["game"] = schema.Key,
                ["profile"] = profileKey,
                ["rev"] = 0,
                ["updated_at"] = "",
                ["character"] = character,
                ["goals"] = new JsonArray(),
                ["notes"] = new JsonArray(),
                ["loadout"] = new JsonArray(),
            };
        }

        return state;
    }

    public static JsonObject NormalizeState(JsonNode? data, string schemaKey, string profileKey)
    {
        GameSchema schema = MemSchema.GetSchema(schemaKey);
        JsonObject state = InitialState(schema.Key, profileKey);
        if (data is not JsonObject source)
        {
            return state;
        }

        foreach (KeyValuePair<string, JsonNode?> pair in source)
        {
            string key = pair.Key;
            JsonNode? value = pair.Value;
            if (key is "schema" or "game")
            {
                continue;
            }

            if (key == "character" && value is JsonObject characterObject)
            {
                var merged = (JsonObject)state["character"]!.DeepClone();
                foreach (KeyValuePair<string, JsonNode?> charPair in characterObject)
                {
                    merged[charPair.Key] = charPair.Value?.DeepClone();
                }

                state["character"] = merged;
            }
            else if (key == "passives" && schema.Key == "poe2" && value is JsonObject passivesObject)
            {
                var merged = (JsonObject)state["passives"]!.DeepClone();
                foreach (KeyValuePair<string, JsonNode?> passivePair in passivesObject)
                {
                    merged[passivePair.Key] = passivePair.Value?.DeepClone();
                }

                foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
                {
                    if (merged[fieldName] is not JsonArray)
                    {
                        merged[fieldName] = new JsonArray();
                    }
                }

                state["passives"] = merged;
            }
            else if (key is "skills" or "goals" or "notes" or "loadout")
            {
                state[key] = value is JsonArray array ? (JsonArray)array.DeepClone() : new JsonArray();
            }
            else if (key == "rev")
            {
                state["rev"] = JsonHelpers.TryGetInt(value, out int rev) && rev >= 0 ? rev : 0;
            }
            else if (key == "updated_at")
            {
                state["updated_at"] = JsonHelpers.IsTruthy(value)
                    ? Normalization.PythonStr(value)
                    : "";
            }
            else if (key == "profile")
            {
                state["profile"] = JsonHelpers.IsTruthy(value)
                    ? Normalization.PythonStr(value)
                    : profileKey;
            }
            else
            {
                state[key] = value?.DeepClone();
            }
        }

        state["schema"] = SchemaId;
        state["game"] = schema.Key;
        state["profile"] = profileKey;
        return state;
    }
}
