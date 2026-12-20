using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SnapRead.Views
{
    /// <summary>
    /// 지정된 폴더 내 텍스트 파일(.txt) 목록을 검색/필터링하고 선택해 여는 팝업 창.
    /// </summary>
    public partial class FolderLibraryWindow : Window
    {
        private List<LibraryFileItem> _allFiles = new List<LibraryFileItem>();
        private string _folderPath;
        private string _activeFilePath;
        private bool _isUpdatingControls;
        private bool _isForceClosing;

        public event Action<string> FileOpenRequested;
        public event Action SelectFolderRequested;
        public event Action RefreshFolderRequested;
        public event Action<bool> IncludeSubfoldersChanged;

        public FolderLibraryWindow()
        {
            InitializeComponent();
            Closing += (s, e) =>
            {
                if (!_isForceClosing && Owner != null && Owner.IsLoaded && Owner.IsVisible)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
        }

        /// <summary>
        /// 메인 창이 종료될 때 숨김 처리를 우회하고 팝업 창 리소스를 완전히 정리합니다.
        /// </summary>
        public void ForceClose()
        {
            _isForceClosing = true;
            try
            {
                Owner = null;
                Close();
            }
            catch
            {
            }
        }

        /// <summary>
        /// 폴더 경로, 파일 목록, 하위 폴더 옵션 및 현재 읽고 있는 파일 강조 상태를 갱신합니다.
        /// </summary>
        public void UpdateData(string folderPath, List<LibraryFileItem> files, bool includeSubfolders, string activeFilePath)
        {
            _folderPath = folderPath;
            _allFiles = files ?? new List<LibraryFileItem>();
            _activeFilePath = activeFilePath;

            if (!string.IsNullOrEmpty(folderPath))
            {
                string folderName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(folderName))
                    folderName = folderPath;

                FolderNameText.Text = folderName;
                FolderNameText.ToolTip = folderPath;
            }
            else
            {
                FolderNameText.Text = "폴더 미지정";
                FolderNameText.ToolTip = null;
            }

            _isUpdatingControls = true;
            IncludeSubfoldersCheck.IsChecked = includeSubfolders;
            _isUpdatingControls = false;

            ApplyFilter();
        }

        public void RefreshActiveBook(string activeFilePath)
        {
            _activeFilePath = activeFilePath;
            FileListBox.Items.Refresh();
        }

        /// <summary>
        /// 팝업 창을 화면에 표시하고 파일명 필터 입력창에 즉시 포커스를 맞춥니다.
        /// </summary>
        public void ShowAndFocus()
        {
            if (!IsVisible)
            {
                Show();
            }
            Activate();
            FilterBox.Focus();
            FilterBox.SelectAll();
        }

        private void ApplyFilter()
        {
            string filter = (FilterBox.Text ?? string.Empty).Trim();
            IEnumerable<LibraryFileItem> filtered = _allFiles;
            if (!string.IsNullOrEmpty(filter))
            {
                filtered = _allFiles.Where(f =>
                    f.DisplayName != null && f.DisplayName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            var list = filtered.ToList();
            CountText.Text = string.Format("{0}개", list.Count);
            EmptyHintText.Visibility = string.IsNullOrEmpty(_folderPath)
                ? Visibility.Visible
                : (list.Count == 0 ? Visibility.Visible : Visibility.Collapsed);

            if (!string.IsNullOrEmpty(_folderPath) && list.Count == 0)
            {
                EmptyHintText.Text = string.IsNullOrEmpty(filter)
                    ? "이 폴더에 .txt 파일이 없습니다."
                    : "검색 조건에 맞는 파일이 없습니다.";
            }
            else if (string.IsNullOrEmpty(_folderPath))
            {
                EmptyHintText.Text = "[폴더 변경] 버튼으로 소설/텍스트 폴더를 선택하면 파일 목록이 표시됩니다.";
            }

            FileListBox.ItemsSource = list;

            if (!string.IsNullOrEmpty(_activeFilePath))
            {
                var currentItem = list.FirstOrDefault(i =>
                    string.Equals(i.FullPath, _activeFilePath, StringComparison.OrdinalIgnoreCase));
                FileListBox.SelectedItem = currentItem;
                if (currentItem != null)
                {
                    FileListBox.ScrollIntoView(currentItem);
                }
            }
            else
            {
                FileListBox.SelectedItem = null;
            }
        }

        private void OpenSelectedItem()
        {
            var item = FileListBox.SelectedItem as LibraryFileItem;
            if (item == null || !File.Exists(item.FullPath))
                return;

            FileOpenRequested?.Invoke(item.FullPath);
            Hide();
        }

        private void PickFolderButton_Click(object sender, RoutedEventArgs e)
        {
            SelectFolderRequested?.Invoke();
        }

        private void RefreshFolderButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshFolderRequested?.Invoke();
        }

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void IncludeSubfoldersCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingControls)
                return;

            IncludeSubfoldersChanged?.Invoke(IncludeSubfoldersCheck.IsChecked == true);
        }

        private void FileListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            OpenSelectedItem();
        }

        private void FileListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                OpenSelectedItem();
                e.Handled = true;
            }
        }

        private void OpenSelectedButton_Click(object sender, RoutedEventArgs e)
        {
            OpenSelectedItem();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Hide();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Hide();
                e.Handled = true;
            }
        }
    }
}
