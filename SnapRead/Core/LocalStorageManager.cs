using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using SnapRead.Models;

namespace SnapRead.Core
{
    /// <summary>
    /// 실행 파일 폴더 내 Data/history.json 및 Data/config.json을 관리하는 로컬 저장소 매니저.
    /// 최근 읽은 책 기록은 최대 20권(MaxHistoryCount)까지 유지하며 임시 파일 교체 방식으로 안전하게 저장합니다.
    /// </summary>
    public sealed class LocalStorageManager
    {
        public const int MaxHistoryCount = 20;

        private readonly string _dataDir;
        private readonly string _historyPath;
        private readonly string _configPath;
        private readonly JavaScriptSerializer _serializer;
        private readonly object _ioLock = new object();

        public HistoryData History { get; private set; }
        public List<ReaderPreset> Presets { get; private set; }

        public LocalStorageManager(string customDataDir = null)
        {
            bool useDefaultDir = string.IsNullOrWhiteSpace(customDataDir);
            _dataDir = useDefaultDir
                ? AppDomain.CurrentDomain.BaseDirectory
                : customDataDir;

            _historyPath = Path.Combine(_dataDir, "history.json");
            _configPath = Path.Combine(_dataDir, "config.json");

            _serializer = new JavaScriptSerializer
            {
                MaxJsonLength = int.MaxValue
            };

            try
            {
                Directory.CreateDirectory(_dataDir);
                if (useDefaultDir)
                {
                    MigrateLegacyFile("history.json", _historyPath);
                    MigrateLegacyFile("config.json", _configPath);
                }
            }
            catch
            {
                // Ignore if running from a read-only directory; in-memory defaults will still work
            }
            LoadAll();
        }

        private void MigrateLegacyFile(string fileName, string targetPath)
        {
            if (File.Exists(targetPath))
                return;

            string legacyPath = Path.Combine(_dataDir, "Data", fileName);
            if (File.Exists(legacyPath))
            {
                File.Copy(legacyPath, targetPath, overwrite: false);
            }
        }

        public void LoadAll()
        {
            lock (_ioLock)
            {
                History = LoadJson<HistoryData>(_historyPath) ?? new HistoryData();
                if (History.Books == null)
                    History.Books = new List<BookRecord>();
                if (History.Books.Count > MaxHistoryCount)
                    History.Books.RemoveRange(MaxHistoryCount, History.Books.Count - MaxHistoryCount);
                if (History.WindowState == null)
                    History.WindowState = new WindowStateRecord();
                if (History.WindowState.OpenTabPaths == null)
                    History.WindowState.OpenTabPaths = new List<string>();

                Presets = LoadJson<List<ReaderPreset>>(_configPath);
                if (Presets == null || Presets.Count < 3)
                {
                    Presets = ReaderPreset.CreateDefaults();
                    SaveJson(_configPath, Presets);
                }
                else
                {
                    // 외부에서 config.json이 잘못 편집되었더라도 안전 범위로 보정
                    foreach (var p in Presets)
                    {
                        SanitizePreset(p);
                    }
                    UpgradeLegacyThemes();
                }
            }
        }

        /// <summary>
        /// 이전 버전 기본 테마를 밝은 테마로 1회 전환하고, 밝은 F1 테마가 바로 보이도록 선택합니다.
        /// </summary>
        private void UpgradeLegacyThemes()
        {
            bool dayUpgraded = ReaderPreset.UpgradeLegacyDefault(Presets[0], 0);
            bool contrastUpgraded = ReaderPreset.UpgradeLegacyDefault(Presets[2], 2);
            if (!dayUpgraded && !contrastUpgraded)
                return;

            if (dayUpgraded)
            {
                History.WindowState.ActivePresetIndex = 0;
                SaveJson(_historyPath, History);
            }
            SaveJson(_configPath, Presets);
        }

