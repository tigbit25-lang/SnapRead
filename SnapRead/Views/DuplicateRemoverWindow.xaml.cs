using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using SnapRead.Core;

namespace SnapRead.Views
{
    public partial class DuplicateRemoverWindow : Window
    {
        private readonly DuplicateChapterRemover _remover = new DuplicateChapterRemover();
        private readonly ObservableCollection<DuplicateChapterItem> _items = new ObservableCollection<DuplicateChapterItem>();
        private readonly Action<string> _openFileInTab;
        private readonly Action<string> _releaseFileHandle;
        private readonly Action<string> _resetBookHistory;
        private readonly bool _autoScanOnLoad;

        private DuplicateScanResult _scanResult;
        private CancellationTokenSource _cts;
        private bool _isBusy;

        public DuplicateRemoverWindow(
            string initialFilePath,
            Action<string> openFileInTab,
            Action<string> releaseFileHandle = null,
            Action<string> resetBookHistory = null)
        {
            InitializeComponent();
            _openFileInTab = openFileInTab;
            _releaseFileHandle = releaseFileHandle;
            _resetBookHistory = resetBookHistory;
            DuplicatesListView.ItemsSource = _items;

            if (!string.IsNullOrWhiteSpace(initialFilePath) && File.Exists(initialFilePath))
            {
                SourcePathBox.Text = initialFilePath;
                _autoScanOnLoad = true;
            }
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_autoScanOnLoad && !string.IsNullOrWhiteSpace(SourcePathBox.Text))
            {
                ScanButton_Click(this, new RoutedEventArgs());
            }
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
                return;

            var dlg = new OpenFileDialog
            {
                Title = "중복 검사할 소설 텍스트 파일 선택",
                Filter = "텍스트 파일 (*.txt;*.log;*.md)|*.txt;*.log;*.md|모든 파일 (*.*)|*.*"
            };

            if (!string.IsNullOrWhiteSpace(SourcePathBox.Text))
            {
                string dir = Path.GetDirectoryName(SourcePathBox.Text);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    dlg.InitialDirectory = dir;
            }

            if (dlg.ShowDialog(this) == true)
            {
                SourcePathBox.Text = dlg.FileName;
                _scanResult = null;
                _items.Clear();
                ApplyWithBackupButton.IsEnabled = false;
                SaveCopyButton.IsEnabled = false;
                StatusText.Text = "파일을 선택했습니다. [중복 검사]를 눌러 주세요.";
            }
        }

        private async void ScanButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
                return;

            string path = SourcePathBox.Text.Trim();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                MessageBox.Show(this, "검사할 텍스트 파일을 먼저 선택해 주세요.", "안내", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SetBusy(true);
            _items.Clear();
            _scanResult = null;
            ApplyWithBackupButton.IsEnabled = false;
            SaveCopyButton.IsEnabled = false;
            StatusText.Text = "회차 구조와 중복 내용을 검사하는 중...";

            _cts = new CancellationTokenSource();
            try
            {
                DuplicateScanResult result = await _remover.ScanAsync(path, _cts.Token);
                _scanResult = result;

                foreach (var dup in result.Duplicates)
                {
                    _items.Add(dup);
                }

                UpdateSummaryText();
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "검사가 취소되었습니다.";
            }
            catch (Exception ex)
            {
                App.LogException("DuplicateScan", ex);
                StatusText.Text = "검사 오류: " + ex.Message;
                MessageBox.Show(this, "중복 검사 중 오류가 발생했습니다.\n\n" + ex.Message, "오류", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                DisposeCts();
                SetBusy(false);
            }
        }

        private async void ApplyWithBackupButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _scanResult == null)
                return;

