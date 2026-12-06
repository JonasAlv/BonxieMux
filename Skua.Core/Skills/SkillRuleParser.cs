using System.Globalization;
using Skua.Core.Models.Skills;

namespace Skua.Core.Skills;

internal enum ParsedRuleKind
{
    Wait,
    PartyHealth,
    Health,
    Mana,
    Aura,
    MultiAura
}

internal readonly record struct ParsedSkillRule(
    ParsedRuleKind Kind,
    bool IsGreater,
    float Value,
    bool IsPercentage,
    string? AuraName,
    string AuraTarget);

internal sealed record ParsedSkillStep(
    List<ParsedSkillRule> Rules,
    bool ShouldSkip,
    bool HasOr,
    MultiAuraOperator MultiAuraOperator);

/// <summary>
/// Unified parser for the Skua advanced-skill rule DSL shared by runtime execution and JSON serialization.
/// </summary>
internal static class SkillRuleParser
{
    public static ParsedSkillStep Parse(string rulesPart)
    {
        if (string.IsNullOrWhiteSpace(rulesPart))
            return new ParsedSkillStep(new List<ParsedSkillRule>(), false, false, MultiAuraOperator.And);

        List<ParsedSkillRule> rules = new();
        MultiAuraOperator multiAuraOp = MultiAuraOperator.And;
        bool shouldSkip = false;
        bool hasOr = SkillRuleText.HasOr(rulesPart);

        int pos = 0;
        while (pos < rulesPart.Length)
        {
            if (char.IsWhiteSpace(rulesPart[pos]))
            {
                pos++;
                continue;
            }

            if (pos + 1 < rulesPart.Length
                && (rulesPart[pos] is 'm' or 'M')
                && (rulesPart[pos + 1] is 'a' or 'A'))
            {
                pos += 2;
                bool isGreater = ReadComparison(rulesPart, ref pos);
                (string auraName, float auraValue) = ReadAuraNameAndValue(rulesPart, ref pos, allowUnquoted: false);
                SkipSpaces(rulesPart, ref pos);
                string auraTarget = ReadAuraTarget(rulesPart, ref pos);
                SkipSpaces(rulesPart, ref pos);

                if (pos < rulesPart.Length && (rulesPart[pos] == '&' || rulesPart[pos] == ':'))
                {
                    multiAuraOp = rulesPart[pos] == ':' ? MultiAuraOperator.Or : MultiAuraOperator.And;
                    pos++;
                }

                if (!string.IsNullOrEmpty(auraName))
                    rules.Add(new ParsedSkillRule(ParsedRuleKind.MultiAura, isGreater, auraValue, false, auraName, auraTarget));
                continue;
            }

            if (pos + 1 < rulesPart.Length
                && (rulesPart[pos] is 'p' or 'P')
                && (rulesPart[pos + 1] is 'h' or 'H'))
            {
                pos += 2;
                (bool isGreater, float val, bool isPct) = ReadStatRule(rulesPart, ref pos);
                rules.Add(new ParsedSkillRule(ParsedRuleKind.PartyHealth, isGreater, val, isPct, null, "self"));
                continue;
            }

            if (rulesPart[pos] is 'h' or 'H')
            {
                pos++;
                (bool isGreater, float val, bool isPct) = ReadStatRule(rulesPart, ref pos);
                rules.Add(new ParsedSkillRule(ParsedRuleKind.Health, isGreater, val, isPct, null, "self"));
                continue;
            }

            if (rulesPart[pos] is 'm' or 'M')
            {
                pos++;
                (bool isGreater, float val, bool isPct) = ReadStatRule(rulesPart, ref pos);
                rules.Add(new ParsedSkillRule(ParsedRuleKind.Mana, isGreater, val, isPct, null, "self"));
                continue;
            }

            if (rulesPart[pos] is 'a' or 'A')
            {
                pos++;
                bool isGreater = ReadComparison(rulesPart, ref pos);
                (string auraName, float auraValue) = ReadAuraNameAndValue(rulesPart, ref pos, allowUnquoted: true);
                SkipSpaces(rulesPart, ref pos);
                string auraTarget = ReadAuraTarget(rulesPart, ref pos);

                if (!string.IsNullOrEmpty(auraName))
                    rules.Add(new ParsedSkillRule(ParsedRuleKind.Aura, isGreater, auraValue, false, auraName, auraTarget));
                continue;
            }

            if (rulesPart[pos] is 'w' or 'W')
            {
                pos++;
                if (pos < rulesPart.Length && (rulesPart[pos] is 'w' or 'W'))
                    pos++;

                int numStart = pos;
                while (pos < rulesPart.Length && char.IsDigit(rulesPart[pos]))
                    pos++;

                if (pos > numStart && int.TryParse(rulesPart[numStart..pos], NumberStyles.Integer, CultureInfo.InvariantCulture, out int waitVal))
                    rules.Add(new ParsedSkillRule(ParsedRuleKind.Wait, true, waitVal, false, null, "self"));
                continue;
            }

            if (rulesPart[pos] is 's' or 'S')
            {
                shouldSkip = true;
                pos++;
                continue;
            }

            pos++;
        }

        return new ParsedSkillStep(rules, shouldSkip, hasOr, multiAuraOp);
    }

