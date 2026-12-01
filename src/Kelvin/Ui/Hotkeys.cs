using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Kelvin.Ui
{
    /// <summary>Every action that can have a global hotkey, with its default.</summary>
    public static class HotkeyActions
    {
        public static readonly (string Id, string Label, string Default)[] All =
        {
            ("overlay", "Oyun içi göstergeyi aç/kapat", "Ctrl+Shift+O"),
            ("replay.save", "Anlık tekrarı kaydet", "Alt+F10"),
            ("replay.toggle", "Anlık tekrarı aç/kapat", "Alt+Shift+F10"),
            ("record.toggle", "Kaydı başlat/durdur", "Alt+F9"),
            ("mode.next", "Sonraki performans modu", "Ctrl+Shift+M"),
            ("mode.silent", "Sessiz mod", ""),
            ("mode.balanced", "Dengeli mod", ""),
            ("mode.turbo", "Turbo mod", ""),
            ("show", "Kelvin'i aç", ""),
        };

        public static string Keys(Sys.Settings s, string id)
        {
            if (s.Hotkeys != null && s.Hotkeys.TryGetValue(id, out var k)) return k ?? "";
            return All.First(a => a.Id == id).Default;
        }

        // ---- "Ctrl+Alt+F10" <-> RegisterHotKey modifiers + virtual key ----
        public static bool Parse(string text, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Split('+');
            foreach (var p in parts.Take(parts.Length - 1))
            {
                switch (p.Trim())
                {
                    case "Ctrl": mods |= 0x2; break;
                    case "Alt": mods |= 0x1; break;
                    case "Shift": mods |= 0x4; break;
                    case "Win": mods |= 0x8; break;
                    default: return false;
                }
            }
            string last = parts.Last().Trim();
            if (last.Length == 1 && char.IsDigit(last[0])) last = "D" + last;
            if (!Enum.TryParse(last, out Key key)) return false;
            vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            return vk != 0;
        }

        public static string Format(ModifierKeys m, Key k)
        {
            var parts = new List<string>();
            if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            string name = k >= Key.D0 && k <= Key.D9 ? ((int)(k - Key.D0)).ToString() : k.ToString();
            parts.Add(name);
            return string.Join("+", parts);
        }
    }

    /// <summary>Click, then press the keys. Esc cancels, Delete/Backspace clears.</summary>
    public sealed class HotkeyBox : Button
    {
        public string Keys { get; private set; }
        public event Action<string> Picked;
        bool listening;

        public HotkeyBox(string keys)
        {
            Style = (Style)Application.Current.Resources["Btn"];
            MinWidth = 170;
            HorizontalContentAlignment = HorizontalAlignment.Center;
            Keys = keys;
            Show();
            Click += (s, e) => { listening = true; Content = "Tuşa bas…  (Esc vazgeç, Del sil)"; Focus(); };
            LostKeyboardFocus += (s, e) => { if (listening) { listening = false; Show(); } };
        }

        void Show() => Content = string.IsNullOrEmpty(Keys) ? "Yok" : Keys;

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (!listening) { base.OnPreviewKeyDown(e); return; }
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { listening = false; Show(); return; }
            if (key == Key.Delete || key == Key.Back) { listening = false; Set(""); return; }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
            var mods = Keyboard.Modifiers;
            bool fkey = key >= Key.F1 && key <= Key.F24;
            if (mods == ModifierKeys.None && !fkey) { Content = "Ctrl, Alt ya da Shift ile birlikte bas"; return; }
            listening = false;
            Set(HotkeyActions.Format(mods, key));
        }

        void Set(string keys) { Keys = keys; Show(); Picked?.Invoke(keys); }
    }
}
