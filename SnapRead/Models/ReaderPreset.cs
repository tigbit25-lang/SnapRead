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
        public string BackgroundHex { get; set; } = "#F5F1E6";
        public string ForegroundHex { get; set; } = "#2B2620";
        public string SecondaryForegroundHex { get; set; } = "#6E655A";
        public string PanelBackgroundHex { get; set; } = "#EAE3D2";
        public string BorderHex { get; set; } = "#D6CCB8";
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

        public static List<ReaderPreset> CreateDefaults()
        {
            return new List<ReaderPreset>
            {
                new ReaderPreset
                {
                    Name = "F1 미색 주간",
                    FontFamily = "Malgun Gothic",
                    FontSize = 17.0,
                    LineHeightRatio = 1.75,
                    BackgroundHex = "#F5F1E6",
                    ForegroundHex = "#2B2620",
                    SecondaryForegroundHex = "#6E655A",
                    PanelBackgroundHex = "#EAE3D2",
                    BorderHex = "#D6CCB8",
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
                    Name = "F3 고대비 큰글씨",
                    FontFamily = "Malgun Gothic",
                    FontSize = 22.0,
                    LineHeightRatio = 1.85,
                    BackgroundHex = "#0D0D0D",
                    ForegroundHex = "#FFFFFF",
                    SecondaryForegroundHex = "#B8B8B8",
                    PanelBackgroundHex = "#1A1A1A",
                    BorderHex = "#3D3D3D",
                    PaddingHorizontal = 44.0,
                    PaddingVertical = 32.0
                }
            };
        }
    }
}
