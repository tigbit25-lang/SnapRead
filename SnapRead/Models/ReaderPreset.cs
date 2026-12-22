using System.Collections.Generic;
using System.Windows.Media;

namespace SnapRead.Models
{
    /// <summary>
    /// F1~F3 테마 프리셋 모델. 색상, 글꼴, 줄 간격, 여백 설정을 보관합니다.
    /// </summary>
    public class ReaderPreset
    {
        public string Name { get; set; }
        public string FontFamily { get; set; } = "Malgun Gothic";
        public double FontSize { get; set; } = 17.0;
        public double LineHeightRatio { get; set; } = 1.75;
        public string BackgroundHex { get; set; } = "#FFFFFF";
        public string ForegroundHex { get; set; } = "#1F2937";
        public string SecondaryForegroundHex { get; set; } = "#5B6B80";
        public string PanelBackgroundHex { get; set; } = "#F3F8FE";
        public string BorderHex { get; set; } = "#D5E3F3";
        public double PaddingHorizontal { get; set; } = 48.0;
        public double PaddingVertical { get; set; } = 36.0;

        public SolidColorBrush GetBrush(string hex, Color fallback)
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
            catch
            {
                var brush = new SolidColorBrush(fallback);
                brush.Freeze();
                return brush;
            }
        }

        /// <summary>
        /// 이전 버전의 기본 테마(이름과 색상이 모두 그대로인 경우)를 새 밝은 색상으로 교체합니다.
        /// 글꼴·크기·여백과 사용자가 직접 바꾼 색상은 유지하며, 이름이 함께 바뀌므로 한 번만 적용됩니다.
        /// </summary>
        public static bool UpgradeLegacyDefault(ReaderPreset preset, int index)
        {
            if (preset == null)
                return false;

            bool isLegacy =
                (index == 0 && preset.HasPalette("F1 미색 주간", "#F5F1E6", "#2B2620", "#6E655A", "#EAE3D2", "#D6CCB8")) ||
                (index == 2 && preset.HasPalette("F3 고대비 큰글씨", "#0D0D0D", "#FFFFFF", "#B8B8B8", "#1A1A1A", "#3D3D3D"));
            if (!isLegacy)
                return false;

            var updated = CreateDefaults()[index];
            preset.Name = updated.Name;
            preset.BackgroundHex = updated.BackgroundHex;
            preset.ForegroundHex = updated.ForegroundHex;
            preset.SecondaryForegroundHex = updated.SecondaryForegroundHex;
            preset.PanelBackgroundHex = updated.PanelBackgroundHex;
            preset.BorderHex = updated.BorderHex;
            return true;
        }

        private bool HasPalette(string name, string bg, string fg, string subFg, string panel, string border)
        {
            return Name == name &&
                   SameHex(BackgroundHex, bg) && SameHex(ForegroundHex, fg) && SameHex(SecondaryForegroundHex, subFg) &&
                   SameHex(PanelBackgroundHex, panel) && SameHex(BorderHex, border);
        }

        private static bool SameHex(string a, string b)
        {
            return string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);
        }

        public static List<ReaderPreset> CreateDefaults()
        {
            return new List<ReaderPreset>
            {
                new ReaderPreset
                {
                    Name = "F1 밝은 주간",
                    FontFamily = "Malgun Gothic",
                    FontSize = 17.0,
                    LineHeightRatio = 1.75,
                    BackgroundHex = "#FFFFFF",
                    ForegroundHex = "#1F2937",
                    SecondaryForegroundHex = "#5B6B80",
                    PanelBackgroundHex = "#F3F8FE",
                    BorderHex = "#D5E3F3",
                    PaddingHorizontal = 48.0,
                    PaddingVertical = 36.0
                },
                new ReaderPreset
                {
                    Name = "F2 다크 야간",
                    FontFamily = "Malgun Gothic",
                    FontSize = 17.0,
                    LineHeightRatio = 1.75,
                    BackgroundHex = "#1B1D21",
                    ForegroundHex = "#D6D9DF",
                    SecondaryForegroundHex = "#8C93A0",
                    PanelBackgroundHex = "#23262C",
                    BorderHex = "#343942",
                    PaddingHorizontal = 48.0,
                    PaddingVertical = 36.0
                },
                new ReaderPreset
                {
                    Name = "F3 밝은 고대비 큰글씨",
                    FontFamily = "Malgun Gothic",
                    FontSize = 22.0,
                    LineHeightRatio = 1.85,
                    BackgroundHex = "#FFFFFF",
                    ForegroundHex = "#000000",
                    SecondaryForegroundHex = "#404040",
                    PanelBackgroundHex = "#F2F2F2",
                    BorderHex = "#8C8C8C",
                    PaddingHorizontal = 44.0,
                    PaddingVertical = 32.0
                }
            };
        }
    }
}
