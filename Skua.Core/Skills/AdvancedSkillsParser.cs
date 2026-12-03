
using System.Globalization;
using Skua.Core.Models.Skills;
using System.Text.Json;

namespace Skua.Core.Skills;

public static class AdvancedSkillsParser
{
    public static AdvancedSkillsConfigJson ParseTextToJson(string textContent)
    {
        AdvancedSkillsConfigJson config = new();
        string[] lines = textContent.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            (string className, string classUseMode, string skillsStr, int skillTimeout, string skillUseMode)? entry = ParseLine(line);
            if (entry == null)
                continue;

            (string? className, string? classUseMode, string? skillsStr, int skillTimeout, string? skillUseMode) = entry.Value;

            if (!config.ContainsKey(className))
                config[className] = new Dictionary<string, SkillModeJson>();

            SkillModeJson modeEntry = new()
            {
                SkillUseMode = skillUseMode,
                SkillTimeout = skillTimeout,
                Skills = ParseSkills(skillsStr)
            };

            config[className][classUseMode] = modeEntry;
        }

        return config;
    }

    private static (string className, string classUseMode, string skillsStr, int skillTimeout, string skillUseMode)? ParseLine(string line)
    {
        string[] parts = line.Split(new[] { '=' }, 4);
        if (parts.Length < 3)
            return null;

        string classUseMode = parts[0].Trim();
        string className = parts[1].Trim();
        string skillsStr = parts[2].Trim();

        int skillTimeout = 100;
        string skillUseMode = "UseIfAvailable";

        if (parts.Length == 4)
        {
            string lastPart = parts[3].Trim();

            if (lastPart.Equals("Use if Available", StringComparison.OrdinalIgnoreCase))
            {
                skillUseMode = "UseIfAvailable";
            }
            else if (int.TryParse(string.Concat(lastPart.Where(char.IsDigit)), out int timeout))
            {
                skillTimeout = timeout;
                skillUseMode = "WaitForCooldown";
            }
        }

        return (className, classUseMode, skillsStr, skillTimeout, skillUseMode);
    }

    private static List<AdvancedSkillJson> ParseSkills(string skillsStr)
    {
        List<AdvancedSkillJson> skills = new();
        string[] skillEntries = skillsStr.Split('|');

        foreach (string skillEntry in skillEntries)
        {
            string trimmed = skillEntry.Trim();
            if (string.IsNullOrEmpty(trimmed))
                continue;

            if (!int.TryParse(trimmed.AsSpan(0, 1), out int skillId))
                continue;

            AdvancedSkillJson skill = new() { SkillId = skillId };

            if (trimmed.Length > 1)
            {
                string rulesPart = trimmed[1..].Trim();
                bool hasSkipFlag = rulesPart.EndsWith('S') || rulesPart.EndsWith('s');
                List<SkillRuleJson>? rules = ParseRules(rulesPart, out string multiAuraOperator);
                skill.Rules = rules?.Count > 0 ? rules : null;
                skill.SkipOnMatch = hasSkipFlag;
                if (SkillRuleText.HasOr(rulesPart))
                    skill.RuleOperator = "OR";

                bool hasMultiAura = rules?.Any(r => r.Type == "MultiAura") ?? false;
                skill.MultiAura = hasMultiAura;
                if (hasMultiAura)
                {
                    skill.MultiAuraOperator = multiAuraOperator;
                }
            }

            skills.Add(skill);
        }

        return skills;
    }

    private static List<SkillRuleJson> ParseRules(string rulesPart, out string multiAuraOperator)
    {
        ParsedSkillStep parsed = SkillRuleParser.Parse(rulesPart);
        multiAuraOperator = parsed.MultiAuraOperator == MultiAuraOperator.Or ? "OR" : "AND";

        List<SkillRuleJson> rules = new();
        List<SkillRuleJson> singleAuraRules = new();
        List<SkillRuleJson> multiAuraRules = new();

        foreach (ParsedSkillRule r in parsed.Rules)
        {
            string comparison = r.IsGreater ? "greater" : "less";
            switch (r.Kind)
            {
                case ParsedRuleKind.Wait:
                    SkillRuleJson waitRule = new() { Type = "Wait" };
                    if ((int)r.Value > 0)
                        waitRule.Timeout = (int)r.Value;
                    rules.Add(waitRule);
                    break;
                case ParsedRuleKind.PartyHealth:
                    rules.Add(new SkillRuleJson { Type = "PartyHealth", Value = (int)r.Value, Comparison = comparison, IsPercentage = r.IsPercentage });
                    break;
                case ParsedRuleKind.Health:
                    rules.Add(new SkillRuleJson { Type = "Health", Value = (int)r.Value, Comparison = comparison, IsPercentage = r.IsPercentage });
                    break;
                case ParsedRuleKind.Mana:
                    rules.Add(new SkillRuleJson { Type = "Mana", Value = (int)r.Value, Comparison = comparison, IsPercentage = r.IsPercentage });
                    break;
                case ParsedRuleKind.Aura:
                    singleAuraRules.Add(new SkillRuleJson { Type = "Aura", Value = r.Value, Comparison = comparison, AuraName = r.AuraName, AuraTarget = r.AuraTarget });
                    break;
                case ParsedRuleKind.MultiAura:
                    multiAuraRules.Add(new SkillRuleJson { Type = "MultiAura", Value = r.Value, Comparison = comparison, AuraName = r.AuraName, AuraTarget = r.AuraTarget });
                    break;
            }
        }

        rules.AddRange(singleAuraRules);
        rules.AddRange(multiAuraRules);

        if (rules.Count == 0)
            rules.Add(new SkillRuleJson { Type = "None" });

        return rules;
    }

    public static string ConvertJsonToJson(AdvancedSkillsConfigJson config)
    {
        JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        return JsonSerializer.Serialize(config, options);
    }

    public static List<AdvancedSkillJson> ParseSkillString(string skillsStr)
    {
        return ParseSkills(skillsStr);
    }
}