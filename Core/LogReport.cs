using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MetroTunes.Core
{
    /// <summary>One log entry: its time and the cleaned text.</summary>
    public sealed class LogEntry
    {
        public string Time { get; set; }
        public string Text { get; set; }
    }

    /// <summary>
    /// Makes the logs safe to share: removes links, sign-in details, addresses, file paths and device
    /// names. Song ids stay, so a broken song can be found.
    /// </summary>
    public static class LogReport
    {
        private const string Secret = "[removed]";

        private static readonly Regex EntryStart =
            new Regex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)  ", RegexOptions.Multiline);

        // The logs also hold normal steps, some with names from the user's music. Only what went wrong is shown.
        private static readonly Regex Trouble = new Regex(
            @"CRASH|ERROR|fail|refused|cancelled|not answered|not saved|not found|not prepared|can't be|no link|no audio|gone|stopped answering|battery|0x[0-9A-F]{8}|^page: ");

        // The order matters: later rules count on earlier ones.
        private static readonly KeyValuePair<Regex, string>[] Rules =
        {
            // Whole links, and stream servers too: their name shows roughly where the user is.
            Rule(@"\b[a-z][a-z0-9+.\-]*://[^\s""'<>]+", "[link removed]"),
            Rule(@"\b[a-z0-9.\-]+\.googlevideo\.com\b[^\s""'<>]*", "[link removed]"),
            // Sign-in details: by name, then by what Google's look like.
            Rule(@"\b(bearer|basic)\s+[^\s""',;]+", "$1 " + Secret),
            Rule(@"([""']?\b(?:access_token|refresh_token|id_token|token|client_id|client_secret|device_code|user_code|code_verifier|code|key|api_key|password|authorization|cookie|visitor_?data|visitor_?id)[""']?\s*[=:]\s*)(?!\d{3}\b|0x)(?:""[^""]*""|'[^']*'|[^\s""',;&]+)", "$1" + Secret),
            Rule(@"\bya29\.[\w.\-]+", Secret),
            Rule(@"\b1//[\w\-]+", Secret),
            Rule(@"\b(?:GOCSPX-|AIza)[\w\-]+", Secret),
            Rule(@"\b[\w\-]+\.apps\.googleusercontent\.com\b", Secret),
            Rule(@"\bproject \d{6,}", "project " + Secret),
            // Where and who.
            Rule(@"\b[\w.+\-]+@[\w\-]+(?:\.[\w\-]+)+", "[address removed]"),
            Rule(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[address removed]"),
            Rule(@"\b(?:[0-9a-f]{1,4}:){4,7}[0-9a-f]{0,4}(?::[0-9a-f]{1,4})*", "[address removed]"),
            Rule(@"\b[a-z]:\\[^\r\n""]*", "[file removed]"),
            // A headset is often named after its owner.
            Rule(@"\bdevice: (?!default\b)[^\r\n]*", "device: other"),
            // Any other long run of letters and digits may be a secret.
            Rule(@"(?=[\w\-%]*\d)[\w\-%]{40,}", Secret),
        };

        private static KeyValuePair<Regex, string> Rule(string pattern, string with)
        {
            return new KeyValuePair<Regex, string>(new Regex(pattern, RegexOptions.IgnoreCase), with);
        }

        public static string Clean(string text)
        {
            foreach (var r in Rules) text = r.Key.Replace(text, r.Value);
            return text;
        }

        /// <summary>What went wrong in both logs, newest first, cleaned, up to about maxChars.</summary>
        public static List<LogEntry> Entries(string app, string task, int maxChars)
        {
            var all = Read(app);
            all.AddRange(Read(task));
            var list = new List<LogEntry>();
            var used = 0;
            foreach (var e in all.OrderByDescending(e => e.Time, StringComparer.Ordinal))
            {
                used += e.Time.Length + e.Text.Length + 4;
                if (used > maxChars && list.Count > 0) break;
                list.Add(e);
            }
            return list;
        }

        private static List<LogEntry> Read(string log)
        {
            var list = new List<LogEntry>();
            log = log ?? "";
            var starts = EntryStart.Matches(log);
            int end = log.Length;
            for (int i = starts.Count - 1; i >= 0; i--)
            {
                var m = starts[i];
                int from = m.Index + m.Length;
                var text = log.Substring(from, end - from).Trim();
                end = m.Index;
                if (Trouble.IsMatch(text) && !(text.StartsWith("page: ") && text.EndsWith(" songs"))) list.Add(new LogEntry { Time = m.Groups[1].Value, Text = Clean(text) });
            }
            return list;
        }

        public static string Compose(string phone, List<LogEntry> entries)
        {
            var sb = new StringBuilder();
            sb.Append(phone).Append("\r\n\r\n");
            if (entries.Count == 0) sb.Append("no errors\r\n");
            foreach (var e in entries) sb.Append(e.Time).Append("  ").Append(e.Text).Append("\r\n\r\n");
            return sb.ToString();
        }
    }
}
