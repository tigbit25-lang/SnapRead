using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapRead.Models;
using Forms = System.Windows.Forms;

namespace SnapRead.Views
{
    /// <summary>
    /// F1~F3 프리셋의 배경색, 글자색, 툴바색, 글꼴, 크기, 줄 간격, 여백을 수동으로 편집하고 실시간 미리보기하는 설정 창.
    /// </summary>
    public partial class ThemeSettingsWindow : Window
    {
        private readonly List<ReaderPreset> _presets;
        private readonly List<ReaderPreset> _backupSnapshots;
        private readonly Action<int> _onLiveApply;
        private int _editingIndex;
        private bool _isLoadingUi = true;
        private bool _saved;

        public int SelectedPresetIndex
        {
            get { return _editingIndex; }
        }

        public ThemeSettingsWindow(List<ReaderPreset> presets, int activeIndex, Action<int> onLiveApply)
        {
            InitializeComponent();
            _presets = presets;
            _onLiveApply = onLiveApply;
            _editingIndex = Math.Max(0, Math.Min(presets.Count - 1, activeIndex));
            _backupSnapshots = presets.Select(ClonePreset).ToList();

            LoadFontList();
            LoadPresetSelector();
            LoadPresetIntoUi(_editingIndex);

            Closing += (s, e) =>
            {
                if (!_saved)
                {
                    RestoreBackup();
                    _onLiveApply?.Invoke(activeIndex);
                }
            };
        }

        private void LoadFontList()
        {
            try
            {
                var fontNames = Fonts.SystemFontFamilies
                    .Select(f => f.Source)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                FontFamilyCombo.ItemsSource = fontNames;
            }
            catch
            {
                FontFamilyCombo.ItemsSource = new List<string> { "Malgun Gothic", "Consolas" };
            }
        }

        private void LoadPresetSelector()
        {
            _isLoadingUi = true;
            PresetSelector.Items.Clear();
            for (int i = 0; i < _presets.Count; i++)
            {
                PresetSelector.Items.Add(string.Format("F{0} - {1}", i + 1, _presets[i].Name));
            }
            PresetSelector.SelectedIndex = _editingIndex;
            _isLoadingUi = false;
        }

        private void LoadPresetIntoUi(int index)
        {
            if (index < 0 || index >= _presets.Count)
                return;

            _isLoadingUi = true;
            _editingIndex = index;
            var p = _presets[index];

            BgHexBox.Text = p.BackgroundHex;
            FgHexBox.Text = p.ForegroundHex;
            PanelHexBox.Text = p.PanelBackgroundHex;
            FontFamilyCombo.Text = p.FontFamily;
            FontSizeSlider.Value = Math.Max(10, Math.Min(42, p.FontSize));
            LineHeightSlider.Value = Math.Max(1.2, Math.Min(2.6, p.LineHeightRatio));
            PaddingHSlider.Value = Math.Max(12, Math.Min(120, p.PaddingHorizontal));
            PaddingVSlider.Value = Math.Max(12, Math.Min(80, p.PaddingVertical));

            UpdateValueLabels();
            UpdatePreviewAndSwatches();
            _isLoadingUi = false;
        }

        private void UpdateValueLabels()
        {
            FontSizeValueText.Text = string.Format("{0:F0}pt", FontSizeSlider.Value);
            LineHeightValueText.Text = string.Format("{0:F2}x", LineHeightSlider.Value);
            PaddingHValueText.Text = string.Format("{0:F0}px", PaddingHSlider.Value);
            PaddingVValueText.Text = string.Format("{0:F0}px", PaddingVSlider.Value);
        }

        private void UpdatePreviewAndSwatches()
        {
            var p = _presets[_editingIndex];
            var bg = p.GetBrush(p.BackgroundHex, Colors.Beige);
            var fg = p.GetBrush(p.ForegroundHex, Colors.Black);
            var panel = p.GetBrush(p.PanelBackgroundHex, Colors.LightGray);

            BgColorSwatch.Background = bg;
            FgColorSwatch.Background = fg;
            PanelColorSwatch.Background = panel;

            PreviewBorder.Background = bg;
            PreviewTextBlock.Foreground = fg;
            try
            {
                PreviewTextBlock.FontFamily = new FontFamily(string.IsNullOrWhiteSpace(p.FontFamily) ? "Malgun Gothic" : p.FontFamily);
            }
            catch
            {
                PreviewTextBlock.FontFamily = new FontFamily("Malgun Gothic");
            }
            PreviewTextBlock.FontSize = p.FontSize;
            PreviewTextBlock.LineHeight = Math.Round(p.FontSize * p.LineHeightRatio, 1);
        }