    private static void SkipSpaces(string s, ref int pos)
    {
        while (pos < s.Length && s[pos] == ' ')
            pos++;
    }

    private static bool ReadComparison(string s, ref int pos)
    {
        if (pos < s.Length && s[pos] == '>')
        {
            pos++;
            return true;
        }
        if (pos < s.Length && s[pos] == '<')
            pos++;
        return false;
    }

    private static (bool IsGreater, float Value, bool IsPercentage) ReadStatRule(string s, ref int pos)
    {
        bool isGreater = ReadComparison(s, ref pos);
        int numStart = pos;
        while (pos < s.Length && char.IsDigit(s[pos]))
            pos++;

        float value = 0;
        if (pos > numStart && float.TryParse(s[numStart..pos], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            value = parsed;

        bool isPct = true;
        if (pos < s.Length && (s[pos] == '%' || s[pos] == '#'))
        {
            isPct = s[pos] == '%';
            pos++;
        }

        return (isGreater, value, isPct);
    }

    private static (string AuraName, float AuraValue) ReadAuraNameAndValue(string s, ref int pos, bool allowUnquoted)
    {
        string auraName = string.Empty;
        float auraValue = 0;

        if (pos < s.Length && s[pos] == '"')
        {
            pos++;
            int nameStart = pos;
            while (pos < s.Length && s[pos] != '"')
            {
                if (s[pos] == '\\' && pos + 1 < s.Length && s[pos + 1] == '"')
                    pos += 2;
                else
                    pos++;
            }
            auraName = s[nameStart..pos].Replace("\\\"", "\"").Trim();
            if (pos < s.Length && s[pos] == '"')
                pos++;

            SkipSpaces(s, ref pos);
            auraValue = ReadFloat(s, ref pos);
            return (auraName, auraValue);
        }

        if (!allowUnquoted)
        {
            SkipSpaces(s, ref pos);
            auraValue = ReadFloat(s, ref pos);
            return (auraName, auraValue);
        }

        int unquotedStart = pos;
        int lastDigitStart = -1;
        int lastDigitEnd = -1;
        while (pos < s.Length && s[pos] != ' ')
        {
            if (char.IsDigit(s[pos]))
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

        SkipSpaces(s, ref pos);
        int valueStart = pos;
        float trailingFloat = ReadFloat(s, ref pos);

        if (pos > valueStart)
        {
            auraName = s[unquotedStart..valueStart].Trim();
            auraValue = trailingFloat;
        }
        else if (lastDigitStart >= 0 && lastDigitEnd > lastDigitStart
            && float.TryParse(s[lastDigitStart..lastDigitEnd], NumberStyles.Float, CultureInfo.InvariantCulture, out float embedded))
        {
            auraName = s[unquotedStart..lastDigitStart].Trim();
            auraValue = embedded;
        }
        else
        {
            auraName = s[unquotedStart..valueStart].Trim();
        }

        return (auraName, auraValue);
    }

    private static float ReadFloat(string s, ref int pos)
    {
        int numStart = pos;
        while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.'))
            pos++;
        return pos > numStart && float.TryParse(s[numStart..pos], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
            ? parsed
            : 0;
    }

    private static string ReadAuraTarget(string s, ref int pos)
    {
        if (pos >= s.Length || !char.IsLetter(s[pos]))
            return "self";

        int targetEnd = pos;
        while (targetEnd < s.Length && char.IsLetter(s[targetEnd]))
            targetEnd++;

        ReadOnlySpan<char> token = s.AsSpan(pos, targetEnd - pos);
        if (token.Equals("TARGET", StringComparison.OrdinalIgnoreCase))
        {
            pos = targetEnd;
            return "target";
        }
        if (token.Equals("SELF", StringComparison.OrdinalIgnoreCase))
        {
            pos = targetEnd;
            return "self";
        }

        return "self";
    }
}
