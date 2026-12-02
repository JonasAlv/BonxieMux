using Skua.Core.Models.Skills;
using System;
using System.Collections.Generic;
using System.Text;

namespace Skua.App.Avalonia.ViewModels.AdvancedSkills;

internal static class SkillRuleCodec
{
    public static SkillRulesViewModel Parse(string rest)
    {
        if (string.IsNullOrEmpty(rest))
            return new SkillRulesViewModel();

        bool useRule = false, healthGreater = false, manaGreater = false, auraGreater = false, skip = false;
        bool healthIsPercentage = true, manaIsPercentage = true, partyHealthIsPercentage = true, partyHealthGreater = false;
        int waitVal = 0, healthVal = 0, manaVal = 0, auraTargetIndex = 0, partyHealthVal = 0;
        float auraVal = 0;
        string auraName = string.Empty;
        List<AuraCheckViewModel> multiAuraChecks = new();
        int multiAuraOp = 0;

        int pos = 0;
        while (pos < rest.Length)
        {
            if (pos + 1 < rest.Length && rest[pos] == 'W' && rest[pos + 1] == 'W')
            {
                useRule = true;
                pos += 2;
                int numStart = pos;
                while (pos < rest.Length && char.IsDigit(rest[pos]))
                    pos++;
                if (pos > numStart)
                    waitVal = int.Parse(rest[numStart..pos]);
                pos = SkipSpaces(rest, pos);
            }
            else if (pos + 1 < rest.Length && rest[pos] == 'P' && rest[pos + 1] == 'H')
            {
                useRule = true;
                pos = ReadThresholdCondition(rest, pos + 2, out partyHealthGreater, out partyHealthVal, out partyHealthIsPercentage);
            }
            else if (rest[pos] == 'H')
            {
                useRule = true;
                pos = ReadThresholdCondition(rest, pos + 1, out healthGreater, out healthVal, out healthIsPercentage);
            }
            else if (pos + 1 < rest.Length && rest[pos] == 'M' && rest[pos + 1] == 'A')
            {
                useRule = true;
                pos += 2;
                // Each check has its own comparison: one "MA>" must not turn the "MA<" checks after it into ">".
                bool mauraGreater = ReadComparison(rest, ref pos);

                string mauraName = string.Empty;
                float mauraVal = 0;
                int mauraTargetIndex = 0;

                if (pos < rest.Length && rest[pos] == '"')
                    mauraName = ReadQuotedString(rest, ref pos);

                pos = SkipSpaces(rest, pos);
                mauraVal = ReadFloat(rest, ref pos);
                pos = SkipSpaces(rest, pos);
                pos = ReadAuraTarget(rest, pos, ref mauraTargetIndex);
                pos = SkipSpaces(rest, pos);

                if (pos < rest.Length && (rest[pos] == '&' || rest[pos] == ':'))
                {
                    if (multiAuraChecks.Count == 0)
                        multiAuraOp = rest[pos] == ':' ? 1 : 0;
                    pos++;
                }

                if (!string.IsNullOrEmpty(mauraName))
                {
                    multiAuraChecks.Add(new()
                    {
                        AuraName = mauraName,
                        StackCount = mauraVal,
                        IsGreater = mauraGreater,
                        AuraTargetIndex = mauraTargetIndex
                    });
                }

                pos = SkipSpaces(rest, pos);
            }
            else if (rest[pos] == 'M')
            {
                useRule = true;
                pos = ReadThresholdCondition(rest, pos + 1, out manaGreater, out manaVal, out manaIsPercentage);
            }
            else if (rest[pos] == 'A')
            {
                useRule = true;
                pos++;
                auraGreater = ReadComparison(rest, ref pos);

                if (pos < rest.Length && rest[pos] == '"')
                {
                    auraName = ReadQuotedString(rest, ref pos);
                    pos = SkipSpaces(rest, pos);
                    auraVal = ReadFloat(rest, ref pos);
                }
                else
                {
                    int nameStart = pos;
                    int lastDigitStart = -1;
                    int lastDigitEnd = -1;

                    while (pos < rest.Length && rest[pos] != ' ')
                    {
                        if (char.IsDigit(rest[pos]))
                        {
                            if (lastDigitStart == -1)
                                lastDigitStart = pos;
                            lastDigitEnd = pos + 1;
                        }
                        else if (lastDigitStart != -1 && lastDigitEnd == pos)
                        {
                            lastDigitStart = -1;
                        }
                        pos++;
                    }

                    pos = SkipSpaces(rest, pos);

                    int valueStart = pos;
                    while (pos < rest.Length && (char.IsDigit(rest[pos]) || rest[pos] == '.'))
                        pos++;

                    if (lastDigitStart >= 0 && lastDigitEnd > lastDigitStart)
                    {
                        auraName = rest[nameStart..lastDigitStart].Trim();
                        if (float.TryParse(rest[lastDigitStart..lastDigitEnd], out float auraValParsed1))
                            auraVal = auraValParsed1;
                    }
                    else if (valueStart < pos && float.TryParse(rest[valueStart..pos], out float auraValParsed2))
                    {
                        auraName = rest[nameStart..valueStart].Trim();
                        auraVal = auraValParsed2;
                    }
                }

                pos = SkipSpaces(rest, pos);
                pos = ReadAuraTarget(rest, pos, ref auraTargetIndex);
                pos = SkipSpaces(rest, pos);
            }
            else if (rest[pos] == 'S')
            {
                useRule = skip = true;
                pos = SkipSpaces(rest, pos + 1);
            }
            else
            {
                pos++;
            }
        }

        SkillRulesViewModel rules = new()
        {
            UseRuleBool = useRule,
            WaitUseValue = waitVal,
            HealthGreaterThanBool = healthGreater,
            HealthUseValue = healthVal,
            HealthIsPercentage = healthIsPercentage,
            ManaGreaterThanBool = manaGreater,
            ManaUseValue = manaVal,
            ManaIsPercentage = manaIsPercentage,
            PartyMemberHealthGreaterThanBool = partyHealthGreater,
            PartyMemberHealthUseValue = partyHealthVal,
            PartyMemberHealthIsPercentage = partyHealthIsPercentage,
            AuraGreaterThanBool = auraGreater,
            AuraUseValue = multiAuraChecks.Count > 0 ? 0 : auraVal,
            AuraTargetIndex = auraTargetIndex,
            AuraName = multiAuraChecks.Count > 0 ? string.Empty : auraName,
            SkipUseBool = skip,
            MultiAuraBool = multiAuraChecks.Count > 0,
            MultiAuraOperatorIndex = multiAuraOp,
            MatchAnyBool = SkillRuleText.HasOr(rest)
        };
        foreach (AuraCheckViewModel check in multiAuraChecks)
            rules.MultiAuraChecks.Add(check);

        return rules;
    }

