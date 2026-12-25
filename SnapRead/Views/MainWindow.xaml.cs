using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SnapRead.Core;
using SnapRead.Models;
using Forms = System.Windows.Forms;

namespace SnapRead.Views
{
    public sealed class LibraryFileItem
    {
        public string FullPath { get; set; }
        public string DisplayName { get; set; }
        public string SizeText { get; set; }
        public string ProgressText { get; set; }
        public FontWeight TitleWeight { get; set; }
    }

    /// <summary>
    /// 메인 독서 창. 좌측 폴더 목록, 멀티 탭 바, 1단/2단 독서 캔버스, 단축키 및 자동 상태 저장을 총괄합니다.
    /// </summary>
    public partial class MainWindow : Window
    {
        private const double AutoTwoColumnThreshold = 1000.0;
        private const double TwoColumnGutterWidth = 56.0;

        private readonly LocalStorageManager _storage;
        private readonly PageEngine _pageEngine;
        private readonly DispatcherTimer _resizeDebounceTimer;
        private readonly DispatcherTimer _autoSaveTimer;
        private readonly DispatcherTimer _toastTimer;
        private readonly string _initialFilePath;

        private readonly ObservableCollection<BookTabSession> _tabs = new ObservableCollection<BookTabSession>();
        private BookTabSession _activeTab;
        private CancellationTokenSource _pageMapCts;
        private CancellationTokenSource _prefetchCts;
        private CancellationTokenSource _memoryLoadCts;
        private SearchAndTocWindow _toolWindow;
        private FolderLibraryWindow _libraryWindow;

        private List<LibraryFileItem> _allLibraryFiles = new List<LibraryFileItem>();
        private string _libraryFolderPath;
        private bool _includeSubfolders;

        private int _activePresetIndex;
        private string _columnMode = "Auto"; // Auto, Single, Double
        private bool _isFullscreen;
        private WindowState _prevWindowState = WindowState.Normal;
        private WindowStyle _prevWindowStyle = WindowStyle.SingleBorderWindow;
        private ResizeMode _prevResizeMode = ResizeMode.CanResize;
        private bool _isUpdatingSlider;
        private bool _isDraggingSlider;
        private bool _isInitialized;
        private bool? _lastAppliedTwoColumn;

        // Convenience accessors for the currently active tab
        private FastFileReader ActiveReader
        {
            get { return _activeTab != null ? _activeTab.Reader : null; }
        }

        private BookRecord ActiveBook
        {
            get { return _activeTab != null ? _activeTab.Record : null; }
        }

        private long ActiveAnchorOffset
        {
            get { return _activeTab != null ? _activeTab.AnchorOffset : 0L; }
            set
            {
                if (_activeTab != null)
                    _activeTab.AnchorOffset = value;
            }
        }

        private PageSpread ActiveSpread
        {
            get { return _activeTab != null ? _activeTab.CurrentSpread : null; }
            set
            {
                if (_activeTab != null)
                    _activeTab.CurrentSpread = value;
            }
        }

        private PageMapResult ActivePageMap
        {
            get { return _activeTab != null ? _activeTab.CurrentPageMap : null; }
            set
            {
                if (_activeTab != null)
                    _activeTab.CurrentPageMap = value;
            }
        }

        public MainWindow(string initialFilePath = null)
        {
            InitializeComponent();
            _initialFilePath = initialFilePath;
            _storage = new LocalStorageManager();
            _pageEngine = new PageEngine();
            TabStripItemsControl.ItemsSource = _tabs;

            _resizeDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };
            _resizeDebounceTimer.Tick += (s, e) =>
            {
                _resizeDebounceTimer.Stop();
                if (ActiveReader != null)
                {
                    RenderCurrentSpread(rebuildPageMap: true);
                }
            };

            _autoSaveTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _autoSaveTimer.Tick += (s, e) =>
            {
                _autoSaveTimer.Stop();
                SaveCurrentState();
            };

