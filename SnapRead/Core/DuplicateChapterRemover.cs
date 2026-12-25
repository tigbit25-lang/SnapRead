using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SnapRead.Core
{
    public sealed class ChapterSection
    {
        public string Title { get; set; }
        public string NormalizedTitle { get; set; }
        public int StartLineIndex { get; set; } // 0-based inclusive
        public int EndLineIndex { get; set; }   // 0-based exclusive
        public int LineCount { get { return EndLineIndex - StartLineIndex; } }
        public int BodyCharCount { get; set; }
        public string BodyHash { get; set; }
        public string[] NormalizedBodyLines { get; set; }
    }

    public sealed class DuplicateChapterItem : INotifyPropertyChanged
    {
        private bool _isSelected = true;

        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    var handler = PropertyChanged;
                    if (handler != null)
                        handler(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public string Title { get; set; }
        public int OriginalStartLine { get; set; }  // 1-based
        public int DuplicateStartLine { get; set; } // 1-based
        public int DuplicateEndLine { get; set; }   // 1-based inclusive
        public int StartLineIndex { get; set; }     // 0-based inclusive
        public int EndLineIndex { get; set; }       // 0-based exclusive
        public int LineCount { get; set; }
        public double Similarity { get; set; }      // 0.0 ~ 1.0
        public string MatchType { get; set; }

        public string LinesDisplay
        {
            get { return string.Format("{0:N0}행 ↔ {1:N0}~{2:N0}행", OriginalStartLine, DuplicateStartLine, DuplicateEndLine); }
        }

        public string SimilarityDisplay
        {
            get { return (Similarity * 100.0).ToString("F1") + "%"; }
        }

        public string LineCountDisplay
        {
            get { return string.Format("{0:N0}줄", LineCount); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public sealed class DuplicateScanResult
    {
        public string SourcePath { get; set; }
        public long OriginalBytes { get; set; }
        public int TotalLines { get; set; }
        public int TotalChapters { get; set; }
        public Encoding DetectedEncoding { get; set; }
        public string EncodingDisplayName { get; set; }
        public List<string> RawLines { get; set; }
        public List<DuplicateChapterItem> Duplicates { get; set; }
    }

    public sealed class DuplicateSaveResult
    {
        public string OutputPath { get; set; }
        public string BackupPath { get; set; }
        public int RemovedChapters { get; set; }
        public int RemovedLines { get; set; }
        public long OriginalBytes { get; set; }
        public long OutputBytes { get; set; }
    }

    /// <summary>
    /// 소설 텍스트 내 중복 회차를 탐지하고, 원본을 변경하지 않은 별도 복사본으로 저장합니다.
    /// </summary>
    public sealed class DuplicateChapterRemover
    {
        private const int MinBodyCharsForHashMatch = 80;
        private const double MinTitleMatchSimilarity = 0.85;

        private static readonly Regex StandardChapterRegex = new Regex(
            @"^(?:제\s*\d+\s*[장화회편부절권].*|\d+\s*[화회권장편](?:[\.\s:\-].*|$)|(?:Chapter|CHAPTER|Part|PART|Episode|EPISODE)\s+\d+.*|(?:프롤로그|에필로그|외전|Prologue|Epilogue|PROLOGUE|EPILOGUE)(?:[\s:\.\-].*|$))$",
            RegexOptions.Compiled);

        private static readonly Regex StandaloneNumberRegex = new Regex(
            @"^\d{1,5}$",
            RegexOptions.Compiled);

        private static readonly Regex SeparatorLineRegex = new Regex(
            @"^[\*\-=—_·~\s]{3,}$",
            RegexOptions.Compiled);

        private static readonly Regex WhitespaceRegex = new Regex(
            @"\s+",
            RegexOptions.Compiled);

        public Task<DuplicateScanResult> ScanAsync(string filePath, CancellationToken ct)
        {
            return Task.Run(() => ScanInternal(filePath, ct), ct);
        }

        public Task<DuplicateSaveResult> SaveDeduplicatedCopyAsync(
            DuplicateScanResult scan,
            string destinationPath,
            IEnumerable<DuplicateChapterItem> itemsToRemove,
            CancellationToken ct)
        {
            return Task.Run(() => SaveInternal(scan, destinationPath, itemsToRemove, ct), ct);
        }

        public Task<DuplicateSaveResult> ApplyWithBackupAsync(
            DuplicateScanResult scan,
            IEnumerable<DuplicateChapterItem> itemsToRemove,
            CancellationToken ct)
        {
            return Task.Run(() => ApplyWithBackupInternal(scan, itemsToRemove, ct), ct);
        }

        public static string BuildBackupPath(string sourcePath)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                return string.Empty;

            string dir = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(sourcePath);
            string ext = Path.GetExtension(sourcePath);
            if (string.IsNullOrEmpty(ext))
                ext = ".txt";

            string candidate = Path.Combine(dir, name + "_백업" + ext);
            if (!File.Exists(candidate))
                return candidate;

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            return Path.Combine(dir, name + "_백업_" + stamp + ext);
        }

        public static string BuildDefaultOutputPath(string sourcePath)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                return string.Empty;

            string dir = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(sourcePath);
            string ext = Path.GetExtension(sourcePath);
            if (string.IsNullOrEmpty(ext))
                ext = ".txt";

            return Path.Combine(dir, name + "_중복제거" + ext);
        }

        private DuplicateScanResult ScanInternal(string filePath, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentNullException(nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException("텍스트 파일을 찾을 수 없습니다.", filePath);

            string fullPath = Path.GetFullPath(filePath);
            var fileInfo = new FileInfo(fullPath);

            string encodingName;
            Encoding encoding = DetectFileEncoding(fullPath, out encodingName);
            List<string> rawLines = ReadAllLinesPreservingEndings(fullPath, encoding, ct);

            List<ChapterSection> chapters = ExtractChapters(rawLines, ct);
            List<DuplicateChapterItem> duplicates = FindDuplicates(chapters, ct);

            return new DuplicateScanResult
            {
                SourcePath = fullPath,
                OriginalBytes = fileInfo.Length,
                TotalLines = rawLines.Count,
                TotalChapters = chapters.Count,
                DetectedEncoding = encoding,
                EncodingDisplayName = encodingName,
                RawLines = rawLines,
                Duplicates = duplicates
            };
        }

        private DuplicateSaveResult SaveInternal(
            DuplicateScanResult scan,
            string destinationPath,
            IEnumerable<DuplicateChapterItem> itemsToRemove,
            CancellationToken ct)
        {
            if (scan == null)
                throw new ArgumentNullException(nameof(scan));
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentNullException(nameof(destinationPath));

            string fullDest = Path.GetFullPath(destinationPath);
            if (string.Equals(scan.SourcePath, fullDest, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("원본 파일과 다른 경로로 복사본을 저장해야 합니다.");
            }

            var selected = (itemsToRemove ?? Enumerable.Empty<DuplicateChapterItem>())
                .Where(x => x != null && x.IsSelected)
                .OrderBy(x => x.StartLineIndex)
                .ToList();

            var skipLine = new bool[scan.RawLines.Count];
            int removedLines = 0;

            foreach (var item in selected)
            {
                int start = Math.Max(0, item.StartLineIndex);
                int end = Math.Min(scan.RawLines.Count, item.EndLineIndex);
                for (int i = start; i < end; i++)
                {
                    if (!skipLine[i])
                    {
                        skipLine[i] = true;
                        removedLines++;
                    }
                }
            }

            string destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            using (var fs = new FileStream(fullDest, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(fs, scan.DetectedEncoding, 65536))
            {
                for (int i = 0; i < scan.RawLines.Count; i++)
                {
                    if ((i & 4095) == 0)
                        ct.ThrowIfCancellationRequested();

                    if (!skipLine[i])
                    {
                        writer.Write(scan.RawLines[i]);
                    }
                }
                writer.Flush();
            }

            long outputBytes = new FileInfo(fullDest).Length;
            return new DuplicateSaveResult
            {
                OutputPath = fullDest,
                RemovedChapters = selected.Count,
                RemovedLines = removedLines,
                OriginalBytes = scan.OriginalBytes,
                OutputBytes = outputBytes
            };
        }

        private DuplicateSaveResult ApplyWithBackupInternal(
            DuplicateScanResult scan,
            IEnumerable<DuplicateChapterItem> itemsToRemove,
            CancellationToken ct)
        {
            if (scan == null)
                throw new ArgumentNullException(nameof(scan));

            string sourcePath = Path.GetFullPath(scan.SourcePath);
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("원본 파일을 찾을 수 없습니다.", sourcePath);

            // 1. 필수 백업 먼저 생성 (백업 실패 시 원본을 절대 건드리지 않음)
            string backupPath = BuildBackupPath(sourcePath);
            File.Copy(sourcePath, backupPath, overwrite: false);

            // 2. 임시 파일에 중복 제거 결과 작성
            string tempPath = sourcePath + ".dedup." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                DuplicateSaveResult tempResult = SaveInternal(scan, tempPath, itemsToRemove, ct);

                // 3. 원본 파일 교체
                File.Copy(tempPath, sourcePath, overwrite: true);

                long finalBytes = new FileInfo(sourcePath).Length;
                return new DuplicateSaveResult
                {
                    OutputPath = sourcePath,
                    BackupPath = backupPath,
                    RemovedChapters = tempResult.RemovedChapters,
                    RemovedLines = tempResult.RemovedLines,
                    OriginalBytes = scan.OriginalBytes,
                    OutputBytes = finalBytes
                };
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // 임시 파일 정리 실패는 무시
                }
            }
        }

        private static Encoding DetectFileEncoding(string filePath, out string displayName)
        {
            const int sampleLimit = 65536;
            byte[] buf;
            int read;
            long fileLen;

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                fileLen = fs.Length;
                int toRead = (int)Math.Min(sampleLimit, fileLen);
                buf = new byte[toRead];
                read = 0;
                while (read < toRead)
                {
                    int n = fs.Read(buf, read, toRead - read);
                    if (n <= 0)
                        break;
                    read += n;
                }
            }

            if (read >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
            {
                displayName = "UTF-8 (BOM)";
                return new UTF8Encoding(true, false);
            }

            int validLen = read;
            if (fileLen > read)
            {
                int back = 0;
                while (back < 3 && validLen - back - 1 >= 0 && (buf[validLen - back - 1] & 0xC0) == 0x80)
                    back++;
                if (validLen - back - 1 >= 0 && (buf[validLen - back - 1] & 0x80) != 0)
                    validLen = validLen - back - 1;
            }

            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                strictUtf8.GetString(buf, 0, validLen);
                displayName = "UTF-8";
                return new UTF8Encoding(false, false);
            }
            catch (DecoderFallbackException)
            {
                displayName = "CP949";
                return Encoding.GetEncoding(949);
            }
        }

        private static List<string> ReadAllLinesPreservingEndings(string filePath, Encoding encoding, CancellationToken ct)
        {
            string fullText;
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs, encoding, false, 65536))
            {
                fullText = reader.ReadToEnd();
            }

            var lines = new List<string>();
            int pos = 0;
            int len = fullText.Length;

            while (pos < len)
            {
                if ((lines.Count & 4095) == 0)
                    ct.ThrowIfCancellationRequested();

                int lf = fullText.IndexOf('\n', pos);
                if (lf < 0)
                {
                    lines.Add(fullText.Substring(pos));
                    break;
                }

                lines.Add(fullText.Substring(pos, lf - pos + 1));
                pos = lf + 1;
            }

            if (lines.Count == 0)
                lines.Add(string.Empty);

            return lines;
        }

        private static List<ChapterSection> ExtractChapters(List<string> rawLines, CancellationToken ct)
        {
            var headerIndices = new List<int>();
            var headerTitles = new List<string>();

            for (int i = 0; i < rawLines.Count; i++)
            {
                if ((i & 4095) == 0)
                    ct.ThrowIfCancellationRequested();

                string trimmed = rawLines[i].Trim();
                if (trimmed.Length == 0 || trimmed.Length > 65)
                    continue;

                if (IsChapterHeader(rawLines, i, trimmed))
                {
                    headerIndices.Add(i);
                    headerTitles.Add(trimmed);
                }
            }

            var chapters = new List<ChapterSection>(headerIndices.Count);
            using (var sha = SHA256.Create())
            {
                for (int k = 0; k < headerIndices.Count; k++)
                {
                    ct.ThrowIfCancellationRequested();

                    int start = headerIndices[k];
                    int end = (k + 1 < headerIndices.Count) ? headerIndices[k + 1] : rawLines.Count;

                    var bodyLines = new List<string>();
                    int charCount = 0;
                    for (int i = start + 1; i < end; i++)
                    {
                        string norm = NormalizeLine(rawLines[i]);
                        if (norm.Length == 0)
                            continue;
                        bodyLines.Add(norm);
                        charCount += norm.Length;
                    }

                    string joinedBody = string.Join("\n", bodyLines);
                    byte[] hashBytes = sha.ComputeHash(Encoding.UTF8.GetBytes(joinedBody));

                    chapters.Add(new ChapterSection
                    {
                        Title = headerTitles[k],
                        NormalizedTitle = NormalizeChapterTitle(headerTitles[k]),
                        StartLineIndex = start,
                        EndLineIndex = end,
                        BodyCharCount = charCount,
                        BodyHash = BytesToHex(hashBytes),
                        NormalizedBodyLines = bodyLines.ToArray()
                    });
                }
            }

            return chapters;
        }

        private static bool IsChapterHeader(List<string> rawLines, int index, string trimmed)
        {
            if (StandardChapterRegex.IsMatch(trimmed))
            {
                return true;
            }

            if (StandaloneNumberRegex.IsMatch(trimmed))
            {
                // 숫자만 있는 줄은 뒤에 바로 구분선(* * *, ===, --- 등)이 올 때만 회차 헤더로 인정
                int limit = Math.Min(index + 5, rawLines.Count);
                for (int j = index + 1; j < limit; j++)
                {
                    string nextTrimmed = rawLines[j].Trim();
                    if (nextTrimmed.Length == 0)
                        continue;

                    return SeparatorLineRegex.IsMatch(nextTrimmed);
                }
            }

            return false;
        }

        private static List<DuplicateChapterItem> FindDuplicates(List<ChapterSection> chapters, CancellationToken ct)
        {
            var duplicates = new List<DuplicateChapterItem>();
            var markedDuplicate = new bool[chapters.Count];

            // 1차: 본문 해시 완전 일치 (제목 표기가 조금 달라도 중복 회차 탐지)
            var firstByHash = new Dictionary<string, ChapterSection>(StringComparer.Ordinal);
            for (int i = 0; i < chapters.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ChapterSection ch = chapters[i];
                if (ch.BodyCharCount < MinBodyCharsForHashMatch)
                    continue;

                ChapterSection existing;
                if (firstByHash.TryGetValue(ch.BodyHash, out existing))
                {
                    markedDuplicate[i] = true;
                    duplicates.Add(CreateDuplicateItem(existing, ch, 1.0, "완전 일치"));
                }
                else
                {
                    firstByHash[ch.BodyHash] = ch;
                }
            }

            // 2차: 같은 제목으로 묶인 회차 중 유사도 85% 이상 탐지 (오탈자/공백 차이 보정)
            var firstByTitle = new Dictionary<string, ChapterSection>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < chapters.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (markedDuplicate[i])
                    continue;

                ChapterSection ch = chapters[i];
                if (ch.BodyCharCount < MinBodyCharsForHashMatch || string.IsNullOrEmpty(ch.NormalizedTitle))
                    continue;

                ChapterSection existing;
                if (firstByTitle.TryGetValue(ch.NormalizedTitle, out existing))
                {
                    double sim = ComputeLineSetJaccard(existing.NormalizedBodyLines, ch.NormalizedBodyLines);
                    if (sim >= MinTitleMatchSimilarity)
                    {
                        markedDuplicate[i] = true;
                        duplicates.Add(CreateDuplicateItem(existing, ch, sim, "유사 회차"));
                    }
                }
                else
                {
                    firstByTitle[ch.NormalizedTitle] = ch;
                }
            }

            duplicates.Sort((a, b) => a.StartLineIndex.CompareTo(b.StartLineIndex));
            return duplicates;
        }

        private static DuplicateChapterItem CreateDuplicateItem(
            ChapterSection original,
            ChapterSection duplicate,
            double similarity,
            string matchType)
        {
            return new DuplicateChapterItem
            {
                IsSelected = true,
                Title = duplicate.Title,
                OriginalStartLine = original.StartLineIndex + 1,
                DuplicateStartLine = duplicate.StartLineIndex + 1,
                DuplicateEndLine = duplicate.EndLineIndex,
                StartLineIndex = duplicate.StartLineIndex,
                EndLineIndex = duplicate.EndLineIndex,
                LineCount = duplicate.LineCount,
                Similarity = similarity,
                MatchType = matchType
            };
        }

        private static string NormalizeLine(string rawLine)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
                return string.Empty;
            return WhitespaceRegex.Replace(trimmed, " ");
        }

        private static string NormalizeChapterTitle(string title)
        {
            string collapsed = WhitespaceRegex.Replace(title.Trim(), " ");
            if (StandaloneNumberRegex.IsMatch(collapsed))
            {
                int number;
                if (int.TryParse(collapsed, out number))
                    return number.ToString();
            }
            return collapsed;
        }

        private static double ComputeLineSetJaccard(string[] a, string[] b)
        {
            if (a.Length == 0 && b.Length == 0)
                return 1.0;
            if (a.Length == 0 || b.Length == 0)
                return 0.0;

            var setA = new HashSet<string>(a, StringComparer.Ordinal);
            var setB = new HashSet<string>(b, StringComparer.Ordinal);

            int intersection = 0;
            foreach (string line in setA)
            {
                if (setB.Contains(line))
                    intersection++;
            }

            int union = setA.Count + setB.Count - intersection;
            return union > 0 ? (double)intersection / union : 0.0;
        }

        private static string BytesToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("X2"));
            }
            return sb.ToString();
        }
    }
}
