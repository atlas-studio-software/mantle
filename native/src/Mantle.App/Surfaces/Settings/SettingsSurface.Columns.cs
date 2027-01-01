using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings.Kit;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Mantle.App.Surfaces.SettingsIsland;

internal sealed partial class SettingsSurface
{
    /// <summary>A small row of columns (the hours of a day, the days of a week), each to the tallest. With a write one is
    /// picked: one tab stop, the arrows pick the next, as on Electron's page. Without one they are only shown. The heights
    /// are set, never moving.</summary>
    sealed class ColumnsCtl : RowCtl
    {
        const double High = 84, Least = 4, Widest = 36;
        sealed class Col
        {
            public string Key = "";
            public required FrameworkElement Root;
            public ToggleButton? Button;
            public required Border Bar;
            public required TextBlock Label, Value;
        }
        readonly LauncherGrid _line = new(AutomationControlType.List);
        readonly List<Col> _cols = new();
        readonly bool _picks;

        public ColumnsCtl(SettingsSurface s, RowView v) : base(s, v, wide: true)
        {
            _picks = v.Def.Write != null;
            _line.ColumnSpacing = _picks ? 4 : 0;
            Named(_line, "settings.row." + v.Id, v.Label);
            _line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Side.Children.Add(_line);
        }

        protected override DependencyObject? Teller => _line;
        protected override void Enable(bool on) { foreach (var c in _cols) if (c.Button is { } b) b.IsEnabled = on; }
        public override void Focus() => (Picked ?? _cols.FirstOrDefault())?.Button?.Focus(FocusState.Programmatic);
        Col? Picked => _cols.FirstOrDefault(c => c.Key == V.Value.ToString());

        protected override void Show(RowView? old)
        {
            var at = (V.Data as ColumnsData)?.Columns ?? Array.Empty<Column>();
            if (!at.Select(c => c.Key).SequenceEqual(_cols.Select(c => c.Key)))
            {
                bool had = S.Has(_line);
                _line.Children.Clear(); _line.ColumnDefinitions.Clear(); _cols.Clear();
                for (int i = 0; i < at.Count; i++) Make(at, i);
                Enable(!V.Disabled && !V.Waiting);
                Put(at);
                if (had) { _line.UpdateLayout(); Focus(); }
            }
            else Put(at);
            Speak(_line);
        }

        void Put(IReadOnlyList<Column> at)
        {
            var picked = Picked;
            for (int i = 0; i < _cols.Count; i++)
            {
                var (c, d) = (_cols[i], at[i]);
                double share = Math.Clamp(d.Share, 0, 1);                     // a little is not nothing, and nothing is a line at the foot
                c.Bar.Height = share > 0 ? Math.Max(Least, Math.Round(share * High)) : 2;
                c.Bar.Background = S.B(share > 0 ? OwnedInk.AccentKey : "LvBarFillStrong");
                c.Label.Text = d.Label;
                c.Value.Text = d.Value ?? "";
                c.Value.Visibility = string.IsNullOrEmpty(d.Value) ? Visibility.Collapsed : Visibility.Visible;
                if (AutomationProperties.GetName(c.Root) != d.Name)
                {
                    AutomationProperties.SetName(c.Root, d.Name);
                    ToolTipService.SetToolTip(c.Root, d.Name);
                }
                if (c.Button is not { } b) continue;
                bool on = ReferenceEquals(c, picked);
                b.IsChecked = on;
                b.IsTabStop = on || picked == null && i == 0;
                c.Label.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                c.Label.Foreground = S.B(on ? "LvBarInk" : "LvBarInk2");
            }
        }