            var selected = _items.Where(x => x.IsSelected).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "삭제할 중복 회차를 하나 이상 선택해 주세요.", "안내", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string expectedBackup = DuplicateChapterRemover.BuildBackupPath(_scanResult.SourcePath);
            MessageBoxResult confirm = MessageBox.Show(
                this,
                string.Format(
                    "원본 파일을 먼저 백업한 뒤, 선택한 중복 회차 {0}개를 현재 문서에서 삭제합니다.\n\n원본: {1}\n백업: {2}\n\n계속하시겠습니까?",
                    selected.Count,
                    _scanResult.SourcePath,
                    expectedBackup),
                "백업 후 중복 제거 확인",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;

            SetBusy(true);
            StatusText.Text = "백업 파일을 생성하고 중복 회차를 제거하는 중...";
            _cts = new CancellationTokenSource();
            bool released = false;
            try
            {
                if (_releaseFileHandle != null)
                {
                    _releaseFileHandle(_scanResult.SourcePath);
                    released = true;
                }

                DuplicateSaveResult saved = await _remover.ApplyWithBackupAsync(_scanResult, selected, _cts.Token);
                long savedBytes = Math.Max(0, saved.OriginalBytes - saved.OutputBytes);

                StatusText.Text = string.Format(
                    "완료: {0}개 회차({1:N0}줄) 삭제 · 백업 저장됨 ({2})",
                    saved.RemovedChapters,
                    saved.RemovedLines,
                    Path.GetFileName(saved.BackupPath));

                if (_resetBookHistory != null)
                {
                    _resetBookHistory(saved.OutputPath);
                }

                if (_openFileInTab != null)
                {
                    _openFileInTab(saved.OutputPath);
                }

                MessageBox.Show(
                    this,
                    string.Format(
                        "백업 후 중복 제거가 완료되었습니다.\n\n문서: {0}\n백업: {1}\n삭제된 회차: {2}개 ({3:N0}줄)\n크기 변화: {4:N0} → {5:N0} bytes (-{6:N0} bytes)",
                        saved.OutputPath,
                        saved.BackupPath,
                        saved.RemovedChapters,
                        saved.RemovedLines,
                        saved.OriginalBytes,
                        saved.OutputBytes,
                        savedBytes),
                    "중복 제거 완료",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                _items.Clear();
                _scanResult = null;
                ApplyWithBackupButton.IsEnabled = false;
                SaveCopyButton.IsEnabled = false;
            }
            catch (OperationCanceledException)
            {
                if (released && _openFileInTab != null)
                    _openFileInTab(_scanResult.SourcePath);
                StatusText.Text = "작업이 취소되었습니다.";
            }
            catch (Exception ex)
            {
                if (released && _openFileInTab != null)
                    _openFileInTab(_scanResult.SourcePath);
                App.LogException("DuplicateApplyWithBackup", ex);
                StatusText.Text = "처리 오류: " + ex.Message;
                MessageBox.Show(this, "백업 후 중복 제거 중 오류가 발생했습니다.\n\n" + ex.Message, "오류", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                DisposeCts();
                SetBusy(false);
            }
        }

        private async void SaveCopyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _scanResult == null)
                return;

            var selected = _items.Where(x => x.IsSelected).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "삭제할 중복 회차를 하나 이상 선택해 주세요.", "안내", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string defaultOutput = DuplicateChapterRemover.BuildDefaultOutputPath(_scanResult.SourcePath);
            var dlg = new SaveFileDialog
            {
                Title = "중복 제거 복사본 저장",
                Filter = "텍스트 파일 (*.txt)|*.txt|모든 파일 (*.*)|*.*",
                InitialDirectory = Path.GetDirectoryName(defaultOutput),
                FileName = Path.GetFileName(defaultOutput)
            };

            if (dlg.ShowDialog(this) != true)
                return;

            if (string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(_scanResult.SourcePath), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "원본 파일은 보호하기 위해 덮어쓸 수 없습니다.\n다른 파일명으로 저장해 주세요.", "저장 안내", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetBusy(true);
            StatusText.Text = "중복 회차를 제외한 복사본을 저장하는 중...";
            _cts = new CancellationTokenSource();
            try
            {
                DuplicateSaveResult saved = await _remover.SaveDeduplicatedCopyAsync(_scanResult, dlg.FileName, selected, _cts.Token);
                long savedBytes = Math.Max(0, saved.OriginalBytes - saved.OutputBytes);

                StatusText.Text = string.Format(
                    "저장 완료: {0}개 회차({1:N0}줄) 삭제 · {2:N0} → {3:N0} bytes",
                    saved.RemovedChapters,
                    saved.RemovedLines,
                    saved.OriginalBytes,
                    saved.OutputBytes);

                MessageBox.Show(
                    this,
                    string.Format(
                        "복사본 저장이 완료되었습니다.\n\n파일: {0}\n삭제된 회차: {1}개 ({2:N0}줄)\n크기 변화: {3:N0} → {4:N0} bytes (-{5:N0} bytes)",
                        saved.OutputPath,
                        saved.RemovedChapters,
                        saved.RemovedLines,
                        saved.OriginalBytes,
                        saved.OutputBytes,
                        savedBytes),
                    "중복 제거 완료",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                if (OpenAfterSaveCheck.IsChecked == true && _openFileInTab != null)
                {
                    _openFileInTab(saved.OutputPath);
                }
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "저장이 취소되었습니다.";
            }
            catch (Exception ex)
            {
                App.LogException("DuplicateSave", ex);
                StatusText.Text = "저장 오류: " + ex.Message;
                MessageBox.Show(this, "복사본 저장 중 오류가 발생했습니다.\n\n" + ex.Message, "오류", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                DisposeCts();
                SetBusy(false);
            }
        }

        private void SelectAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items)
                item.IsSelected = true;
            UpdateSummaryText();
        }

        private void ClearAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _items)
                item.IsSelected = false;
            UpdateSummaryText();
        }

        private void ItemCheckBox_Click(object sender, RoutedEventArgs e)
        {
            UpdateSummaryText();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_cts != null)
            {
                _cts.Cancel();
            }
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            BrowseButton.IsEnabled = !busy;
            ScanButton.IsEnabled = !busy;
            SelectAllButton.IsEnabled = !busy && _items.Count > 0;
            ClearAllButton.IsEnabled = !busy && _items.Count > 0;
            bool canSave = !busy && _scanResult != null && _items.Any(x => x.IsSelected);
            ApplyWithBackupButton.IsEnabled = canSave;
            SaveCopyButton.IsEnabled = canSave;
        }

        private void UpdateSummaryText()
        {
            if (_scanResult == null)
                return;

            if (_items.Count == 0)
            {
                StatusText.Text = string.Format(
                    "검사 완료: 총 {0}개 회차 확인 ({1}) — 중복된 회차가 없습니다.",
                    _scanResult.TotalChapters,
                    _scanResult.EncodingDisplayName);
                ApplyWithBackupButton.IsEnabled = false;
                SaveCopyButton.IsEnabled = false;
                return;
            }

            int selectedCount = _items.Count(x => x.IsSelected);
            int selectedLines = _items.Where(x => x.IsSelected).Sum(x => x.LineCount);
            StatusText.Text = string.Format(
                "총 {0}개 회차 중 중복 {1}개 발견 ({2}) · 선택됨: {3}개 ({4:N0}줄 삭제 예정)",
                _scanResult.TotalChapters,
                _items.Count,
                _scanResult.EncodingDisplayName,
                selectedCount,
                selectedLines);

            bool canSave = !_isBusy && selectedCount > 0;
            ApplyWithBackupButton.IsEnabled = canSave;
            SaveCopyButton.IsEnabled = canSave;
        }

        private void DisposeCts()
        {
            if (_cts != null)
            {
                _cts.Dispose();
                _cts = null;
            }
        }
    }
}
