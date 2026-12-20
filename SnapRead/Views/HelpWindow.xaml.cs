using System.Windows;
using System.Windows.Input;

namespace SnapRead.Views
{
    /// <summary>
    /// 프로그램 내장 간단 설명서 및 단축키 안내 창 (Ctrl+H).
    /// </summary>
    public partial class HelpWindow : Window
    {
        public HelpWindow()
        {
            InitializeComponent();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }
    }
}
