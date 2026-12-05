using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;

namespace GisAgent.ArcMap
{
    // Present common Markdown as native text runs; never execute HTML or remote code.
    internal static class ReplyMarkup
    {
        internal sealed class Run
        {
            internal int Start, Length;
            internal bool Bold, Code, Link;
            internal Color ForeColor = Color.Empty;
            internal Color BackColor = Color.Empty;
        }
        internal sealed class LinkSpan
        {
            internal int Start, Length;
            internal string Target;
        }
        internal sealed class Result
        {
            internal string Text;
            internal readonly List<Run> Runs = new List<Run>();
            internal readonly List<LinkSpan> Links = new List<LinkSpan>();
        }
        private static readonly Regex InlinePattern = new Regex(
            @"\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\(((?:https?|gis-locate)://[^)\r\n]+)\)|(https?://[^\s<>()]+)",
            RegexOptions.Compiled);
        private static readonly Regex FeatureIdPattern = new Regex(
            @"(?<![A-Za-z0-9_])(?<prefix>FID|OBJECTID|OID)(?![A-Za-z0-9_])(?<sep>\s*[:=：#]?\s*)(?<ids>\d{1,9}(?:\s*[,，、/]\s*\d{1,9})*)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SingleNumberPattern = new Regex(@"\d{1,9}", RegexOptions.Compiled);

        private sealed class BadgeRule
        {
            internal readonly string Pattern;
            internal readonly string Token;
            internal readonly string BadgeText;
            internal readonly Color Fore;
            internal readonly Color Back;
            internal BadgeRule(string pattern, string token, string badgeText, Color fore, Color back)
            {
                Pattern = pattern; Token = token; BadgeText = badgeText; Fore = fore; Back = back;
            }
        }

        private static readonly BadgeRule[] BadgeRules =
        {
            new BadgeRule("(?:[\u2611\u2705\u2714]|\uD83D\uDDF9|\uD83C\uDD97)\uFE0F?\\s*", "\uE001", " ✓ ", Color.FromArgb(4, 120, 87), Color.FromArgb(220, 252, 231)),
            new BadgeRule("(?:[\u26A0\u26A1])\uFE0F?\\s*", "\uE002", " ⚠ ", Color.FromArgb(180, 83, 9), Color.FromArgb(254, 243, 199)),
            new BadgeRule("(?:[\u274C\u274E\u26D4]|\uD83D\uDEAB)\uFE0F?\\s*", "\uE003", " ✕ ", Color.FromArgb(185, 28, 28), Color.FromArgb(254, 226, 226)),
            new BadgeRule("(?:[\u2728\u2B50]|\uD83D\uDCA1)\uFE0F?\\s*", "\uE004", " ★ ", Color.FromArgb(109, 40, 217), Color.FromArgb(237, 233, 254)),
            new BadgeRule("(?:\uD83D\uDCCC|\uD83D\uDCCD|\uD83C\uDFAF|\uD83D\uDE80)\uFE0F?\\s*", "\uE005", " ● ", Color.FromArgb(29, 78, 216), Color.FromArgb(219, 234, 254)),
            new BadgeRule("(?:\uD83D\uDCCA|\uD83D\uDCC8|\uD83D\uDCC9)\uFE0F?\\s*", "\uE006", " ■ ", Color.FromArgb(15, 118, 110), Color.FromArgb(204, 251, 241)),
            new BadgeRule("(?:\uD83D\uDDFA|\uD83C\uDF10|\uD83E\uDDED)\uFE0F?\\s*", "\uE007", " ◆ ", Color.FromArgb(3, 105, 161), Color.FromArgb(224, 242, 254)),
            new BadgeRule("(?:\uD83D\uDCC1|\uD83D\uDCC2|\uD83D\uDCC4|\uD83D\uDCDD|\uD83D\uDC49|[\u25B8\u25B6])\uFE0F?\\s*", "\uE008", " ▸ ", Color.FromArgb(67, 56, 202), Color.FromArgb(224, 231, 255)),
            new BadgeRule("(?:\uD83D\uDD0D|\uD83D\uDD0E)\uFE0F?\\s*", "\uE009", " ◎ ", Color.FromArgb(126, 34, 206), Color.FromArgb(243, 232, 255)),
        };

        private static readonly Regex BadgeTokenRegex = new Regex("([\uE001-\uE009])", RegexOptions.Compiled);
        private static readonly Regex CatchAllEmojiRegex = new Regex("[\uD83C-\uDBFF][\uDC00-\uDFFF][\uFE0E\uFE0F]?|[\u2600-\u27BF]\uFE0F?", RegexOptions.Compiled);

        internal static Result Render(string source, string defaultLayer = null, bool colorful = true)
        {
            var result = new Result(); var text = new StringBuilder(); var code = false;
            var lines = (source ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++) {
                var line = lines[lineIndex];
                if (Regex.IsMatch(line, @"^\s*```")) { code = !code; continue; }
                if (text.Length > 0) text.Append('\n');
                if (code) { Append(text, result, line, false, true, false, colorful ? Color.FromArgb(15, 23, 42) : Color.Empty, colorful ? Color.FromArgb(241, 245, 249) : Color.Empty); continue; }
                // RichEdit miscalculates advance width on Unicode symbol/emoji fallbacks
                // and overlaps adjacent CJK characters. Convert to padded native tokens first.
                line = Regex.Replace(line, "([0-9])\uFE0F?\u20E3\\s*", "$1. ");
                foreach (var rule in BadgeRules) line = Regex.Replace(line, rule.Pattern, rule.Token);
                line = CatchAllEmojiRegex.Replace(line, "• ");
                line = line.Replace("\uFE0F", "").Replace("\uFE0E", "").Replace("\u200D", "");
                line = Regex.Replace(line, @"^(\s*)[-*+]\s+\[([xX ])\]\s*", match => match.Groups[1].Value + (match.Groups[2].Value == " " ? "□ " : "\uE001"));
                line = Regex.Replace(line, @"^(\s*)[-*+]\s+", "$1• ");
                var heading = Regex.Match(line, @"^\s*#{1,6}\s+(.+)$");
                if (heading.Success) line = heading.Groups[1].Value;
                var headingColor = heading.Success && colorful ? Color.FromArgb(30, 58, 138) : Color.Empty;
                var position = 0;
                foreach (Match match in InlinePattern.Matches(line)) {
                    AppendWithBadgesAndLinks(text, result, line.Substring(position, match.Index - position), heading.Success, false, defaultLayer, colorful, headingColor);
                    if (match.Groups[1].Success) AppendWithBadgesAndLinks(text, result, match.Groups[1].Value, true, false, defaultLayer, colorful, headingColor);
                    else if (match.Groups[2].Success) AppendWithBadgesAndLinks(text, result, match.Groups[2].Value, heading.Success, true, defaultLayer, colorful, Color.Empty);
                    else if (match.Groups[3].Success) {
                        var label = match.Groups[3].Value; var url = match.Groups[4].Value.Trim();
                        AppendLink(text, result, ExpandBadgePlain(label), url, heading.Success, false);
                    }
                    else {
                        var url = match.Groups[5].Value.Trim();
                        AppendLink(text, result, url, url, heading.Success, false);
                    }
                    position = match.Index + match.Length;
                }
                AppendWithBadgesAndLinks(text, result, line.Substring(position), heading.Success, false, defaultLayer, colorful, headingColor);
            }
            result.Text = text.ToString(); return result;
        }
        private static string ExpandBadgePlain(string value)
        {
            foreach (var rule in BadgeRules) value = value.Replace(rule.Token, rule.BadgeText.TrimStart());
            return value;
        }
        private static void AppendWithBadgesAndLinks(StringBuilder text, Result result, string segment, bool bold, bool code, string defaultLayer, bool colorful, Color textColor)
        {
            if (string.IsNullOrEmpty(segment)) return;
            var pos = 0;
            foreach (Match m in BadgeTokenRegex.Matches(segment)) {
                if (m.Index > pos) AppendWithFeatureLinks(text, result, segment.Substring(pos, m.Index - pos), bold, code, defaultLayer, colorful, textColor);
                var rule = BadgeRules[m.Value[0] - '\uE001'];
                if (colorful) {
                    Append(text, result, rule.BadgeText, true, false, false, rule.Fore, rule.Back);
                    Append(text, result, " ", false, false, false, Color.Empty, Color.Empty);
                } else {
                    Append(text, result, rule.BadgeText.TrimStart(), bold, false, false, Color.Empty, Color.Empty);
                }
                pos = m.Index + m.Length;
            }
            if (pos < segment.Length) AppendWithFeatureLinks(text, result, segment.Substring(pos), bold, code, defaultLayer, colorful, textColor);
        }
        private static string BuildLocateUrl(string defaultLayer, string oidText)
        {
            return "gis-locate://locate?" +
                (string.IsNullOrWhiteSpace(defaultLayer) ? "" : "layer=" + Uri.EscapeDataString(defaultLayer) + "&") +
                "oids=" + oidText;
        }
        private static void AppendWithFeatureLinks(StringBuilder text, Result result, string segment, bool bold, bool code, string defaultLayer, bool colorful, Color textColor)
        {
            if (string.IsNullOrEmpty(segment)) return;
            var codeFore = code && colorful ? Color.FromArgb(157, 23, 77) : textColor;
            var codeBack = code && colorful ? Color.FromArgb(241, 245, 249) : Color.Empty;
            var pos = 0;
            foreach (Match match in FeatureIdPattern.Matches(segment)) {
                if (match.Index > pos) Append(text, result, segment.Substring(pos, match.Index - pos), bold, code, false, codeFore, codeBack);
                var idsGroup = match.Groups["ids"];
                var idMatches = SingleNumberPattern.Matches(idsGroup.Value);
                if (idMatches.Count > 0) {
                    var firstId = idMatches[0];
                    var prefixAndFirst = match.Groups["prefix"].Value + match.Groups["sep"].Value + firstId.Value;
                    AppendLink(text, result, prefixAndFirst, BuildLocateUrl(defaultLayer, firstId.Value), bold, code);
                    var subPos = firstId.Index + firstId.Length;
                    for (var i = 1; i < idMatches.Count; i++) {
                        var nextId = idMatches[i];
                        if (nextId.Index > subPos) Append(text, result, idsGroup.Value.Substring(subPos, nextId.Index - subPos), bold, code, false, codeFore, codeBack);
                        AppendLink(text, result, nextId.Value, BuildLocateUrl(defaultLayer, nextId.Value), bold, code);
                        subPos = nextId.Index + nextId.Length;
                    }
                    if (subPos < idsGroup.Value.Length) Append(text, result, idsGroup.Value.Substring(subPos), bold, code, false, codeFore, codeBack);
                } else {
                    Append(text, result, match.Value, bold, code, false, codeFore, codeBack);
                }
                pos = match.Index + match.Length;
            }
            if (pos < segment.Length) Append(text, result, segment.Substring(pos), bold, code, false, codeFore, codeBack);
        }
        private static void AppendLink(StringBuilder text, Result result, string label, string target, bool bold, bool code)
        {
            if (string.IsNullOrEmpty(label)) return;
            result.Links.Add(new LinkSpan { Start = text.Length, Length = label.Length, Target = target });
            Append(text, result, label, bold, code, true, Color.Empty, Color.Empty);
        }
        private static void Append(StringBuilder text, Result result, string value, bool bold, bool code, bool link, Color foreColor, Color backColor)
        {
            if (value.Length == 0) return;
            if (bold || code || link || !foreColor.IsEmpty || !backColor.IsEmpty)
                result.Runs.Add(new Run { Start = text.Length, Length = value.Length, Bold = bold, Code = code, Link = link, ForeColor = foreColor, BackColor = backColor });
            text.Append(value);
        }
    }
}