        /// <summary>
        /// 프리셋의 글자 크기, 줄 간격, 여백, 글꼴명이 비정상 값(0, 음수, NaN 등)일 때 안전 범위로 보정합니다.
        /// </summary>
        private static void SanitizePreset(ReaderPreset p)
        {
            if (p == null)
                return;

            if (string.IsNullOrWhiteSpace(p.FontFamily))
                p.FontFamily = "Malgun Gothic";
            if (double.IsNaN(p.FontSize) || double.IsInfinity(p.FontSize) || p.FontSize < 8.0 || p.FontSize > 72.0)
                p.FontSize = 17.0;
            if (double.IsNaN(p.LineHeightRatio) || double.IsInfinity(p.LineHeightRatio) || p.LineHeightRatio < 1.1 || p.LineHeightRatio > 3.0)
                p.LineHeightRatio = 1.75;
            if (double.IsNaN(p.PaddingHorizontal) || double.IsInfinity(p.PaddingHorizontal) || p.PaddingHorizontal < 0 || p.PaddingHorizontal > 300)
                p.PaddingHorizontal = 48.0;
            if (double.IsNaN(p.PaddingVertical) || double.IsInfinity(p.PaddingVertical) || p.PaddingVertical < 0 || p.PaddingVertical > 200)
                p.PaddingVertical = 36.0;
        }

        /// <summary>
        /// 대량 폴더 스캔 시 O(1) 진행률 매칭을 위해 경로 기준 BookRecord 사전 스냅샷을 반환합니다.
        /// </summary>
        public Dictionary<string, BookRecord> GetBooksByPathSnapshot()
        {
            lock (_ioLock)
            {
                var dict = new Dictionary<string, BookRecord>(StringComparer.OrdinalIgnoreCase);
                foreach (var b in History.Books)
                {
                    if (b != null && !string.IsNullOrEmpty(b.LastKnownPath) && !dict.ContainsKey(b.LastKnownPath))
                    {
                        dict[b.LastKnownPath] = b;
                    }
                }
                return dict;
            }
        }

        public BookRecord FindBook(string bookId)
        {
            if (string.IsNullOrEmpty(bookId))
                return null;

            lock (_ioLock)
            {
                return History.Books.FirstOrDefault(b => string.Equals(b.BookId, bookId, StringComparison.OrdinalIgnoreCase));
            }
        }

        public BookRecord FindBookByPath(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return null;

            string fullPath;
            try { fullPath = Path.GetFullPath(filePath); }
            catch { fullPath = filePath; }

            lock (_ioLock)
            {
                return History.Books.FirstOrDefault(b =>
                    !string.IsNullOrEmpty(b.LastKnownPath) &&
                    string.Equals(b.LastKnownPath, fullPath, StringComparison.OrdinalIgnoreCase));
            }
        }

        public BookRecord GetOrCreateBook(FastFileReader reader)
        {
            lock (_ioLock)
            {
                var record = History.Books.FirstOrDefault(b => string.Equals(b.BookId, reader.BookId, StringComparison.OrdinalIgnoreCase));
                if (record == null && !string.IsNullOrEmpty(reader.FilePath))
                {
                    // 파일 내용이 일부 수정되어 BookId가 변경된 경우에도 동일 경로의 기존 읽기 기록을 이어받음
                    record = History.Books.FirstOrDefault(b =>
                        !string.IsNullOrEmpty(b.LastKnownPath) &&
                        string.Equals(b.LastKnownPath, reader.FilePath, StringComparison.OrdinalIgnoreCase));
                    if (record != null)
                    {
                        record.BookId = reader.BookId;
                    }
                }

                if (record == null)
                {
                    record = new BookRecord
                    {
                        BookId = reader.BookId,
                        FileName = reader.FileName,
                        LastKnownPath = reader.FilePath,
                        EncodingCodePage = reader.EncodingCodePage,
                        TotalBytes = reader.TotalBytes,
                        AnchorOffset = reader.ContentStartOffset,
                        LastReadTime = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss")
                    };
                    History.Books.Insert(0, record);
                    if (History.Books.Count > MaxHistoryCount)
                    {
                        History.Books.RemoveRange(MaxHistoryCount, History.Books.Count - MaxHistoryCount);
                    }
                }
                else
                {
                    record.FileName = reader.FileName;
                    record.LastKnownPath = reader.FilePath;
                    record.TotalBytes = reader.TotalBytes;
                    if (record.AnchorOffset >= reader.TotalBytes)
                    {
                        record.AnchorOffset = reader.ContentStartOffset;
                    }
                }

                History.WindowState.LastOpenedBookId = record.BookId;
                return record;
            }
        }