            _toastTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2.2)
            };
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer.Stop();
                ToastStatusText.Text = string.Empty;
            };

            RestoreWindowAndPreferences();
        }

        private void RestoreWindowAndPreferences()
        {
            var ws = _storage.History.WindowState;
            if (ws.Width >= MinWidth && ws.Width <= SystemParameters.VirtualScreenWidth)
                Width = ws.Width;
            if (ws.Height >= MinHeight && ws.Height <= SystemParameters.VirtualScreenHeight)
                Height = ws.Height;

            if (ws.Left >= SystemParameters.VirtualScreenLeft - 50 &&
                ws.Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100)
            {
                Left = ws.Left;
            }
            if (ws.Top >= SystemParameters.VirtualScreenTop - 50 &&
                ws.Top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
            {
                Top = ws.Top;
            }

            if (ws.IsMaximized)
            {
                WindowState = WindowState.Maximized;
            }

            _activePresetIndex = Math.Max(0, Math.Min(_storage.Presets.Count - 1, ws.ActivePresetIndex));
            _columnMode = string.IsNullOrEmpty(ws.ColumnMode) ? "Auto" : ws.ColumnMode;
            _libraryFolderPath = ws.LibraryFolderPath;
            _includeSubfolders = ws.IncludeSubfolders;

            CompressBlankLinesCheck.IsChecked = ws.CompressBlankLines;
            AutoIndentCheck.IsChecked = ws.AutoIndentParagraphs;
            LoadInMemoryCheck.IsChecked = ws.LoadFileInMemory;

            ApplyPreset(_activePresetIndex, rerender: false);
            UpdateColumnModeButtonLabel();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // 탭 복원이 완료되기 전에 SizeChanged/LocationChanged로 미완성 상태가 자동 저장되지 않도록 복원 후 초기화 플래그 활성화
            var ws = _storage.History.WindowState;
            if (ws.OpenTabPaths != null && ws.OpenTabPaths.Count > 0)
            {
                foreach (string tabPath in ws.OpenTabPaths)
                {
                    if (!string.IsNullOrEmpty(tabPath) && File.Exists(tabPath))
                    {
                        OpenBookInTab(tabPath, activate: false, saveState: false);
                    }
                }

                if (_tabs.Count > 0)
                {
                    // 앞쪽 탭 파일이 삭제되어 인덱스가 밀리더라도 마지막으로 보던 파일 경로를 우선 매칭해 복원
                    BookTabSession targetTab = null;
                    if (!string.IsNullOrEmpty(ws.LastOpenedFilePath))
                    {
                        targetTab = _tabs.FirstOrDefault(t =>
                            string.Equals(t.FilePath, ws.LastOpenedFilePath, StringComparison.OrdinalIgnoreCase));
                    }
                    if (targetTab == null)
                    {
                        int idx = Math.Max(0, Math.Min(_tabs.Count - 1, ws.ActiveTabIndex));
                        targetTab = _tabs[idx];
                    }
                    ActivateTab(targetTab, saveState: false);
                }
            }

            // If launched with a file argument, open it as active tab
            if (!string.IsNullOrEmpty(_initialFilePath) && File.Exists(_initialFilePath))
            {
                OpenBookInTab(_initialFilePath, activate: true, saveState: true);
                _isInitialized = true;
                return;
            }

            // Fallback to single last-opened book if no tabs were restored
            if (_tabs.Count == 0)
            {
                string pathToReopen = null;
                if (!string.IsNullOrEmpty(ws.LastOpenedBookId))
                {
                    var lastRecord = _storage.FindBook(ws.LastOpenedBookId);
                    if (lastRecord != null && !string.IsNullOrEmpty(lastRecord.LastKnownPath) && File.Exists(lastRecord.LastKnownPath))
                    {
                        pathToReopen = lastRecord.LastKnownPath;
                    }
                }
                if (string.IsNullOrEmpty(pathToReopen) && !string.IsNullOrEmpty(ws.LastOpenedFilePath) && File.Exists(ws.LastOpenedFilePath))
                {
                    pathToReopen = ws.LastOpenedFilePath;
                }

                if (!string.IsNullOrEmpty(pathToReopen))
                {
                    OpenBookInTab(pathToReopen, activate: true, saveState: false);
                }
            }

            _isInitialized = true;

            if (LoadInMemoryCheck.IsChecked == true && _tabs.Count > 0)
            {
                var orderedTabs = _tabs.OrderByDescending(t => t == _activeTab).ToList();
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (LoadInMemoryCheck.IsChecked == true)
                    {
                        StartBackgroundMemoryLoad(orderedTabs, showToastOnComplete: false);
                    }
                }));
            }
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_isInitialized || WindowState == WindowState.Minimized)
                return;

            ScheduleAutoSave();
            if (ActiveReader != null)
            {
                _resizeDebounceTimer.Stop();
                _resizeDebounceTimer.Start();
            }
        }

        private void ReadingContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_isInitialized || WindowState == WindowState.Minimized || ActiveReader == null)
                return;

            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Start();
        }

        private void Window_LocationChanged(object sender, EventArgs e)
        {
            if (_isInitialized)
            {
                ScheduleAutoSave();
            }
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (_isInitialized && !_isFullscreen)
            {
                ScheduleAutoSave();
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try { _resizeDebounceTimer.Stop(); } catch { }
            try { _autoSaveTimer.Stop(); } catch { }
            try { _toastTimer.Stop(); } catch { }
            CancelPageMap();
            CancelPrefetch();
            CancelMemoryLoad();

            try
            {
                SaveCurrentState();
            }
            catch (Exception ex)
            {
                App.LogException("SaveOnClose", ex);
            }

            try
            {
                if (_toolWindow != null)
                {
                    _toolWindow.ForceClose();
                    _toolWindow = null;
                }
                if (_libraryWindow != null)
                {
                    _libraryWindow.ForceClose();
                    _libraryWindow = null;
                }
            }
            catch (Exception ex)
            {
                App.LogException("CloseToolWindow", ex);
            }

            try
            {
                CancelPageMap();
            CancelPrefetch();
            CancelMemoryLoad();
            }
            catch { }

            foreach (var tab in _tabs.ToList())
            {
                try { tab.Dispose(); } catch { }
            }
            _tabs.Clear();
            _activeTab = null;
        }

        // --- Multi-Tab Management ---

        private void OpenBookInTab(string filePath, bool activate = true, bool saveState = true)
        {
            try
            {
                string fullPath = Path.GetFullPath(filePath);

                // If already open in a tab, switch to it
                var existingTab = _tabs.FirstOrDefault(t =>
                    string.Equals(t.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
                if (existingTab != null)
                {
                    if (activate)
                    {
                        ActivateTab(existingTab, saveState: saveState);
                    }
                    return;
                }

                FastFileReader reader = null;
                BookTabSession session = null;
                try
                {
                    // 최초 실행/열기 속도에 지장이 없도록 MMF로 즉시 열고, 메모리 로드는 백그라운드에서 비동기 수행
                    reader = new FastFileReader(fullPath, null, loadInMemory: false);
                    var existingRecord = _storage.FindBook(reader.BookId) ?? _storage.FindBookByPath(fullPath);
                    if (existingRecord != null && (existingRecord.EncodingCodePage == FastFileReader.CodePageUtf8 || existingRecord.EncodingCodePage == FastFileReader.CodePageCp949))
                    {
                        reader.SetEncoding(existingRecord.EncodingCodePage);
                    }

                    var bookRecord = _storage.GetOrCreateBook(reader);
                    long startOffset = reader.AlignOffsetForward(bookRecord.AnchorOffset);
                    if (startOffset >= reader.TotalBytes)
                    {
                        startOffset = reader.ContentStartOffset;
                    }

                    session = new BookTabSession(reader, bookRecord, startOffset);
                    _tabs.Add(session);
                }
                catch
                {
                    if (reader != null)
                        reader.Dispose();
                    throw;
                }
                UpdateTabStripVisibility();
                ApplyTabStripTheme();

                if (activate)
                {
                    ActivateTab(session, saveState: saveState);
                    ShowToast(string.Format("{0} ({1})", reader.FileName, reader.EncodingDisplayName));
                }

                if (_isInitialized && LoadInMemoryCheck.IsChecked == true)
                {
                    StartBackgroundMemoryLoad(new List<BookTabSession> { session }, showToastOnComplete: false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("파일을 여는 중 오류가 발생했습니다:\n" + ex.Message, "열기 실패", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ActivateTab(BookTabSession tab, bool saveState = true)
        {
            if (tab == null)
                return;

            // Persist outgoing tab's current position before switching
            if (_activeTab != null && _activeTab != tab && _activeTab.Reader != null && _activeTab.Record != null)
            {
                _storage.UpdateBookProgress(_activeTab.Record, _activeTab.AnchorOffset, _activeTab.Reader.EncodingCodePage);
            }

            CancelPageMap();
            CancelPrefetch();
            CancelMemoryLoad();

            foreach (var t in _tabs)
            {
                t.IsActive = (t == tab);
            }

            _activeTab = tab;
            ApplyTabStripTheme();
            UpdateTabStripVisibility();

            WelcomePanel.Visibility = Visibility.Collapsed;
            Title = tab.Title + " - SnapRead";
            BookTitleStatus.Text = tab.Title;
            EncodingToggleButton.Content = "인코딩: " + tab.Reader.EncodingDisplayName;

            if (_toolWindow != null)
            {
                _toolWindow.BindBook(tab.Reader);
            }

            RenderCurrentSpread(rebuildPageMap: true);
            RefreshLibraryCurrentBookProgress();
            SyncLibraryWindow();

            if (saveState)
            {
                SaveCurrentState();
            }
        }

        private void CloseTab(BookTabSession tab)
        {
            if (tab == null)
                return;

            int idx = _tabs.IndexOf(tab);
            if (idx < 0)
                return;

            bool wasActive = (tab == _activeTab);
            if (tab.Reader != null && tab.Record != null)
            {
                _storage.UpdateBookProgress(tab.Record, tab.AnchorOffset, tab.Reader.EncodingCodePage);
            }

            _tabs.RemoveAt(idx);
            tab.Dispose();

            if (_tabs.Count == 0)
            {
                CancelPageMap();
            CancelPrefetch();
            CancelMemoryLoad();
                _activeTab = null;
                LeftTextBlock.Text = string.Empty;
                RightTextBlock.Text = string.Empty;
                WelcomePanel.Visibility = Visibility.Visible;
                Title = "SnapRead";
                BookTitleStatus.Text = "파일 없음";
                PageProgressStatus.Text = "0 / 0 (0.0%)";
                _isUpdatingSlider = true;
                ProgressSlider.Value = 0;
                _isUpdatingSlider = false;
                if (_toolWindow != null)
                {
                    _toolWindow.BindBook(null);
                }
                UpdateTabStripVisibility();
                SyncLibraryWindow();
                SaveCurrentState();
                return;
            }

            UpdateTabStripVisibility();

            if (wasActive)
            {
                int nextIdx = Math.Min(idx, _tabs.Count - 1);
                ActivateTab(_tabs[nextIdx], saveState: true);
            }
            else
            {
                SaveCurrentState();
            }
        }

        private void CloseOtherTabs(BookTabSession keepTab)
        {
            if (keepTab == null)
                return;

            var toClose = _tabs.Where(t => t != keepTab).ToList();
            foreach (var t in toClose)
            {
                if (t.Reader != null && t.Record != null)
                {
                    _storage.UpdateBookProgress(t.Record, t.AnchorOffset, t.Reader.EncodingCodePage);
                }
                _tabs.Remove(t);
                t.Dispose();
            }

            ActivateTab(keepTab, saveState: true);
        }

        private void CloseAllTabs()
        {
            var all = _tabs.ToList();
            foreach (var t in all)
            {
                CloseTab(t);
            }
        }

        private void CycleTab(int delta)
        {
            if (_tabs.Count <= 1 || _activeTab == null)
                return;

            int idx = _tabs.IndexOf(_activeTab);
            int next = (idx + delta + _tabs.Count) % _tabs.Count;
            ActivateTab(_tabs[next], saveState: true);
        }

        /// <summary>
        /// 탭 바 표시 여부를 갱신하고, 표시 상태가 바뀐 경우 즉시 레이아웃을 반영해 첫 조판 높이가 어긋나지 않게 합니다.
        /// </summary>
        private void UpdateTabStripVisibility()
        {
            var target = (!_isFullscreen && _tabs.Count > 0)
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (TabStripBorder.Visibility != target)
            {
                TabStripBorder.Visibility = target;
                if (_isInitialized && IsLoaded)
                {
                    ContentBodyGrid.UpdateLayout();
                }
            }
        }

        private void ApplyTabStripTheme()
        {
            var preset = _storage.Presets[_activePresetIndex];
            var activeBg = preset.GetBrush(preset.BackgroundHex, Colors.Beige);
            var inactiveBg = Brushes.Transparent;
            var activeFg = preset.GetBrush(preset.ForegroundHex, Colors.Black);
            var inactiveFg = preset.GetBrush(preset.SecondaryForegroundHex, Colors.Gray);
            var panelBg = preset.GetBrush(preset.PanelBackgroundHex, Colors.LightGray);
            var borderBrush = preset.GetBrush(preset.BorderHex, Colors.DarkGray);

            TabStripBorder.Background = panelBg;
            TabStripBorder.BorderBrush = borderBrush;

            foreach (var tab in _tabs)
            {
                tab.UpdateTheme(activeBg, inactiveBg, activeFg, inactiveFg, borderBrush);
            }
        }

        // --- Library Folder & File List ---

        private void SelectLibraryFolder()
        {
            try
            {
                using (var dlg = new Forms.FolderBrowserDialog())
                {
                    dlg.Description = "텍스트 파일(.txt)이 있는 폴더를 선택하세요.";
                    dlg.ShowNewFolderButton = false;
                    if (!string.IsNullOrEmpty(_libraryFolderPath) && Directory.Exists(_libraryFolderPath))
                    {
                        dlg.SelectedPath = _libraryFolderPath;
                    }

                    if (dlg.ShowDialog() == Forms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                    {
                        LoadLibraryFolder(dlg.SelectedPath, saveState: true);
                        OpenLibraryWindow();
                    }
                }
            }
            catch (Exception ex)
            {
                App.LogException("SelectLibraryFolder", ex);
                ShowToast("폴더 선택 오류: " + ex.Message);
            }
        }

        /// <summary>
        /// 지정 폴더의 텍스트 파일을 스캔하고 O(1) 히스토리 사전 조회를 통해 각 파일의 독서 진행률을 매핑합니다.
        /// </summary>
        private void LoadLibraryFolder(string folderPath, bool saveState)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return;

            _libraryFolderPath = folderPath;
            string folderName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(folderName))
                folderName = folderPath;

            var items = new List<LibraryFileItem>();
            try
            {
                var option = _includeSubfolders
                    ? SearchOption.AllDirectories
                    : SearchOption.TopDirectoryOnly;

                var files = EnumerateTextFilesSafe(folderPath, option)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase);

                var historyByPath = _storage.GetBooksByPathSnapshot();
                string currentPath = ActiveReader != null ? ActiveReader.FilePath : null;

                foreach (string file in files)
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        string relName = option == SearchOption.AllDirectories && file.StartsWith(folderPath, StringComparison.OrdinalIgnoreCase)
                            ? file.Substring(folderPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            : fi.Name;

                        BookRecord rec;
                        historyByPath.TryGetValue(fi.FullName, out rec);
                        string progress = string.Empty;
                        if (rec != null && rec.TotalBytes > 0)
                        {
                            double pct = Math.Min(100.0, Math.Max(0.0, rec.AnchorOffset * 100.0 / rec.TotalBytes));
                            progress = pct.ToString("F1") + "%";
                        }

                        bool isCurrent = !string.IsNullOrEmpty(currentPath) &&
                            string.Equals(currentPath, fi.FullName, StringComparison.OrdinalIgnoreCase);

                        items.Add(new LibraryFileItem
                        {
                            FullPath = fi.FullName,
                            DisplayName = relName,
                            SizeText = FormatFileSize(fi.Length),
                            ProgressText = progress,
                            TitleWeight = isCurrent ? FontWeights.Bold : FontWeights.Normal
                        });
                    }
                    catch
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                ShowToast("폴더 스캔 오류: " + ex.Message);
            }

            _allLibraryFiles = items;
            SyncLibraryWindow();

            if (saveState)
            {
                SaveCurrentState();
                ShowToast(string.Format("폴더 지정됨: {0} ({1}개)", folderName, items.Count));
            }
        }

        private static IEnumerable<string> EnumerateTextFilesSafe(string root, SearchOption option)
        {
            var results = new List<string>();
            var stack = new Stack<string>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                string current = stack.Pop();
                try
                {
                    foreach (string file in Directory.GetFiles(current, "*.txt"))
                    {
                        results.Add(file);
                    }
                }
                catch
                {
                }

                if (option == SearchOption.AllDirectories)
                {
                    try
                    {
                        foreach (string sub in Directory.GetDirectories(current))
                        {
                            stack.Push(sub);
                        }
                    }
                    catch
                    {
                    }
                }
            }

            return results;
        }

        private void EnsureLibraryWindow()
        {
            if (_libraryWindow != null)
                return;

            _libraryWindow = new FolderLibraryWindow
            {
                Owner = this
            };
            _libraryWindow.FileOpenRequested += filePath =>
            {
                if (File.Exists(filePath))
                {
                    if (ActiveReader == null || !string.Equals(ActiveReader.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                    {
                        OpenBookInTab(filePath, activate: true, saveState: true);
                    }
                }
            };
            _libraryWindow.SelectFolderRequested += SelectLibraryFolder;
            _libraryWindow.RefreshFolderRequested += () =>
            {
                if (!string.IsNullOrEmpty(_libraryFolderPath) && Directory.Exists(_libraryFolderPath))
                {
                    LoadLibraryFolder(_libraryFolderPath, saveState: false);
                    ShowToast("폴더 목록 새로고침 완료");
                }
                else
                {
                    SelectLibraryFolder();
                }
            };
            _libraryWindow.IncludeSubfoldersChanged += includeSub =>
            {
                _includeSubfolders = includeSub;
                SaveCurrentState();
                if (!string.IsNullOrEmpty(_libraryFolderPath) && Directory.Exists(_libraryFolderPath))
                {
                    LoadLibraryFolder(_libraryFolderPath, saveState: false);
                }
            };
        }

        private void SyncLibraryWindow()
        {
            if (_libraryWindow == null)
                return;

            string activePath = ActiveReader != null ? ActiveReader.FilePath : null;
            _libraryWindow.UpdateData(_libraryFolderPath, _allLibraryFiles, _includeSubfolders, activePath);
        }

        private void OpenLibraryWindow()
        {
            EnsureLibraryWindow();
            if (_allLibraryFiles.Count == 0 && !string.IsNullOrEmpty(_libraryFolderPath) && Directory.Exists(_libraryFolderPath))
            {
                LoadLibraryFolder(_libraryFolderPath, saveState: false);
            }
            else
            {
                SyncLibraryWindow();
            }
            _libraryWindow.ShowAndFocus();
        }

        private void ToggleLibraryWindow()
        {
            if (_libraryWindow != null && _libraryWindow.IsVisible)
            {
                _libraryWindow.Hide();
            }
            else
            {
                OpenLibraryWindow();
            }
        }

        private void RefreshLibraryCurrentBookProgress()
        {
            if (_allLibraryFiles == null || _allLibraryFiles.Count == 0 || ActiveReader == null)
                return;

            string currentPath = ActiveReader.FilePath;
            double pct = ActiveReader.TotalBytes > 0
                ? Math.Min(100.0, Math.Max(0.0, ActiveAnchorOffset * 100.0 / ActiveReader.TotalBytes))
                : 0.0;

            bool changed = false;
            foreach (var item in _allLibraryFiles)
            {
                bool isCurrent = string.Equals(item.FullPath, currentPath, StringComparison.OrdinalIgnoreCase);
                FontWeight targetWeight = isCurrent ? FontWeights.Bold : FontWeights.Normal;
                if (item.TitleWeight != targetWeight)
                {
                    item.TitleWeight = targetWeight;
                    changed = true;
                }
                if (isCurrent)
                {
                    string pctText = pct.ToString("F1") + "%";
                    if (item.ProgressText != pctText)
                    {
                        item.ProgressText = pctText;
                        changed = true;
                    }
                }
            }

            if (changed && _libraryWindow != null && _libraryWindow.IsVisible)
            {
                _libraryWindow.RefreshActiveBook(currentPath);
            }
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes >= 1048576L)
                return (bytes / 1048576.0).ToString("F1") + " MB";
            if (bytes >= 1024L)
                return (bytes / 1024.0).ToString("F0") + " KB";
            return bytes + " B";
        }

        // --- Rendering & Pagination ---

        private bool ShouldUseTwoColumn()
        {
            if (_columnMode == "Double")
                return true;
            if (_columnMode == "Single")
                return false;

            double availableWidth = ReadingContainer.ActualWidth > 0 ? ReadingContainer.ActualWidth : ActualWidth;
            return availableWidth >= AutoTwoColumnThreshold;
        }

        private PageLayoutSettings BuildLayoutSettings()
        {
            var preset = _storage.Presets[_activePresetIndex];
            bool isTwoCol = ShouldUseTwoColumn();

            double hostWidth = ReadingHostGrid.ActualWidth;
            double hostHeight = ReadingHostGrid.ActualHeight;
            if (hostWidth <= 100)
                hostWidth = Math.Max(300, ActualWidth - (preset.PaddingHorizontal * 2) - 16);
            if (hostHeight <= 100)
                hostHeight = Math.Max(200, ActualHeight - (preset.PaddingVertical * 2) - 140);

            double colWidth = isTwoCol ? Math.Max(160, (hostWidth - TwoColumnGutterWidth) / 2.0) : Math.Max(160, hostWidth);
            double lineHeight = Math.Round(preset.FontSize * preset.LineHeightRatio, 1);

            double pixelsPerDip = 1.0;
            try
            {
                pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            }
            catch
            {
            }

            return new PageLayoutSettings
            {
                ColumnWidth = colWidth,
                ColumnHeight = hostHeight,
                FontFamilyName = preset.FontFamily,
                FontSize = preset.FontSize,
                LineHeight = lineHeight,
                PixelsPerDip = pixelsPerDip,
                IsTwoColumn = isTwoCol,
                CompressBlankLines = CompressBlankLinesCheck.IsChecked == true,
                AutoIndentParagraphs = AutoIndentCheck.IsChecked == true
            };
        }

        /// <summary>
        /// 현재 AnchorOffset의 1단/2단 스프레드를 캐시 우선으로 화면에 렌더링하고 주변 페이지 백그라운드 프리페치를 예약합니다.
        /// </summary>
        private void RenderCurrentSpread(bool rebuildPageMap)
        {
            if (ActiveReader == null || WindowState == WindowState.Minimized)
                return;

            var settings = BuildLayoutSettings();

            // 1단/2단 모드가 실제로 바뀐 경우에만 Grid ColumnDefinition을 수정해 불필요한 WPF Measure/Arrange 방지
            if (_lastAppliedTwoColumn != settings.IsTwoColumn)
            {
                _lastAppliedTwoColumn = settings.IsTwoColumn;
                if (settings.IsTwoColumn)
                {
                    LeftColumnDef.Width = new GridLength(1, GridUnitType.Star);
                    DividerColumnDef.Width = new GridLength(TwoColumnGutterWidth);
                    RightColumnDef.Width = new GridLength(1, GridUnitType.Star);
                    CenterSpineDivider.Visibility = Visibility.Visible;
                    RightTextBlock.Visibility = Visibility.Visible;
                }
                else
                {
                    LeftColumnDef.Width = new GridLength(1, GridUnitType.Star);
                    DividerColumnDef.Width = new GridLength(0);
                    RightColumnDef.Width = new GridLength(0);
                    CenterSpineDivider.Visibility = Visibility.Collapsed;
                    RightTextBlock.Visibility = Visibility.Collapsed;
                }
            }

            string layoutKey = settings.GetCacheKey(ActiveReader.EncodingCodePage);
            PageSpread spread;
            try
            {
                if (_activeTab == null || !_activeTab.PageCache.TryGetSpread(ActiveAnchorOffset, layoutKey, out spread))
                {
                    spread = _pageEngine.CalculateSpread(ActiveReader, ActiveAnchorOffset, settings);
                    if (_activeTab != null)
                    {
                        _activeTab.PageCache.StoreSpread(spread, layoutKey);
                    }
                }
            }
            catch (Exception ex)
            {
                App.LogException("RenderCurrentSpread", ex);
                ShowToast("페이지 렌더링 오류: " + ex.Message);
                return;
            }
            ActiveSpread = spread;
            ActiveAnchorOffset = ActiveSpread.AnchorOffset;

            string leftText = ActiveSpread.LeftPage != null ? ActiveSpread.LeftPage.DisplayText : string.Empty;
            string rightText = ActiveSpread.RightPage != null ? ActiveSpread.RightPage.DisplayText : string.Empty;

            if (!string.Equals(LeftTextBlock.Text, leftText, StringComparison.Ordinal))
                LeftTextBlock.Text = leftText;
            if (!string.Equals(RightTextBlock.Text, rightText, StringComparison.Ordinal))
                RightTextBlock.Text = rightText;

            if (ActiveBook != null)
            {
                _storage.UpdateBookProgress(ActiveBook, ActiveAnchorOffset, ActiveReader.EncodingCodePage);
            }

            UpdateProgressDisplay();
            RefreshLibraryCurrentBookProgress();
            ScheduleAutoSave();

            if (rebuildPageMap)
            {
                StartBackgroundPageMap(settings);
            }

            // 슬라이더를 빠르게 드래그하는 도중에는 불필요한 백그라운드 스레드 생성을 억제
            if (!_isDraggingSlider)
            {
                StartBackgroundPrefetch(_activeTab, ActiveSpread, settings, layoutKey);
            }
        }

        /// <summary>
        /// 백그라운드 스레드에서 앞으로 최대 3페이지, 뒤로 최대 2페이지를 선행 계산해 연속 페이지 넘김 시 지연(0ms)을 보장합니다.
        /// </summary>
        private void StartBackgroundPrefetch(BookTabSession tab, PageSpread currentSpread, PageLayoutSettings settings, string layoutKey)
        {
            if (tab == null || tab.Reader == null || currentSpread == null)
                return;

            CancelPrefetch();
            _prefetchCts = new CancellationTokenSource();
            var ct = _prefetchCts.Token;
            var reader = tab.Reader;
            var cache = tab.PageCache;

            Task.Run(() =>
            {
                try
                {
                    // 1. 앞방향 최대 3개 스프레드 선행 캐싱 (키 반복/고속 휠 스크롤 대응)
                    long forwardOffset = currentSpread.NextOffset;
                    for (int step = 0; step < 3 && !ct.IsCancellationRequested && forwardOffset < reader.TotalBytes; step++)
                    {
                        PageSpread nextSpread;
                        if (!cache.TryGetSpread(forwardOffset, layoutKey, out nextSpread))
                        {
                            nextSpread = _pageEngine.CalculateSpread(reader, forwardOffset, settings);
                            if (!ct.IsCancellationRequested && nextSpread != null)
                            {
                                cache.StoreSpread(nextSpread, layoutKey);
                            }
                        }

                        if (nextSpread == null || nextSpread.NextOffset <= forwardOffset)
                            break;

                        forwardOffset = nextSpread.NextOffset;
                    }

                    // 2. 뒷방향 최대 2개 스프레드 및 64KB 역방향 체인 선행 캐싱
                    long backwardCursor = currentSpread.AnchorOffset;
                    for (int step = 0; step < 2 && !ct.IsCancellationRequested && backwardCursor > reader.ContentStartOffset; step++)
                    {
                        long prevOffset;
                        if (!cache.TryGetPreviousAnchor(backwardCursor, layoutKey, out prevOffset))
                        {
                            int pagesBack = settings.IsTwoColumn ? 2 : 1;
                            List<long> chain;
                            prevOffset = _pageEngine.CalculatePreviousPageOffsetWithHistory(reader, backwardCursor, settings, pagesBack, out chain);
                            if (!ct.IsCancellationRequested)
                            {
                                cache.RecordPreviousChain(chain, backwardCursor, layoutKey);
                            }
                        }

                        if (prevOffset >= backwardCursor)
                            break;

                        if (!ct.IsCancellationRequested && !cache.ContainsSpread(prevOffset, layoutKey))
                        {
                            var prevSpread = _pageEngine.CalculateSpread(reader, prevOffset, settings);
                            if (!ct.IsCancellationRequested && prevSpread != null)
                            {
                                cache.StoreSpread(prevSpread, layoutKey);
                            }
                        }

                        backwardCursor = prevOffset;
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch
                {
                    // 백그라운드 선행 캐싱 실패는 본문 독서에 영향을 주지 않음
                }
            }, ct);
        }

        private void CancelPrefetch()
        {
            if (_prefetchCts != null)
            {
                _prefetchCts.Cancel();
                _prefetchCts.Dispose();
                _prefetchCts = null;
            }
        }

        private async void StartBackgroundPageMap(PageLayoutSettings settings)
        {
            var tab = _activeTab;
            if (tab == null || tab.Reader == null || tab.CurrentSpread == null)
                return;

            CancelPageMap();
            CancelPrefetch();
            CancelMemoryLoad();
            _pageMapCts = new CancellationTokenSource();
            var ct = _pageMapCts.Token;

            long leftBytes = tab.CurrentSpread.LeftPage != null
                ? (tab.CurrentSpread.LeftPage.EndOffset - tab.CurrentSpread.LeftPage.StartOffset)
                : 1500;
            long estimatedBytesPerPage = Math.Max(256, leftBytes);

            try
            {
                var map = await _pageEngine.BuildPageMapAsync(tab.Reader, tab.AnchorOffset, estimatedBytesPerPage, settings.IsTwoColumn, ct);
                if (ct.IsCancellationRequested || _activeTab != tab)
                    return;

                tab.CurrentPageMap = map;
                UpdateProgressDisplay();
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                App.LogException("PageMap", ex);
            }
        }

        private void UpdateProgressDisplay()
        {
            if (ActiveReader == null || ActiveReader.TotalBytes == 0)
            {
                PageProgressStatus.Text = "0 / 0 (0.0%)";
                return;
            }

            long minStart = ActiveReader.ContentStartOffset;
            double pct = ActiveReader.TotalBytes > minStart
                ? Math.Min(100.0, Math.Max(0.0, (ActiveAnchorOffset - minStart) * 100.0 / (ActiveReader.TotalBytes - minStart)))
                : 100.0;

            if (ActivePageMap != null && ActivePageMap.PageOffsets.Count > 0)
            {
                int totalPages = ActivePageMap.PageOffsets.Count;
                int idx = ActivePageMap.PageOffsets.BinarySearch(ActiveAnchorOffset);
                int curPage = idx >= 0 ? idx + 1 : Math.Max(1, Math.Min(totalPages, ~idx));
                PageProgressStatus.Text = string.Format("{0:N0} / {1:N0} ({2:F1}%)", curPage, totalPages, pct);
            }
            else
            {
                PageProgressStatus.Text = string.Format("{0:F1}%", pct);
            }

            if (!_isDraggingSlider)
            {
                _isUpdatingSlider = true;
                ProgressSlider.Value = pct * 10.0;
                _isUpdatingSlider = false;
            }
        }

        private void NextPage()
        {
            if (ActiveReader == null || ActiveSpread == null)
                return;

            long next = ActiveSpread.NextOffset;
            if (next >= ActiveReader.TotalBytes)
            {
                ShowToast("마지막 페이지입니다.");
                return;
            }

            if (next <= ActiveAnchorOffset)
            {
                long fallback = _pageEngine.CalculateNextLineOffset(ActiveReader, ActiveAnchorOffset, BuildLayoutSettings());
                if (fallback <= ActiveAnchorOffset || fallback >= ActiveReader.TotalBytes)
                {
                    ShowToast("마지막 페이지입니다.");
                    return;
                }
                next = fallback;
            }

            ActiveAnchorOffset = next;
            RenderCurrentSpread(rebuildPageMap: false);
        }

        private void PreviousPage()
        {
            if (ActiveReader == null)
                return;

            if (ActiveAnchorOffset <= ActiveReader.ContentStartOffset)
            {
                ShowToast("첫 페이지입니다.");
                return;
            }

            var settings = BuildLayoutSettings();
            string layoutKey = settings.GetCacheKey(ActiveReader.EncodingCodePage);
            long prevOffset;
            if (_activeTab == null || !_activeTab.PageCache.TryGetPreviousAnchor(ActiveAnchorOffset, layoutKey, out prevOffset))
            {
                int pagesBack = settings.IsTwoColumn ? 2 : 1;
                List<long> chain;
                prevOffset = _pageEngine.CalculatePreviousPageOffsetWithHistory(ActiveReader, ActiveAnchorOffset, settings, pagesBack, out chain);
                if (_activeTab != null)
                {
                    _activeTab.PageCache.RecordPreviousChain(chain, ActiveAnchorOffset, layoutKey);
                }
            }
            ActiveAnchorOffset = prevOffset;
            RenderCurrentSpread(rebuildPageMap: false);
        }

        private void ScrollOneLine(bool down)
        {
            if (ActiveReader == null)
                return;

            var settings = BuildLayoutSettings();
            long newOffset = down
                ? _pageEngine.CalculateNextLineOffset(ActiveReader, ActiveAnchorOffset, settings)
                : _pageEngine.CalculatePreviousLineOffset(ActiveReader, ActiveAnchorOffset, settings);

            if (newOffset != ActiveAnchorOffset && newOffset < ActiveReader.TotalBytes)
            {
                ActiveAnchorOffset = newOffset;
                RenderCurrentSpread(rebuildPageMap: false);
            }
        }

        private void JumpToOffset(long byteOffset)
        {
            if (ActiveReader == null)
                return;

            ActiveAnchorOffset = ActiveReader.AlignOffsetForward(Math.Max(ActiveReader.ContentStartOffset, Math.Min(ActiveReader.TotalBytes, byteOffset)));
            RenderCurrentSpread(rebuildPageMap: false);
        }

        private void ApplyPreset(int index, bool rerender)
        {
            if (index < 0 || index >= _storage.Presets.Count)
                return;

            _activePresetIndex = index;
            _storage.History.WindowState.ActivePresetIndex = index;
            var preset = _storage.Presets[index];

            var bg = preset.GetBrush(preset.BackgroundHex, Colors.Beige);
            var fg = preset.GetBrush(preset.ForegroundHex, Colors.Black);
            var subFg = preset.GetBrush(preset.SecondaryForegroundHex, Colors.Gray);
            var panelBg = preset.GetBrush(preset.PanelBackgroundHex, Colors.LightGray);
            var borderBrush = preset.GetBrush(preset.BorderHex, Colors.DarkGray);

            RootGrid.Background = bg;
            ReadingContainer.Background = bg;
            ReadingContainer.Padding = new Thickness(preset.PaddingHorizontal, preset.PaddingVertical, preset.PaddingHorizontal, preset.PaddingVertical);

            TopToolbar.Background = panelBg;
            TopToolbar.BorderBrush = borderBrush;
            BottomStatusBar.Background = panelBg;
            BottomStatusBar.BorderBrush = borderBrush;
            CenterSpineDivider.Background = borderBrush;

            var ff = new FontFamily(preset.FontFamily);
            double lineHeight = Math.Round(preset.FontSize * preset.LineHeightRatio, 1);

            LeftTextBlock.FontFamily = ff;
            LeftTextBlock.FontSize = preset.FontSize;
            LeftTextBlock.LineHeight = lineHeight;
            LeftTextBlock.Foreground = fg;

            RightTextBlock.FontFamily = ff;
            RightTextBlock.FontSize = preset.FontSize;
            RightTextBlock.LineHeight = lineHeight;
            RightTextBlock.Foreground = fg;

            WelcomePanel.SetValue(TextBlock.ForegroundProperty, fg);
            WelcomeSubText.Foreground = subFg;
            WelcomeShortcutsText.Foreground = subFg;

            ApplyToolbarForeground(fg, subFg, borderBrush);
            ApplyTabStripTheme();
            FontSizeStatus.Text = string.Format("  |  {0:F0}pt · {1:F2}x", preset.FontSize, preset.LineHeightRatio);

            if (rerender)
            {
                if (ActiveReader != null)
                {
                    RenderCurrentSpread(rebuildPageMap: true);
                }
                SaveCurrentState();
                ShowToast(preset.Name);
            }
        }

        private void ApplyToolbarForeground(Brush fg, Brush subFg, Brush borderBrush)
        {
            ToggleLibraryButton.Foreground = fg;
            SelectFolderButton.Foreground = fg;
            OpenFileButton.Foreground = fg;
            RecentBooksButton.Foreground = fg;
            EncodingToggleButton.Foreground = fg;
            ColumnModeButton.Foreground = fg;
            ThemeSettingsButton.Foreground = fg;
            TocButton.Foreground = fg;
            SearchButton.Foreground = fg;
            DedupButton.Foreground = fg;
            FullscreenButton.Foreground = fg;
            HelpButton.Foreground = fg;
            CompressBlankLinesCheck.Foreground = fg;
            AutoIndentCheck.Foreground = fg;
            LoadInMemoryCheck.Foreground = fg;

            BookTitleStatus.Foreground = fg;
            ToastStatusText.Foreground = fg;
            PageProgressStatus.Foreground = subFg;
            FontSizeStatus.Foreground = subFg;
        }

        private void ToggleFullscreen()
        {
            _isFullscreen = !_isFullscreen;
            if (_isFullscreen)
            {
                _prevWindowState = WindowState;
                _prevWindowStyle = WindowStyle;
                _prevResizeMode = ResizeMode;

                TopToolbar.Visibility = Visibility.Collapsed;
                BottomStatusBar.Visibility = Visibility.Collapsed;
                UpdateTabStripVisibility();
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
            }
            else
            {
                TopToolbar.Visibility = Visibility.Visible;
                BottomStatusBar.Visibility = Visibility.Visible;
                WindowStyle = _prevWindowStyle;
                ResizeMode = _prevResizeMode;
                WindowState = _prevWindowState;
                UpdateTabStripVisibility();
            }

            if (ActiveReader != null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => RenderCurrentSpread(rebuildPageMap: true)));
            }
        }

        private void AdjustFontSize(double delta)
        {
            var preset = _storage.Presets[_activePresetIndex];
            double next = Math.Max(10.0, Math.Min(42.0, preset.FontSize + delta));
            if (Math.Abs(next - preset.FontSize) < 0.01)
                return;

            preset.FontSize = next;
            _storage.SavePresets();
            ApplyPreset(_activePresetIndex, rerender: false);
            if (ActiveReader != null)
            {
                RenderCurrentSpread(rebuildPageMap: true);
            }
            ShowToast(string.Format("글자 크기: {0:F0}pt", preset.FontSize));
        }

        private void AdjustLineSpacing(double delta)
        {
            var preset = _storage.Presets[_activePresetIndex];
            double next = Math.Round(Math.Max(1.20, Math.Min(2.60, preset.LineHeightRatio + delta)), 2);
            if (Math.Abs(next - preset.LineHeightRatio) < 0.005)
                return;

            preset.LineHeightRatio = next;
            _storage.SavePresets();
            ApplyPreset(_activePresetIndex, rerender: false);
            if (ActiveReader != null)
            {
                RenderCurrentSpread(rebuildPageMap: true);
            }
            ShowToast(string.Format("줄 간격: {0:F2}x", preset.LineHeightRatio));
        }

        private void OpenToolWindow(int tabIndex)
        {
            if (ActiveReader == null)
            {
                ShowToast("먼저 텍스트 파일을 열어주세요.");
                return;
            }

            if (_toolWindow == null)
            {
                _toolWindow = new SearchAndTocWindow
                {
                    Owner = this
                };
                _toolWindow.JumpRequested += offset =>
                {
                    JumpToOffset(offset);
                };
                _toolWindow.BindBook(ActiveReader);
            }

            _toolWindow.ShowTab(tabIndex);
        }

        private void ScheduleAutoSave()
        {
            if (!_isInitialized)
                return;

            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }

        private void SaveCurrentState()
        {
            var ws = _storage.History.WindowState;
            if (!_isFullscreen)
            {
                ws.IsMaximized = WindowState == WindowState.Maximized;
                if (WindowState == WindowState.Normal)
                {
                    ws.Width = Width;
                    ws.Height = Height;
                    ws.Left = Left;
                    ws.Top = Top;
                }
                else if (RestoreBounds.Width >= MinWidth && RestoreBounds.Height >= MinHeight)
                {
                    ws.Width = RestoreBounds.Width;
                    ws.Height = RestoreBounds.Height;
                    ws.Left = RestoreBounds.Left;
                    ws.Top = RestoreBounds.Top;
                }
            }

            ws.ActivePresetIndex = _activePresetIndex;
            ws.ColumnMode = _columnMode;
            ws.CompressBlankLines = CompressBlankLinesCheck.IsChecked == true;
            ws.AutoIndentParagraphs = AutoIndentCheck.IsChecked == true;
            ws.LoadFileInMemory = LoadInMemoryCheck.IsChecked == true;
            ws.LibraryFolderPath = _libraryFolderPath;
            ws.IncludeSubfolders = _includeSubfolders;

            ws.OpenTabPaths = _tabs.Select(t => t.FilePath).ToList();
            ws.ActiveTabIndex = _activeTab != null ? Math.Max(0, _tabs.IndexOf(_activeTab)) : 0;

            // 열려 있는 모든 탭의 최신 읽기 위치를 누락 없이 저장 (활성 탭을 마지막에 갱신해 히스토리 최상단 유지)
            foreach (var tab in _tabs)
            {
                if (tab != null && tab != _activeTab && tab.Reader != null && tab.Record != null)
                {
                    _storage.UpdateBookProgress(tab.Record, tab.AnchorOffset, tab.Reader.EncodingCodePage);
                }
            }

            if (ActiveReader != null && ActiveBook != null)
            {
                ws.LastOpenedFilePath = ActiveReader.FilePath;
                _storage.UpdateBookProgress(ActiveBook, ActiveAnchorOffset, ActiveReader.EncodingCodePage);
            }

            _storage.SaveHistory();
            _storage.SavePresets();
        }

        private void ShowToast(string message)
        {
            ToastStatusText.Text = message;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void CancelPageMap()
        {
            if (_pageMapCts != null)
            {
                _pageMapCts.Cancel();
                _pageMapCts.Dispose();
                _pageMapCts = null;
            }
        }

        private void UpdateColumnModeButtonLabel()
        {
            switch (_columnMode)
            {
                case "Single":
                    ColumnModeButton.Content = "보기: 1단";
                    break;
                case "Double":
                    ColumnModeButton.Content = "보기: 2단";
                    break;
                default:
                    ColumnModeButton.Content = "보기: 자동";
                    break;
            }
        }

        // --- Event Handlers ---

        private void TabItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var el = sender as FrameworkElement;
            var session = el != null ? el.DataContext as BookTabSession : null;
            if (session != null && session != _activeTab)
            {
                ActivateTab(session, saveState: true);
            }
        }

        private void TabItem_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                var el = sender as FrameworkElement;
                var session = el != null ? el.DataContext as BookTabSession : null;
                if (session != null)
                {
                    CloseTab(session);
                    e.Handled = true;
                }
            }
        }

        private void TabCloseButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var btn = sender as FrameworkElement;
            var session = btn != null ? btn.DataContext as BookTabSession : null;
            if (session != null)
            {
                CloseTab(session);
            }
        }

        private void TabContextClose_Click(object sender, RoutedEventArgs e)
        {
            var item = sender as MenuItem;
            var session = item != null ? item.DataContext as BookTabSession : null;
            if (session != null)
                CloseTab(session);
        }

        private void TabContextCloseOthers_Click(object sender, RoutedEventArgs e)
        {
            var item = sender as MenuItem;
            var session = item != null ? item.DataContext as BookTabSession : null;
            if (session != null)
                CloseOtherTabs(session);
        }

        private void TabContextCloseAll_Click(object sender, RoutedEventArgs e)
        {
            CloseAllTabs();
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0)
                return;

            if (paths.Length == 1 && Directory.Exists(paths[0]))
            {
                LoadLibraryFolder(paths[0], saveState: true);
                OpenLibraryWindow();
                return;
            }

            var filesToOpen = paths.Where(File.Exists).ToList();
            for (int i = 0; i < filesToOpen.Count; i++)
            {
                bool isLast = (i == filesToOpen.Count - 1);
                OpenBookInTab(filesToOpen[i], activate: isLast, saveState: isLast);
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (Keyboard.FocusedElement is TextBox)
            {
                if (e.Key == Key.Escape)
                {
                    Keyboard.ClearFocus();
                    e.Handled = true;
                }
                return;
            }

            if (ctrl)
            {
                switch (e.Key)
                {
                    case Key.O:
                        OpenFileDialogAndLoad();
                        e.Handled = true;
                        return;
                    case Key.L:
                        ToggleLibraryWindow();
                        e.Handled = true;
                        return;
                    case Key.W:
                        if (_activeTab != null) CloseTab(_activeTab);
                        e.Handled = true;
                        return;
                    case Key.Tab:
                        CycleTab(shift ? -1 : 1);
                        e.Handled = true;
                        return;
                    case Key.F:
                        OpenToolWindow(1);
                        e.Handled = true;
                        return;
                    case Key.T:
                        OpenToolWindow(0);
                        e.Handled = true;
                        return;
                    case Key.OemComma:
                        OpenThemeSettings();
                        e.Handled = true;
                        return;
                    case Key.H:
                        OpenHelpWindow();
                        e.Handled = true;
                        return;
                }
            }

            switch (e.Key)
            {
                case Key.Space:
                    if (shift) PreviousPage();
                    else NextPage();
                    e.Handled = true;
                    break;
                case Key.Enter:
                    if (shift) PreviousPage();
                    else NextPage();
                    e.Handled = true;
                    break;
                case Key.Right:
                case Key.PageDown:
                    NextPage();
                    e.Handled = true;
                    break;
                case Key.Left:
                case Key.PageUp:
                    PreviousPage();
                    e.Handled = true;
                    break;
                case Key.Down:
                    ScrollOneLine(down: true);
                    e.Handled = true;
                    break;
                case Key.Up:
                    ScrollOneLine(down: false);
                    e.Handled = true;
                    break;
                case Key.Home:
                case Key.End:
                    // Home/End 단축키는 제공하지 않음. 진행 슬라이더에 포커스가 있을 때 기본 동작으로 움직이지 않도록 입력만 소비
                    e.Handled = true;
                    break;
                case Key.F1:
                    ApplyPreset(0, rerender: true);
                    e.Handled = true;
                    break;
                case Key.F2:
                    ApplyPreset(1, rerender: true);
                    e.Handled = true;
                    break;
                case Key.F3:
                    ApplyPreset(2, rerender: true);
                    e.Handled = true;
                    break;
                case Key.F11:
                    ToggleFullscreen();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    // 일반 창 모드에서 Esc 입력 시 전체화면으로 진입하지 않고, 전체화면일 때만 해제
                    if (_isFullscreen)
                    {
                        ToggleFullscreen();
                        e.Handled = true;
                    }
                    break;
                case Key.OemPlus:
                case Key.Add:
                    AdjustLineSpacing(0.05);
                    e.Handled = true;
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    AdjustLineSpacing(-0.05);
                    e.Handled = true;
                    break;
            }
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            if (ctrl)
            {
                AdjustFontSize(e.Delta > 0 ? 1.0 : -1.0);
                e.Handled = true;
                return;
            }

            if (ActiveReader == null)
                return;

            if (e.Delta < 0)
                NextPage();
            else if (e.Delta > 0)
                PreviousPage();
            e.Handled = true;
        }

        private void ToggleLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleLibraryWindow();
        }

        private void SelectFolderButton_Click(object sender, RoutedEventArgs e)
        {
            SelectLibraryFolder();
        }

        private void OpenFileDialogAndLoad()
        {
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = "텍스트 파일 열기 (여러 파일 선택 가능)",
                    Filter = "텍스트 파일 (*.txt;*.log;*.md)|*.txt;*.log;*.md|모든 파일 (*.*)|*.*",
                    Multiselect = true
                };
                if (!string.IsNullOrEmpty(_libraryFolderPath) && Directory.Exists(_libraryFolderPath))
                {
                    dlg.InitialDirectory = _libraryFolderPath;
                }
                if (dlg.ShowDialog(this) == true && dlg.FileNames != null && dlg.FileNames.Length > 0)
                {
                    for (int i = 0; i < dlg.FileNames.Length; i++)
                    {
                        bool isLast = (i == dlg.FileNames.Length - 1);
                        OpenBookInTab(dlg.FileNames[i], activate: isLast, saveState: isLast);
                    }
                }
            }
            catch (Exception ex)
            {
                App.LogException("OpenFileDialog", ex);
                ShowToast("파일 열기 대화상자 오류: " + ex.Message);
            }
        }

        private void OpenFileButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialogAndLoad();
        }

        private void RecentBooksButton_Click(object sender, RoutedEventArgs e)
        {
            RecentBooksMenu.Items.Clear();
            var recent = _storage.GetRecentBooks();
            if (recent.Count == 0)
            {
                RecentBooksMenu.Items.Add(new MenuItem { Header = "(최근 읽은 책 없음)", IsEnabled = false });
            }
            else
            {
                foreach (var book in recent.Take(LocalStorageManager.MaxHistoryCount))
                {
                    double pct = book.TotalBytes > 0 ? (book.AnchorOffset * 100.0 / book.TotalBytes) : 0;
                    var item = new MenuItem
                    {
                        Header = string.Format("{0}  ({1:F1}%)", book.FileName, pct),
                        ToolTip = book.LastKnownPath,
                        Tag = book.LastKnownPath
                    };
                    item.Click += (s, args) =>
                    {
                        string path = (s as MenuItem)?.Tag as string;
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        {
                            OpenBookInTab(path, activate: true, saveState: true);
                        }
                        else
                        {
                            MessageBox.Show("파일을 찾을 수 없습니다:\n" + path, "SnapRead", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    };
                    RecentBooksMenu.Items.Add(item);
                }
            }

            RecentBooksMenu.PlacementTarget = RecentBooksButton;
            RecentBooksMenu.IsOpen = true;
        }

        private void EncodingToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveReader == null)
                return;

            ActiveReader.ToggleEncoding();
            EncodingToggleButton.Content = "인코딩: " + ActiveReader.EncodingDisplayName;
            ActiveAnchorOffset = ActiveReader.AlignOffsetForward(ActiveAnchorOffset);
            RenderCurrentSpread(rebuildPageMap: true);
            SaveCurrentState();
            ShowToast("인코딩 전환: " + ActiveReader.EncodingDisplayName);
        }

        private void ColumnModeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_columnMode == "Auto") _columnMode = "Single";
            else if (_columnMode == "Single") _columnMode = "Double";
            else _columnMode = "Auto";

            UpdateColumnModeButtonLabel();
            if (ActiveReader != null)
            {
                RenderCurrentSpread(rebuildPageMap: true);
            }
            SaveCurrentState();
            ShowToast(ColumnModeButton.Content.ToString());
        }

        private void ThemeSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            ThemePresetMenu.Items.Clear();

            string[] labels =
            {
                "F1 - 밝은 주간",
                "F2 - 다크 야간",
                "F3 - 밝은 고대비 큰글씨"
            };

            for (int i = 0; i < labels.Length; i++)
            {
                int presetIdx = i;
                var item = new MenuItem
                {
                    Header = labels[i],
                    IsCheckable = true,
                    IsChecked = (_activePresetIndex == presetIdx)
                };
                item.Click += (s, args) => ApplyPreset(presetIdx, rerender: true);
                ThemePresetMenu.Items.Add(item);
            }

            ThemePresetMenu.Items.Add(new Separator());

            var detailItem = new MenuItem
            {
                Header = "테마 상세 설정 (Ctrl+,)..."
            };
            detailItem.Click += (s, args) => OpenThemeSettings();
            ThemePresetMenu.Items.Add(detailItem);

            ThemePresetMenu.PlacementTarget = ThemeSettingsButton;
            ThemePresetMenu.IsOpen = true;
        }

        private void OpenThemeSettings()
        {
            var dlg = new ThemeSettingsWindow(_storage.Presets, _activePresetIndex, idx =>
            {
                ApplyPreset(idx, rerender: false);
                if (ActiveReader != null)
                {
                    RenderCurrentSpread(rebuildPageMap: false);
                }
            })
            {
                Owner = this
            };

            if (dlg.ShowDialog() == true)
            {
                ApplyPreset(dlg.SelectedPresetIndex, rerender: true);
                _storage.SavePresets();
                SaveCurrentState();
                ShowToast("테마 설정 저장됨");
            }
        }

        private void LoadInMemoryCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized)
                return;

            bool useMemory = LoadInMemoryCheck.IsChecked == true;
            SaveCurrentState();

            if (useMemory)
            {
                var orderedTabs = _tabs.OrderByDescending(t => t == _activeTab).ToList();
                if (orderedTabs.Count > 0)
                {
                    ShowToast("메모리 로드 켜짐 (백그라운드 적재 중...)");
                    StartBackgroundMemoryLoad(orderedTabs, showToastOnComplete: true);
                }
                else
                {
                    ShowToast("메모리 로드 켜짐 (파일 열기 시 백그라운드 메모리 적재)");
                }
            }
            else
            {
                CancelMemoryLoad();
                foreach (var tab in _tabs)
                {
                    if (tab != null && tab.Reader != null)
                    {
                        tab.Reader.SetMemoryMode(false);
                    }
                }
                ShowToast("메모리 로드 꺼짐 (대용량 청크 스트리밍 모드)");
            }
        }

        /// <summary>
        /// 프로그램 최초 기동 및 UI 응답 속도에 영향을 주지 않도록 백그라운드 스레드에서 열린 탭의 파일을 메모리에 적재합니다.
        /// </summary>
        private async void StartBackgroundMemoryLoad(IList<BookTabSession> tabs, bool showToastOnComplete)
        {
            if (tabs == null || tabs.Count == 0)
                return;

            CancelMemoryLoad();
            _memoryLoadCts = new CancellationTokenSource();
            var ct = _memoryLoadCts.Token;

            int loadedCount = await Task.Run(() =>
            {
                int count = 0;
                foreach (var tab in tabs)
                {
                    if (ct.IsCancellationRequested)
                        break;
                    if (tab == null || tab.Reader == null)
                        continue;

                    try
                    {
                        if (tab.Reader.SetMemoryMode(true))
                        {
                            count++;
                        }
                    }
                    catch
                    {
                    }
                }
                return count;
            }, ct);

            if (!ct.IsCancellationRequested && showToastOnComplete && loadedCount > 0)
            {
                ShowToast(string.Format("메모리 로드 완료 ({0}개 탭 적재)", loadedCount));
            }
        }

        private void CancelMemoryLoad()
        {
            if (_memoryLoadCts != null)
            {
                _memoryLoadCts.Cancel();
                _memoryLoadCts.Dispose();
                _memoryLoadCts = null;
            }
        }

        private void FilterCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized)
                return;

            SaveCurrentState();
            if (ActiveReader != null)
            {
                RenderCurrentSpread(rebuildPageMap: true);
            }
        }

        private void TocButton_Click(object sender, RoutedEventArgs e)
        {
            OpenToolWindow(0);
        }

        private void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            OpenToolWindow(1);
        }

        private void DedupButton_Click(object sender, RoutedEventArgs e)
        {
            string currentPath = ActiveReader != null ? ActiveReader.FilePath : null;
            var dlg = new DuplicateRemoverWindow(
                currentPath,
                path =>
                {
                    OpenBookInTab(path, activate: true, saveState: true);
                },
                path =>
                {
                    var matchingTabs = _tabs
                        .Where(t => t.Reader != null &&
                                    string.Equals(Path.GetFullPath(t.Reader.FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    foreach (var tab in matchingTabs)
                    {
                        CloseTab(tab);
                    }
                },
                path =>
                {
                    _storage.RemoveBookByPath(path);
                    _storage.SaveHistory();
                })
            {
                Owner = this
            };
            dlg.ShowDialog();
        }

        private void FullscreenButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleFullscreen();
        }

        private void HelpButton_Click(object sender, RoutedEventArgs e)
        {
            OpenHelpWindow();
        }

        public void ActivateFromExternalInstance(string filePath)
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();

            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                OpenBookInTab(filePath, activate: true, saveState: true);
            }
        }

        private void OpenHelpWindow()
        {
            var dlg = new HelpWindow
            {
                Owner = this
            };
            dlg.ShowDialog();
        }

        private void ProgressSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDraggingSlider = true;
        }

        private void ProgressSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _isDraggingSlider = false;
            if (ActiveReader != null && ActiveReader.TotalBytes > 0)
            {
                long minStart = ActiveReader.ContentStartOffset;
                long span = Math.Max(0, ActiveReader.TotalBytes - minStart);
                long target = minStart + (long)(span * (ProgressSlider.Value / 1000.0));
                JumpToOffset(target);
                SaveCurrentState();
            }
        }

        private void ProgressSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isUpdatingSlider || ActiveReader == null || ActiveReader.TotalBytes == 0)
                return;

            if (_isDraggingSlider)
            {
                long minStart = ActiveReader.ContentStartOffset;
                long span = Math.Max(0, ActiveReader.TotalBytes - minStart);
                long target = minStart + (long)(span * (ProgressSlider.Value / 1000.0));
                JumpToOffset(target);
            }
        }
    }
}