    public static string FormatDisplay(int skill, SkillRulesViewModel rules)
    {
        StringBuilder bob = new();
        bob.Append(skill);

        if (!rules.UseRuleBool)
            return bob.ToString();

        if (rules.WaitUseValue != 0)
            bob.Append($" - [Wait for {rules.WaitUseValue}]");

        List<string> conditions = new();

        if (rules.HealthUseValue != 0)
            conditions.Add($"[Health{(rules.HealthGreaterThanBool ? " ≥ " : " ≤ ")}{rules.HealthUseValue}{(rules.HealthIsPercentage ? "%" : "#")}]");

        if (rules.ManaUseValue != 0)
            conditions.Add($"[Mana{(rules.ManaGreaterThanBool ? " ≥ " : " ≤ ")}{rules.ManaUseValue}{(rules.ManaIsPercentage ? "%" : "#")}]");

        if (rules.PartyMemberHealthUseValue != 0)
            conditions.Add($"[Party HP{(rules.PartyMemberHealthGreaterThanBool ? " ≥ " : " ≤ ")}{rules.PartyMemberHealthUseValue}{(rules.PartyMemberHealthIsPercentage ? "%" : "#")}]");

        if (rules.MultiAuraBool && rules.MultiAuraChecks.Count > 0)
        {
            string opStr = rules.MultiAuraOperatorIndex == 1 ? "OR" : "AND";
            StringBuilder multi = new($"[Multi-Aura ({opStr})");
            foreach (AuraCheckViewModel check in rules.MultiAuraChecks)
                multi.Append($" '{check.AuraName}' {(check.IsGreater ? "≥" : "≤")} {check.StackCount}");
            multi.Append(']');
            conditions.Add(multi.ToString());
        }
        else if (rules.AuraUseValue != 0 || !string.IsNullOrEmpty(rules.AuraName))
        {
            string target = rules.AuraTargetIndex == 1 ? "Target" : "Self";
            conditions.Add($"[Aura ({target}){(string.IsNullOrEmpty(rules.AuraName) ? string.Empty : $" '{rules.AuraName}'")}{(rules.AuraGreaterThanBool ? " ≥ " : " ≤ ")}{rules.AuraUseValue}]");
        }

        if (conditions.Count > 0)
            bob.Append(" - ").Append(string.Join(rules.MatchAnyBool ? " OR " : " AND ", conditions));

        if (rules.SkipUseBool)
            bob.Append(" - [Skip if not available]");

        return bob.ToString();
    }

    public static string FormatRule(int skill, SkillRulesViewModel rules)
    {
        StringBuilder bob = new();
        bob.Append(skill);
        if (!rules.UseRuleBool)
            return bob.ToString();

        if (rules.WaitUseValue != 0)
            bob.Append($" WW{rules.WaitUseValue}");

        List<string> conditions = new();
        if (rules.HealthUseValue != 0)
            conditions.Add($"H{(rules.HealthGreaterThanBool ? ">" : "<")}{rules.HealthUseValue}{(rules.HealthIsPercentage ? "%" : "#")}");
        if (rules.ManaUseValue != 0)
            conditions.Add($"M{(rules.ManaGreaterThanBool ? ">" : "<")}{rules.ManaUseValue}{(rules.ManaIsPercentage ? "%" : "#")}");
        if (rules.PartyMemberHealthUseValue != 0)
            conditions.Add($"PH{(rules.PartyMemberHealthGreaterThanBool ? ">" : "<")}{rules.PartyMemberHealthUseValue}{(rules.PartyMemberHealthIsPercentage ? "%" : "#")}");

        if (rules.MultiAuraBool && rules.MultiAuraChecks.Count > 0)
        {
            string opChar = rules.MultiAuraOperatorIndex == 1 ? ":" : "&";
            List<string> group = new(rules.MultiAuraChecks.Count);
            foreach (AuraCheckViewModel check in rules.MultiAuraChecks)
            {
                string target = check.AuraTargetIndex == 1 ? " TARGET" : string.Empty;
                group.Add($"MA{(check.IsGreater ? ">" : "<")}\"{check.AuraName}\" {check.StackCount}{target}");
            }
            conditions.Add(string.Join(opChar, group));
        }
        else if (rules.AuraUseValue != 0 || !string.IsNullOrEmpty(rules.AuraName))
        {
            string target = rules.AuraTargetIndex == 1 ? " TARGET" : string.Empty;
            conditions.Add($"A{(rules.AuraGreaterThanBool ? ">" : "<")}\"{rules.AuraName}\" {rules.AuraUseValue}{target}");
        }

        if (conditions.Count > 0)
            bob.Append(' ').Append(string.Join(rules.MatchAnyBool ? " OR " : " ", conditions));
        if (rules.SkipUseBool)
            bob.Append('S');

        return bob.ToString();
    }

    private static int ReadThresholdCondition(string rest, int pos, out bool isGreater, out int value, out bool isPercentage)
    {
        isGreater = ReadComparison(rest, ref pos);
        value = 0;
        isPercentage = true;

        int numStart = pos;
        while (pos < rest.Length && char.IsDigit(rest[pos]))
            pos++;
        if (pos > numStart)
            value = int.Parse(rest[numStart..pos]);

        if (pos < rest.Length && rest[pos] == '#')
        {
            isPercentage = false;
            pos++;
        }
        else if (pos < rest.Length && rest[pos] == '%')
        {
            pos++;
        }

        return SkipSpaces(rest, pos);
    }

    private static bool ReadComparison(string rest, ref int pos)
    {
        if (pos >= rest.Length)
            return false;

        if (rest[pos] == '>')
        {
            pos++;
            return true;
        }

        if (rest[pos] == '<')
            pos++;

        return false;
    }

    private static string ReadQuotedString(string rest, ref int pos)
    {
        pos++;
        int nameStart = pos;
        while (pos < rest.Length && rest[pos] != '"')
        {
            if (rest[pos] == '\\' && pos + 1 < rest.Length && rest[pos + 1] == '"')
                pos += 2;
            else
                pos++;
        }

        string rawName = rest[nameStart..pos];
        if (pos < rest.Length && rest[pos] == '"')
            pos++;

        return rawName.Replace("\\\"", "\"").Trim();
    }

    private static float ReadFloat(string rest, ref int pos)
    {
        int valueStart = pos;
        while (pos < rest.Length && (char.IsDigit(rest[pos]) || rest[pos] == '.'))
            pos++;

        return valueStart < pos && float.TryParse(rest[valueStart..pos], out float parsed) ? parsed : 0;
    }

    private static int ReadAuraTarget(string rest, int pos, ref int targetIndex)
    {
        if (string.Compare(rest, pos, "TARGET", 0, 6, StringComparison.OrdinalIgnoreCase) == 0)
        {
            targetIndex = 1;
            return pos + 6;
        }

        return string.Compare(rest, pos, "SELF", 0, 4, StringComparison.OrdinalIgnoreCase) == 0 ? pos + 4 : pos;
    }

    private static int SkipSpaces(string rest, int pos)
    {
        while (pos < rest.Length && rest[pos] == ' ')
            pos++;
        return pos;
    }
}
