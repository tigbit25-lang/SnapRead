using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SnapRead.Core;

namespace SnapRead.Views
{
    /// <summary>
    /// 정규식 목차(Ctrl+T) 및 본문 키워드 고속 검색(Ctrl+F)을 제공하는 보조 도구 창.
    /// </summary>
    public partial class SearchAndTocWindow : Window
    {
        private readonly TocExtractor _tocExtractor = new TocExtractor();
        private FastFileReader _reader;
        private CancellationTokenSource _tocCts;
        private CancellationTokenSource _searchCts;

        private List<TocEntry> _allTocEntries = new List<TocEntry>();
        private List<SearchMatch> _searchMatches = new List<SearchMatch>();
        private string _lastSearchedKeyword = string.Empty;
        private int _currentSearchIndex = -1;
        private bool _isForceClosing;

        public event Action<long> JumpRequested;

        public SearchAndTocWindow()
        {
            InitializeComponent();
            Closing += (s, e) =>
            {
                CancelPendingTasks();
                // Hide instead of permanently closing when user presses X, unless MainWindow is force-closing
                if (!_isForceClosing && Owner != null && Owner.IsLoaded && Owner.IsVisible)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
        }

        public void BindBook(FastFileReader reader)
        {
            CancelPendingTasks();
            _reader = reader;
            _allTocEntries.Clear();
            _searchMatches.Clear();
            _lastSearchedKeyword = string.Empty;
            _currentSearchIndex = -1;

            TocListBox.ItemsSource = null;
            SearchListBox.ItemsSource = null;
            SearchStatusText.Text = "검색어를 입력하고 Enter를 누르세요 (Enter: 다음, Shift+Enter: 이전).";
            TocStatusText.Text = _reader != null ? "목차를 불러올 준비가 되었습니다." : "열린 파일이 없습니다.";

            if (IsVisible && MainTabs.SelectedIndex == 0 && _reader != null)
            {
                StartTocExtraction();
            }
        }

        public void ShowTab(int tabIndex)
        {
            MainTabs.SelectedIndex = tabIndex;
            if (!IsVisible)
            {
                Show();
            }
            Activate();

            if (tabIndex == 0)
            {
                if (_allTocEntries.Count == 0 && _reader != null)
                {
                    StartTocExtraction();
                }
            }
            else if (tabIndex == 1)
            {
                SearchInputBox.Focus();
                SearchInputBox.SelectAll();
            }
        }

        private async void StartTocExtraction()
        {
            if (_reader == null)
            {
                TocStatusText.Text = "열린 파일이 없습니다.";
                return;
            }

            CancelToc();
            _tocCts = new CancellationTokenSource();
            var ct = _tocCts.Token;

            TocStatusText.Text = "목차를 분석하는 중...";
            TocListBox.ItemsSource = null;

            try
            {
                var entries = await _tocExtractor.ExtractAsync(_reader, 5000, ct);
                if (ct.IsCancellationRequested)
                    return;

                _allTocEntries = entries;
                ApplyTocFilter();
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                TocStatusText.Text = "목차 추출 오류: " + ex.Message;
            }
        }

        private void ApplyTocFilter()
        {
            string filter = (TocFilterBox.Text ?? string.Empty).Trim();
            IEnumerable<TocEntry> filtered = _allTocEntries;
            if (!string.IsNullOrEmpty(filter))
            {
                filtered = _allTocEntries.Where(t =>
                    t.Title != null && t.Title.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            var list = filtered.ToList();
            TocListBox.ItemsSource = list;
            TocStatusText.Text = list.Count > 0
                ? string.Format("목차 {0}개 (더블클릭하여 이동)", list.Count)
                : "일치하는 챕터/목차가 없습니다.";
        }

        private async Task ExecuteSearchAsync()
        {
            if (_reader == null)
            {
                SearchStatusText.Text = "열린 파일이 없습니다.";
                return;
            }

            string keyword = (SearchInputBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(keyword))
            {
                SearchStatusText.Text = "검색어를 입력하세요.";
                return;
            }

            CancelSearch();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;

            SearchStatusText.Text = string.Format("'{0}' 검색 중...", keyword);
            SearchListBox.ItemsSource = null;
            _searchMatches.Clear();
            _currentSearchIndex = -1;

            try
            {
                var matches = await _reader.SearchAllAsync(keyword, 2000, ct);
                if (ct.IsCancellationRequested)
                    return;

                _lastSearchedKeyword = keyword;
                _searchMatches = matches;
                SearchListBox.ItemsSource = _searchMatches;

                if (_searchMatches.Count == 0)
                {
                    SearchStatusText.Text = string.Format("'{0}'에 대한 검색 결과가 없습니다.", keyword);
                }
                else
                {
                    SearchStatusText.Text = string.Format("총 {0}건 발견 (Enter: 다음, Shift+Enter: 이전)", _searchMatches.Count);
                    JumpToSearchMatch(0);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                SearchStatusText.Text = "검색 오류: " + ex.Message;
            }
        }

        private void JumpToSearchMatch(int index)
        {
            if (_searchMatches == null || _searchMatches.Count == 0)
                return;

            if (index < 0)
                index = _searchMatches.Count - 1;
            if (index >= _searchMatches.Count)
                index = 0;

            _currentSearchIndex = index;
            SearchListBox.SelectedIndex = index;
            SearchListBox.ScrollIntoView(_searchMatches[index]);
            SearchStatusText.Text = string.Format("{0} / {1} 건", index + 1, _searchMatches.Count);
            JumpRequested?.Invoke(_searchMatches[index].ByteOffset);
        }

        private void RefreshTocButton_Click(object sender, RoutedEventArgs e)
        {
            StartTocExtraction();
        }

        private void TocFilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyTocFilter();
        }

        private void TocListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var entry = TocListBox.SelectedItem as TocEntry;
            if (entry != null)
            {
                JumpRequested?.Invoke(entry.ByteOffset);
            }
        }

        private void TocListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                var entry = TocListBox.SelectedItem as TocEntry;
                if (entry != null)
                {
                    JumpRequested?.Invoke(entry.ByteOffset);
                    e.Handled = true;
                }
            }
        }