        void Make(IReadOnlyList<Column> at, int i)
        {
            var bar = new Border { CornerRadius = new CornerRadius(_picks ? 4 : 2), MaxWidth = Widest, VerticalAlignment = VerticalAlignment.Bottom };
            var area = new Grid { Height = High, Children = { bar } };
            TextBlock label = S.Words("", 12, "LvBarInk2"), value = S.Words("", 12, "LvBarInk2");
            label.TextWrapping = TextWrapping.NoWrap;
            foreach (var t in new[] { label, value }) AutomationProperties.SetAccessibilityView(t, AccessibilityView.Raw);   // the column's own name says both
            var words = new StackPanel { Margin = new Thickness(0, 4, 0, 0), Children = { label, value } };
            string key = at[i].Key;
            Col c;
            if (_picks)
            {
                label.HorizontalAlignment = HorizontalAlignment.Center;
                (value.TextAlignment, value.HorizontalAlignment) = (TextAlignment.Center, HorizontalAlignment.Center);
                var b = S.Pressable(new StackPanel { Margin = new Thickness(4, 6, 4, 6), Children = { area, words } }, 8, () => Press(key), on: "LvBarFillOn", onHover: "LvBarFillOn");
                b.VerticalAlignment = VerticalAlignment.Stretch;
                b.KeyDown += (_, e) =>
                {
                    if (e.Key is not (VirtualKey.Left or VirtualKey.Right) || Held(VirtualKey.Control) || e.KeyStatus.IsMenuKeyDown) return;
                    e.Handled = true;
                    To(_cols.FindIndex(x => x.Key == key) + (e.Key == VirtualKey.Left ? -1 : 1));
                };
                AutomationProperties.SetAutomationId(b, "settings.col." + V.Id + "." + key);
                c = new Col { Key = key, Root = b, Button = b, Bar = bar, Label = label, Value = value };
                Grid.SetRowSpan(b, 2);
            }
            else
            {
                // many thin columns: a label takes the room of the ones without a label after it
                int span = 1;
                while (i + span < at.Count && at[i + span].Label.Length == 0 && at[i + span].Value == null) span++;
                bar.Margin = new Thickness(1.5, 0, 1.5, 0);
                words.Margin = new Thickness(1.5, 4, 1.5, 0);
                label.HorizontalAlignment = span == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Left;   // as wide as its words
                if (span == 1) value.TextAlignment = TextAlignment.Center;
                var box = new LauncherGrid(AutomationControlType.Image) { Background = S.B("") , Children = { area } };
                AutomationProperties.SetAutomationId(box, "settings.col." + V.Id + "." + key);
                c = new Col { Key = key, Root = box, Bar = bar, Label = label, Value = value };
                if (at[i].Label.Length > 0 || at[i].Value != null)
                {
                    Grid.SetRow(words, 1); Grid.SetColumn(words, i); Grid.SetColumnSpan(words, span);
                    _line.Children.Add(words);
                }
            }
            _line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(c.Root, i);
            _line.Children.Add(c.Root);
            _cols.Add(c);
        }

        void Pick(string key)
        {
            foreach (var c in _cols) c.Button!.IsChecked = c.Key == V.Value.ToString();   // it moves when the model says so
            if (V.Value.ToString() != key) Change(key);
        }

        /// Pressed: the arrows go on from there. A mouse draws no focus ring; a key pressed on the column keeps the one it has.
        void Press(string key)
        {
            int i = _cols.FindIndex(c => c.Key == key);
            if (i < 0) return;
            var has = _cols[i].Button!.FocusState;
            if (!To(i, has == FocusState.Unfocused ? FocusState.Pointer : has)) Pick(key);
        }

        /// The focus goes to a column and picks it. A control that is no tab stop takes no focus, so it becomes one first, and
        /// the only one.
        bool To(int i, FocusState how = FocusState.Keyboard)
        {
            if (i < 0 || i >= _cols.Count || _cols[i].Button is not { } b) return false;
            bool was = b.IsTabStop;
            b.IsTabStop = true;
            if (!b.Focus(how)) { b.IsTabStop = was; return false; }
            foreach (var c in _cols) if (c.Button is { } o && !ReferenceEquals(o, b)) o.IsTabStop = false;
            Pick(_cols[i].Key);
            return true;
        }

        public override bool Key(VirtualKey k, DependencyObject? focused) => _picks && S.Has(_line) && k switch
        {
            VirtualKey.Home => To(0),
            VirtualKey.End => To(_cols.Count - 1),
            _ => false,
        };
    }
}
