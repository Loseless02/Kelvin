using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Kelvin.Ui
{
    /// <summary>
    /// Turkish is the source language: every UI string is written in Turkish and looked up in
    /// en.tsv (Turkish TAB English) when English is on. Strings with {0} placeholders also match
    /// texts built at runtime ("Son {0} kaydedildi" matches "Son 2 dk kaydedildi").
    /// </summary>
    public static class L
    {
        public static bool English { get; private set; }
        public static CultureInfo Culture => CultureInfo.GetCultureInfo(English ? "en-US" : "tr-TR");

        static readonly Dictionary<string, string> exact = new Dictionary<string, string>();
        static readonly List<(Regex Re, string En)> patterns = new List<(Regex, string)>();
        static readonly Dictionary<string, string> memo = new Dictionary<string, string>();
        static bool loaded;

        /// <summary>"" follows Windows' display language.</summary>
        public static void Load(string lang)
        {
            // English Windows is common in Turkey: a Turkish region or keyboard counts as Turkish too
            if (string.IsNullOrEmpty(lang))
                lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" || CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "tr"
                       || System.Windows.Forms.InputLanguage.InstalledInputLanguages.Cast<System.Windows.Forms.InputLanguage>().Any(i => i.Culture.TwoLetterISOLanguageName == "tr")
                       ? "tr" : "en";
            English = lang == "en";
            memo.Clear();
            if (loaded || !English) return;
            loaded = true;
            using (var s = typeof(L).Assembly.GetManifestResourceStream("Kelvin.en.tsv"))
            using (var r = new StreamReader(s))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    int tab = line.IndexOf('\t');
                    if (tab <= 0 || line.StartsWith("#")) continue;
                    string tr = line.Substring(0, tab), en = line.Substring(tab + 1);
                    exact[tr] = en;
                    if (tr.Contains("{0}"))
                    {
                        string pattern = "^" + Regex.Replace(Regex.Escape(tr), @"\\\{(\d)}", m => "(?<a" + m.Groups[1].Value + ">.+?)") + "$";
                        patterns.Add((new Regex(pattern, RegexOptions.Compiled), en));
                    }
                }
            }
        }

        public static string T(string tr)
        {
            if (!English || string.IsNullOrEmpty(tr)) return tr;
            if (exact.TryGetValue(tr, out var en)) return en;
            if (memo.TryGetValue(tr, out en)) return en;
            en = tr;
            foreach (var (re, target) in patterns)
            {
                var m = re.Match(tr);
                if (!m.Success) continue;
                en = Regex.Replace(target, @"\{(\d)\}", x =>
                {
                    var g = m.Groups["a" + x.Groups[1].Value];
                    return g.Success ? T(g.Value) : x.Value;
                });
                break;
            }
            if (memo.Count > 5000) memo.Clear();
            memo[tr] = en;
            return en;
        }

        public static string F(string format, params object[] args) => string.Format(Culture, T(format), args);

        /// <summary>Translates the strings already placed in a piece of UI (XAML text, labels, names).</summary>
        public static void Translate(DependencyObject root)
        {
            if (!English || root == null) return;
            Walk(root, 0);
        }

        static void Walk(DependencyObject d, int depth)
        {
            if (depth > 60) return;
            switch (d)
            {
                case TextBlock tb:
                    if (tb.Inlines.Count <= 1 && !string.IsNullOrEmpty(tb.Text)) { var t = T(tb.Text); if (t != tb.Text) tb.Text = t; }
                    break;
                case ContentControl cc when cc.Content is string s:
                    { var t = T(s); if (t != s) cc.Content = t; }
                    break;
                case Window w:
                    w.Title = T(w.Title);
                    break;
            }
            if (d is FrameworkElement fe)
            {
                if (fe.ToolTip is string tip) fe.ToolTip = T(tip);
                var name = AutomationProperties.GetName(fe);
                if (!string.IsNullOrEmpty(name)) AutomationProperties.SetName(fe, T(name));
            }
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                if (child is DependencyObject c) Walk(c, depth + 1);
        }
    }
}