        private async void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            await ExecuteSearchAsync();
        }

        private async void SearchInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string keyword = (SearchInputBox.Text ?? string.Empty).Trim();
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

                if (!string.Equals(keyword, _lastSearchedKeyword, StringComparison.Ordinal) || _searchMatches.Count == 0)
                {
                    await ExecuteSearchAsync();
                }
                else
                {
                    JumpToSearchMatch(shift ? _currentSearchIndex - 1 : _currentSearchIndex + 1);
                }
            }
        }

        private void NextMatchButton_Click(object sender, RoutedEventArgs e)
        {
            JumpToSearchMatch(_currentSearchIndex + 1);
        }

        private void PrevMatchButton_Click(object sender, RoutedEventArgs e)
        {
            JumpToSearchMatch(_currentSearchIndex - 1);
        }

        private void SearchListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var match = SearchListBox.SelectedItem as SearchMatch;
            if (match != null)
            {
                _currentSearchIndex = SearchListBox.SelectedIndex;
                JumpRequested?.Invoke(match.ByteOffset);
            }
        }

        private void SearchListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SearchListBox.SelectedIndex >= 0)
            {
                _currentSearchIndex = SearchListBox.SelectedIndex;
            }
        }

        private void SearchListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                var match = SearchListBox.SelectedItem as SearchMatch;
                if (match != null)
                {
                    JumpRequested?.Invoke(match.ByteOffset);
                    e.Handled = true;
                }
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Hide();
                e.Handled = true;
            }
        }

        public void ForceClose()
        {
            _isForceClosing = true;
            CancelPendingTasks();
            try
            {
                Owner = null;
                Close();
            }
            catch
            {
            }
        }

        private void CancelPendingTasks()
        {
            CancelToc();
            CancelSearch();
        }

        private void CancelToc()
        {
            if (_tocCts != null)
            {
                _tocCts.Cancel();
                _tocCts.Dispose();
                _tocCts = null;
            }
        }

        private void CancelSearch()
        {
            if (_searchCts != null)
            {
                _searchCts.Cancel();
                _searchCts.Dispose();
                _searchCts = null;
            }
        }
    }
}