        private void ApplyUiToCurrentPreset()
        {
            if (_isLoadingUi || _presets == null || _editingIndex < 0 || _editingIndex >= _presets.Count)
                return;
            if (BgHexBox == null || FgHexBox == null || PanelHexBox == null || FontFamilyCombo == null)
                return;

            var p = _presets[_editingIndex];

            Color parsed;
            if (TryParseColor(BgHexBox.Text, out parsed))
                p.BackgroundHex = ToHex(parsed);

            if (TryParseColor(FgHexBox.Text, out parsed))
            {
                p.ForegroundHex = ToHex(parsed);
                p.SecondaryForegroundHex = ComputeSecondaryColorHex(parsed, p.BackgroundHex);
            }

            if (TryParseColor(PanelHexBox.Text, out parsed))
            {
                p.PanelBackgroundHex = ToHex(parsed);
                p.BorderHex = ComputeBorderColorHex(parsed);
            }

            string chosenFont = (FontFamilyCombo.SelectedItem as string) ?? FontFamilyCombo.Text;
            if (!string.IsNullOrWhiteSpace(chosenFont))
                p.FontFamily = chosenFont.Trim();

            p.FontSize = FontSizeSlider.Value;
            p.LineHeightRatio = Math.Round(LineHeightSlider.Value, 2);
            p.PaddingHorizontal = PaddingHSlider.Value;
            p.PaddingVertical = PaddingVSlider.Value;

            UpdateValueLabels();
            UpdatePreviewAndSwatches();
            _onLiveApply?.Invoke(_editingIndex);
        }

        private string PickColorDialog(string currentHex)
        {
            using (var dlg = new Forms.ColorDialog())
            {
                dlg.FullOpen = true;
                Color c;
                if (TryParseColor(currentHex, out c))
                {
                    dlg.Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
                }

                if (dlg.ShowDialog() == Forms.DialogResult.OK)
                {
                    return string.Format("#{0:X2}{1:X2}{2:X2}", dlg.Color.R, dlg.Color.G, dlg.Color.B);
                }
            }
            return null;
        }

        private static bool TryParseColor(string hex, out Color color)
        {
            color = Colors.Black;
            if (string.IsNullOrWhiteSpace(hex))
                return false;
            try
            {
                string norm = hex.Trim();
                if (!norm.StartsWith("#"))
                    norm = "#" + norm;
                if (norm.Length != 7 && norm.Length != 9)
                    return false;
                color = (Color)ColorConverter.ConvertFromString(norm);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ToHex(Color c)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        private static string ComputeSecondaryColorHex(Color fg, string bgHex)
        {
            Color bg;
            if (!TryParseColor(bgHex, out bg))
                bg = Colors.White;

            byte r = (byte)((fg.R * 0.65) + (bg.R * 0.35));
            byte g = (byte)((fg.G * 0.65) + (bg.G * 0.35));
            byte b = (byte)((fg.B * 0.65) + (bg.B * 0.35));
            return string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
        }

        private static string ComputeBorderColorHex(Color panel)
        {
            double luma = (0.299 * panel.R) + (0.587 * panel.G) + (0.114 * panel.B);
            int delta = luma > 128 ? -28 : 28;
            byte r = (byte)Math.Max(0, Math.Min(255, panel.R + delta));
            byte g = (byte)Math.Max(0, Math.Min(255, panel.G + delta));
            byte b = (byte)Math.Max(0, Math.Min(255, panel.B + delta));
            return string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b);
        }

        private static ReaderPreset ClonePreset(ReaderPreset src)
        {
            return new ReaderPreset
            {
                Name = src.Name,
                FontFamily = src.FontFamily,
                FontSize = src.FontSize,
                LineHeightRatio = src.LineHeightRatio,
                BackgroundHex = src.BackgroundHex,
                ForegroundHex = src.ForegroundHex,
                SecondaryForegroundHex = src.SecondaryForegroundHex,
                PanelBackgroundHex = src.PanelBackgroundHex,
                BorderHex = src.BorderHex,
                PaddingHorizontal = src.PaddingHorizontal,
                PaddingVertical = src.PaddingVertical
            };
        }

        private void RestoreBackup()
        {
            for (int i = 0; i < _presets.Count && i < _backupSnapshots.Count; i++)
            {
                var b = _backupSnapshots[i];
                var t = _presets[i];
                t.Name = b.Name;
                t.FontFamily = b.FontFamily;
                t.FontSize = b.FontSize;
                t.LineHeightRatio = b.LineHeightRatio;
                t.BackgroundHex = b.BackgroundHex;
                t.ForegroundHex = b.ForegroundHex;
                t.SecondaryForegroundHex = b.SecondaryForegroundHex;
                t.PanelBackgroundHex = b.PanelBackgroundHex;
                t.BorderHex = b.BorderHex;
                t.PaddingHorizontal = b.PaddingHorizontal;
                t.PaddingVertical = b.PaddingVertical;
            }
        }

        // --- Event Handlers ---

        private void PresetSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi || PresetSelector.SelectedIndex < 0)
                return;