        /// <summary>
        /// 파일 내용이 크게 변경(예: 중복 회차 삭제)된 경우 이전 오프셋 기록이 남지 않도록 경로 기준 히스토리를 제거합니다.
        /// </summary>
        public void RemoveBookByPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return;

            string fullPath = Path.GetFullPath(filePath);
            lock (_ioLock)
            {
                History.Books.RemoveAll(b =>
                    !string.IsNullOrEmpty(b.LastKnownPath) &&
                    string.Equals(Path.GetFullPath(b.LastKnownPath), fullPath, StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>
        /// 현재 책의 마지막 읽기 오프셋과 인코딩을 갱신하고 최신순 최대 20개 히스토리를 유지합니다.
        /// </summary>
        public void UpdateBookProgress(BookRecord record, long anchorOffset, int encodingCodePage)
        {
            if (record == null)
                return;

            lock (_ioLock)
            {
                record.AnchorOffset = Math.Max(0, anchorOffset);
                record.EncodingCodePage = encodingCodePage;
                record.LastReadTime = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");

                History.Books.Remove(record);
                History.Books.Insert(0, record);

                if (History.Books.Count > MaxHistoryCount)
                {
                    History.Books.RemoveRange(MaxHistoryCount, History.Books.Count - MaxHistoryCount);
                }

                History.WindowState.LastOpenedBookId = record.BookId;
            }
        }

        public List<BookRecord> GetRecentBooks()
        {
            lock (_ioLock)
            {
                return History.Books.ToList();
            }
        }

        public void SaveHistory()
        {
            lock (_ioLock)
            {
                SaveJson(_historyPath, History);
            }
        }

        public void SavePresets()
        {
            lock (_ioLock)
            {
                SaveJson(_configPath, Presets);
            }
        }

        private T LoadJson<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return null;
                return _serializer.Deserialize<T>(json);
            }
            catch
            {
                return null;
            }
        }

        private void SaveJson(string path, object data)
        {
            string tmp = path + ".tmp";
            try
            {
                Directory.CreateDirectory(_dataDir);
                string json = FormatJson(_serializer.Serialize(data));
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmp, path, null, true);
                    }
                    catch
                    {
                        File.Delete(path);
                        File.Move(tmp, path);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                // 로컬 저장 실패가 독서 세션을 중단시키지 않도록 방어하고 잔여 임시 파일 정리
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static string FormatJson(string rawJson)
        {
            if (string.IsNullOrEmpty(rawJson))
                return rawJson;

            var sb = new StringBuilder(rawJson.Length * 2);
            bool inQuotes = false;
            bool escaped = false;
            int indent = 0;

            for (int i = 0; i < rawJson.Length; i++)
            {
                char ch = rawJson[i];
                if (escaped)
                {
                    sb.Append(ch);
                    escaped = false;
                    continue;
                }

                if (ch == '\\' && inQuotes)
                {
                    sb.Append(ch);
                    escaped = true;
                    continue;
                }

                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    sb.Append(ch);
                    continue;
                }

                if (inQuotes)
                {
                    sb.Append(ch);
                    continue;
                }

                switch (ch)
                {
                    case '{':
                    case '[':
                        sb.Append(ch);
                        sb.AppendLine();
                        indent++;
                        sb.Append(' ', indent * 2);
                        break;
                    case '}':
                    case ']':
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(' ', indent * 2);
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        sb.Append(' ', indent * 2);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        if (!char.IsWhiteSpace(ch))
                            sb.Append(ch);
                        break;
                }
            }

            return sb.ToString();
        }
    }
}