            LoadPresetIntoUi(PresetSelector.SelectedIndex);
            _onLiveApply?.Invoke(_editingIndex);
        }

        private void QuickPalette_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null ? btn.Tag as string : null;
            if (string.IsNullOrEmpty(tag))
                return;

            string[] parts = tag.Split('|');
            if (parts.Length < 5)
                return;

            var p = _presets[_editingIndex];
            p.BackgroundHex = parts[0];
            p.ForegroundHex = parts[1];
            p.PanelBackgroundHex = parts[2];
            p.BorderHex = parts[3];
            p.SecondaryForegroundHex = parts[4];

            _isLoadingUi = true;
            BgHexBox.Text = p.BackgroundHex;
            FgHexBox.Text = p.ForegroundHex;
            PanelHexBox.Text = p.PanelBackgroundHex;
            UpdatePreviewAndSwatches();
            _isLoadingUi = false;

            _onLiveApply?.Invoke(_editingIndex);
        }

        private void PickBgColor_Click(object sender, EventArgs e)
        {
            string picked = PickColorDialog(BgHexBox.Text);
            if (!string.IsNullOrEmpty(picked))
            {
                BgHexBox.Text = picked;
                // Automatically nudge panel color subtly from background for clean cohesion
                Color c;
                if (TryParseColor(picked, out c))
                {
                    PanelHexBox.Text = ComputeBorderColorHex(c);
                }
            }
        }

        private void PickFgColor_Click(object sender, EventArgs e)
        {
            string picked = PickColorDialog(FgHexBox.Text);
            if (!string.IsNullOrEmpty(picked))
                FgHexBox.Text = picked;
        }

        private void PickPanelColor_Click(object sender, EventArgs e)
        {
            string picked = PickColorDialog(PanelHexBox.Text);
            if (!string.IsNullOrEmpty(picked))
                PanelHexBox.Text = picked;
        }

        private void ColorHexBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyUiToCurrentPreset();
        }

        private void Typography_Changed(object sender, EventArgs e)
        {
            ApplyUiToCurrentPreset();
        }

        private void ResetDefaultButton_Click(object sender, RoutedEventArgs e)
        {
            var defaults = ReaderPreset.CreateDefaults();
            if (_editingIndex >= 0 && _editingIndex < defaults.Count)
            {
                var d = defaults[_editingIndex];
                var t = _presets[_editingIndex];
                t.Name = d.Name;
                t.FontFamily = d.FontFamily;
                t.FontSize = d.FontSize;
                t.LineHeightRatio = d.LineHeightRatio;
                t.BackgroundHex = d.BackgroundHex;
                t.ForegroundHex = d.ForegroundHex;
                t.SecondaryForegroundHex = d.SecondaryForegroundHex;
                t.PanelBackgroundHex = d.PanelBackgroundHex;
                t.BorderHex = d.BorderHex;
                t.PaddingHorizontal = d.PaddingHorizontal;
                t.PaddingVertical = d.PaddingVertical;

                LoadPresetIntoUi(_editingIndex);
                _onLiveApply?.Invoke(_editingIndex);
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            _saved = true;
            try { DialogResult = true; } catch { }
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            _saved = false;
            try { DialogResult = false; } catch { }
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelButton_Click(sender, e);
                e.Handled = true;
            }
        }
    }
}
