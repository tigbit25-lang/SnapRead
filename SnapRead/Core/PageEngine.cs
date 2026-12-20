using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace SnapRead.Core
{
    /// <summary>
    /// 페이지 조판에 필요한 화면 크기, 글꼴, 줄 간격, DPI 및 텍스트 정제 옵션 설정.
    /// </summary>
    public sealed class PageLayoutSettings
    {
        private static string s_cachedFontName;
        private static Typeface s_cachedTypeface;
        private static readonly object s_typefaceLock = new object();

        public double ColumnWidth { get; set; }
        public double ColumnHeight { get; set; }
        public string FontFamilyName { get; set; } = "Malgun Gothic";
        public double FontSize { get; set; } = 17.0;
        public double LineHeight { get; set; } = 29.75;
        public double PixelsPerDip { get; set; } = 1.0;
        public bool IsTwoColumn { get; set; }
        public bool CompressBlankLines { get; set; }
        public bool AutoIndentParagraphs { get; set; }

        /// <summary>
        /// 레이아웃/글꼴/필터/인코딩 조합을 고유 문자열 키로 직렬화하여 캐시 유효성 검증에 사용합니다.
        /// </summary>
        public string GetCacheKey(int encodingCodePage)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:F2}|{1:F2}|{2}|{3:F2}|{4:F2}|{5:F3}|{6}|{7}|{8}|{9}",
                ColumnWidth,
                ColumnHeight,
                FontFamilyName ?? string.Empty,
                FontSize,
                LineHeight,
                PixelsPerDip,
                IsTwoColumn ? 1 : 0,
                CompressBlankLines ? 1 : 0,
                AutoIndentParagraphs ? 1 : 0,
                encodingCodePage);
        }

        /// <summary>
        /// 동일 글꼴명에 대해 Typeface 인스턴스를 캐싱하여 반복 할당을 방지하고, 손상된 글꼴 지정 시 기본 글꼴로 안전하게 복구합니다.
        /// </summary>
        public Typeface CreateTypeface()
        {
            string targetFont = string.IsNullOrWhiteSpace(FontFamilyName) ? "Malgun Gothic" : FontFamilyName;

            lock (s_typefaceLock)
            {
                if (s_cachedTypeface != null && string.Equals(s_cachedFontName, targetFont, StringComparison.Ordinal))
                {
                    return s_cachedTypeface;
                }

                Typeface created;
                try
                {
                    created = new Typeface(
                        new FontFamily(targetFont),
                        FontStyles.Normal,
                        FontWeights.Normal,
                        FontStretches.Normal);
                }
                catch
                {
                    created = new Typeface(
                        new FontFamily("Malgun Gothic"),
                        FontStyles.Normal,
                        FontWeights.Normal,
                        FontStretches.Normal);
                }

                s_cachedFontName = targetFont;
                s_cachedTypeface = created;
                return created;
            }
        }
    }

    public sealed class PageSlice
    {
        public long StartOffset { get; set; }
        public long EndOffset { get; set; }
        public string DisplayText { get; set; } = string.Empty;
    }

    public sealed class PageSpread
    {
        public long AnchorOffset { get; set; }
        public PageSlice LeftPage { get; set; }
        public PageSlice RightPage { get; set; }
        public bool IsTwoColumn { get; set; }

        public long NextOffset
        {
            get
            {
                if (RightPage != null)
                    return RightPage.EndOffset;
                return LeftPage != null ? LeftPage.EndOffset : AnchorOffset;
            }
        }
    }

    public sealed class PageMapResult
    {
        public List<long> PageOffsets { get; set; } = new List<long>();
        public int CurrentPageNumber { get; set; } = 1;
        public int TotalPages { get; set; } = 1;
        public double ProgressPercent { get; set; }
    }

    /// <summary>
    /// WPF FormattedText를 이용해 기준점(AnchorOffset) 고정 방식으로 1단/2단 페이지를 계산하는 조판 엔진.
    /// 텍스트 정제 필터 적용 시에도 화면 문자 인덱스와 원본 파일 바이트 오프셋을 1:1로 유지합니다.
    /// </summary>
    public sealed class PageEngine
    {
        private sealed class FilteredBlock
        {
            public string DisplayText;
            public long[] CharToRawByteOffset;
        }

        /// <summary>
        /// 현재 AnchorOffset 기준으로 1단 또는 2단(좌/우 페이지) 화면 구성을 계산합니다.
        /// 2단 보기 시 단일 청크와 필터 블록을 좌/우 페이지가 공유하여 I/O 및 조판 비용을 절감합니다.
        /// </summary>
        public PageSpread CalculateSpread(FastFileReader reader, long anchorOffset, PageLayoutSettings settings)
        {
            if (settings == null)
                settings = new PageLayoutSettings();

            if (reader == null || reader.TotalBytes == 0)
            {
                return new PageSpread
                {
                    AnchorOffset = 0,
                    IsTwoColumn = settings.IsTwoColumn,
                    LeftPage = new PageSlice { StartOffset = 0, EndOffset = 0, DisplayText = string.Empty }
                };
            }

            var typeface = settings.CreateTypeface();
            long alignedAnchor = reader.AlignOffsetForward(anchorOffset);
            if (alignedAnchor >= reader.TotalBytes)
            {
                alignedAnchor = CalculatePreviousPageOffset(reader, reader.TotalBytes, settings, settings.IsTwoColumn ? 2 : 1);
            }

            int chunkSize = settings.IsTwoColumn ? 49152 : 32768;
            var chunk = reader.ReadChunk(alignedAnchor, chunkSize);
            if (string.IsNullOrEmpty(chunk.Text))
            {
                return new PageSpread
                {
                    AnchorOffset = alignedAnchor,
                    IsTwoColumn = settings.IsTwoColumn,
                    LeftPage = new PageSlice { StartOffset = alignedAnchor, EndOffset = alignedAnchor, DisplayText = string.Empty }
                };
            }

            bool chunkReachesEof = chunk.EndOffset >= reader.TotalBytes;
            var block = BuildFilteredBlock(
                chunk.Text,
                chunk.StartOffset,
                reader.CurrentEncoding,
                settings.CompressBlankLines,
                settings.AutoIndentParagraphs);

            int leftNextCursor;
            var left = SlicePageFromBlock(block, 0, settings, typeface, chunkReachesEof, out leftNextCursor);
            PageSlice right = null;

            if (settings.IsTwoColumn && left.EndOffset < reader.TotalBytes)
            {
                if (leftNextCursor < block.DisplayText.Length)
                {
                    int rightNextCursor;
                    var candidateRight = SlicePageFromBlock(block, leftNextCursor, settings, typeface, chunkReachesEof, out rightNextCursor);
                    // Reuse the same filtered block unless the right page hit the end of a non-EOF chunk
                    if (chunkReachesEof || rightNextCursor < block.DisplayText.Length)
                    {
                        right = candidateRight;
                    }
                    else
                    {
                        right = CalculateSinglePage(reader, left.EndOffset, settings, typeface, FastFileReader.DefaultChunkSize);
                    }
                }
                else
                {
                    right = CalculateSinglePage(reader, left.EndOffset, settings, typeface, FastFileReader.DefaultChunkSize);
                }
            }

            return new PageSpread
            {
                AnchorOffset = alignedAnchor,
                LeftPage = left,
                RightPage = right,
                IsTwoColumn = settings.IsTwoColumn
            };
        }

        public PageSlice CalculateSinglePage(FastFileReader reader, long startOffset, PageLayoutSettings settings)
        {
            if (settings == null)
                settings = new PageLayoutSettings();
            return CalculateSinglePage(reader, startOffset, settings, settings.CreateTypeface(), FastFileReader.DefaultChunkSize);
        }

        private PageSlice CalculateSinglePage(FastFileReader reader, long startOffset, PageLayoutSettings settings, Typeface typeface, int chunkSize)
        {
            if (reader == null || reader.TotalBytes == 0 || startOffset >= reader.TotalBytes)
            {
                return new PageSlice
                {
                    StartOffset = Math.Min(startOffset, reader != null ? reader.TotalBytes : 0),
                    EndOffset = Math.Min(startOffset, reader != null ? reader.TotalBytes : 0),
                    DisplayText = string.Empty
                };
            }

            var chunk = reader.ReadChunk(startOffset, chunkSize);
            if (string.IsNullOrEmpty(chunk.Text))
            {
                return new PageSlice
                {
                    StartOffset = chunk.StartOffset,
                    EndOffset = chunk.EndOffset,
                    DisplayText = string.Empty
                };
            }

            var block = BuildFilteredBlock(
                chunk.Text,
                chunk.StartOffset,
                reader.CurrentEncoding,
                settings.CompressBlankLines,
                settings.AutoIndentParagraphs);

            int unusedCursor;
            return SlicePageFromBlock(block, 0, settings, typeface, chunk.EndOffset >= reader.TotalBytes, out unusedCursor);
        }

        /// <summary>
        /// 현재 위치 이전 64KB 청크를 역탐색하여 정확히 pagesBack(1단: 1, 2단: 2) 페이지 앞의 시작 오프셋을 찾습니다.
        /// </summary>
        public long CalculatePreviousPageOffset(FastFileReader reader, long currentAnchorOffset, PageLayoutSettings settings, int pagesBack)
        {
            List<long> unused;
            return CalculatePreviousPageOffsetWithHistory(reader, currentAnchorOffset, settings, pagesBack, out unused);
        }

        /// <summary>
        /// 현재 위치 이전 64KB 청크를 역탐색하여 이전 페이지 시작 오프셋과 함께, 청크 내 계산된 이전 스프레드 오프셋 체인도 반환합니다.
        /// </summary>
        public long CalculatePreviousPageOffsetWithHistory(
            FastFileReader reader,
            long currentAnchorOffset,
            PageLayoutSettings settings,
            int pagesBack,
            out List<long> spreadAnchorChain,
            int backwardChunkSize = FastFileReader.DefaultChunkSize)
        {
            spreadAnchorChain = null;
            if (settings == null)
                settings = new PageLayoutSettings();

            if (reader == null || reader.TotalBytes == 0)
                return 0;

            long minStart = reader.ContentStartOffset;
            if (currentAnchorOffset <= minStart)
                return minStart;

            int count = Math.Max(1, pagesBack);
            var backChunk = reader.ReadBackwardChunk(currentAnchorOffset, backwardChunkSize);
            if (string.IsNullOrEmpty(backChunk.Text))
                return minStart;

            var block = BuildFilteredBlock(
                backChunk.Text,
                backChunk.StartOffset,
                reader.CurrentEncoding,
                settings.CompressBlankLines,
                settings.AutoIndentParagraphs);

            int startIdx = 0;
            if (backChunk.StartOffset > minStart)
            {
                // Start paginating from the first clean newline so line wraps align naturally
                int firstNl = block.DisplayText.IndexOf('\n');
                if (firstNl >= 0 && firstNl + 1 < block.DisplayText.Length)
                {
                    startIdx = firstNl + 1;
                }
            }

            var typeface = settings.CreateTypeface();
            var pageStarts = new List<long>();
            int cursor = startIdx;
            int safety = 0;

            while (cursor < block.DisplayText.Length && safety++ < 200)
            {
                long pageStartByte = block.CharToRawByteOffset[cursor];
                if (pageStartByte >= currentAnchorOffset)
                    break;

                pageStarts.Add(pageStartByte);
                int nextCursor = FindNextCursorInBlock(block, cursor, settings, typeface, isEndOfFile: false);
                if (nextCursor <= cursor)
                    nextCursor = cursor + 1;

                cursor = nextCursor;
            }

            if (pageStarts.Count == 0)
                return minStart;

            int targetIdx = Math.Max(0, pageStarts.Count - count);

            // Build ordered spread anchor chain (oldest -> newest) for caching backward steps
            spreadAnchorChain = new List<long>();
            for (int idx = targetIdx % count; idx <= targetIdx; idx += count)
            {
                spreadAnchorChain.Add(pageStarts[idx]);
            }
            if (spreadAnchorChain.Count == 0 || spreadAnchorChain[spreadAnchorChain.Count - 1] != pageStarts[targetIdx])
            {
                spreadAnchorChain.Add(pageStarts[targetIdx]);
            }

            return pageStarts[targetIdx];
        }

        public long CalculateNextLineOffset(FastFileReader reader, long currentAnchorOffset, PageLayoutSettings settings)
        {
            if (reader == null || reader.TotalBytes == 0 || currentAnchorOffset >= reader.TotalBytes)
                return currentAnchorOffset;

            var oneLineSettings = new PageLayoutSettings
            {
                ColumnWidth = settings.ColumnWidth,
                ColumnHeight = Math.Max(settings.LineHeight * 1.15, settings.FontSize * 1.3),
                FontFamilyName = settings.FontFamilyName,
                FontSize = settings.FontSize,
                LineHeight = settings.LineHeight,
                PixelsPerDip = settings.PixelsPerDip,
                IsTwoColumn = false,
                CompressBlankLines = settings.CompressBlankLines,
                AutoIndentParagraphs = settings.AutoIndentParagraphs
            };

            var slice = CalculateSinglePage(reader, currentAnchorOffset, oneLineSettings, oneLineSettings.CreateTypeface(), 4096);
            return slice.EndOffset > currentAnchorOffset ? slice.EndOffset : currentAnchorOffset;
        }

        public long CalculatePreviousLineOffset(FastFileReader reader, long currentAnchorOffset, PageLayoutSettings settings)
        {
            if (reader == null || reader.TotalBytes == 0)
                return 0;

            long minStart = reader.ContentStartOffset;
            if (currentAnchorOffset <= minStart)
                return minStart;

            var oneLineSettings = new PageLayoutSettings
            {
                ColumnWidth = settings.ColumnWidth,
                ColumnHeight = Math.Max(settings.LineHeight * 1.15, settings.FontSize * 1.3),
                FontFamilyName = settings.FontFamilyName,
                FontSize = settings.FontSize,
                LineHeight = settings.LineHeight,
                PixelsPerDip = settings.PixelsPerDip,
                IsTwoColumn = false,
                CompressBlankLines = settings.CompressBlankLines,
                AutoIndentParagraphs = settings.AutoIndentParagraphs
            };

            List<long> unused;
            return CalculatePreviousPageOffsetWithHistory(reader, currentAnchorOffset, oneLineSettings, 1, out unused, backwardChunkSize: 8192);
        }

        /// <summary>
        /// 백그라운드 스레드에서 전체 파일의 페이지 오프셋 맵과 현재 페이지/진행률(%)을 비동기 산출합니다.
        /// </summary>
        public Task<PageMapResult> BuildPageMapAsync(
            FastFileReader reader,
            long currentAnchorOffset,
            long estimatedBytesPerPage,
            bool isTwoColumn,
            CancellationToken ct)
        {
            return Task.Run(() =>
            {
                var result = new PageMapResult();
                if (reader == null || reader.TotalBytes == 0)
                {
                    result.PageOffsets.Add(0);
                    result.CurrentPageNumber = 1;
                    result.TotalPages = 1;
                    result.ProgressPercent = 0;
                    return result;
                }

                long step = Math.Max(128L, estimatedBytesPerPage);
                long minStart = reader.ContentStartOffset;
                long total = reader.TotalBytes;

                // Build estimated page start offsets across the entire file without blocking disk I/O
                long offset = minStart;
                int maxEstimatedPages = 200000;
                while (offset < total && result.PageOffsets.Count < maxEstimatedPages)
                {
                    ct.ThrowIfCancellationRequested();
                    result.PageOffsets.Add(offset);
                    long next = offset + step;
                    if (next >= total)
                        break;
                    offset = next;
                }

                if (result.PageOffsets.Count == 0)
                    result.PageOffsets.Add(minStart);

                int totalPages = result.PageOffsets.Count;
                int idx = result.PageOffsets.BinarySearch(currentAnchorOffset);
                int currentPage;
                if (idx >= 0)
                {
                    currentPage = idx + 1;
                }
                else
                {
                    int insertPos = ~idx;
                    currentPage = Math.Max(1, Math.Min(totalPages, insertPos));
                }

                double pct = total > minStart
                    ? Math.Min(100.0, Math.Max(0.0, (currentAnchorOffset - minStart) * 100.0 / (total - minStart)))
                    : 100.0;

                result.CurrentPageNumber = currentPage;
                result.TotalPages = totalPages;
                result.ProgressPercent = pct;
                return result;
            }, ct);
        }

        private PageSlice SlicePageFromBlock(FilteredBlock block, int startIdx, PageLayoutSettings settings, Typeface typeface, bool isEndOfFile, out int nextCursor)
        {
            if (startIdx >= block.DisplayText.Length)
            {
                nextCursor = block.DisplayText.Length;
                long endByte = block.CharToRawByteOffset[block.DisplayText.Length];
                return new PageSlice
                {
                    StartOffset = endByte,
                    EndOffset = endByte,
                    DisplayText = string.Empty
                };
            }

            nextCursor = FindNextCursorInBlock(block, startIdx, settings, typeface, isEndOfFile);
            int displayLen = Math.Max(1, nextCursor - startIdx);

            // Trim trailing single newline from display text so TextBlock doesn't add an extra blank line
            int visualLen = displayLen;
            while (visualLen > 0 && block.DisplayText[startIdx + visualLen - 1] == '\n')
            {
                visualLen--;
            }

            return new PageSlice
            {
                StartOffset = block.CharToRawByteOffset[startIdx],
                EndOffset = block.CharToRawByteOffset[Math.Min(nextCursor, block.DisplayText.Length)],
                DisplayText = block.DisplayText.Substring(startIdx, visualLen)
            };
        }

        /// <summary>
        /// 한 컬럼 높이에 들어가는 최대 문자 끝 인덱스를 개행 상한 캡핑 + 이진 탐색으로 고속 산출합니다.
        /// </summary>
        private int FindNextCursorInBlock(FilteredBlock block, int startIdx, PageLayoutSettings settings, Typeface typeface, bool isEndOfFile)
        {
            string full = block.DisplayText;
            int remaining = full.Length - startIdx;
            if (remaining <= 0)
                return full.Length;

            double safeFontSize = (double.IsNaN(settings.FontSize) || double.IsInfinity(settings.FontSize) || settings.FontSize <= 1.0)
                ? 17.0
                : settings.FontSize;
            double safeLineHeight = (double.IsNaN(settings.LineHeight) || double.IsInfinity(settings.LineHeight) || settings.LineHeight <= 1.0)
                ? safeFontSize * 1.5
                : settings.LineHeight;
            double maxWidth = (double.IsNaN(settings.ColumnWidth) || double.IsInfinity(settings.ColumnWidth))
                ? 360.0
                : Math.Max(80.0, settings.ColumnWidth);
            double maxHeight = (double.IsNaN(settings.ColumnHeight) || double.IsInfinity(settings.ColumnHeight))
                ? 400.0
                : Math.Max(safeLineHeight, settings.ColumnHeight - 2.0);

            int maxVisualLines = Math.Max(1, (int)Math.Floor(maxHeight / safeLineHeight) + 1);

            // 1단계 고속 상한 캡핑: 한 페이지에는 절대 maxVisualLines개 이상의 강제 개행(\n)이 들어갈 수 없음.
            // 대사가 많은 소설에서 불필요하게 수천 자를 FormattedText로 측정하는 비용을 대폭 제거합니다.
            int newlineCapLen = remaining;
            int newlineCount = 0;
            for (int i = startIdx; i < full.Length; i++)
            {
                if (full[i] == '\n')
                {
                    newlineCount++;
                    if (newlineCount > maxVisualLines)
                    {
                        newlineCapLen = (i - startIdx) + 1;
                        break;
                    }
                }
            }

            int approxCharsPerLine = Math.Max(8, (int)(maxWidth / (safeFontSize * 0.55)));
            int heuristicUpper = Math.Max(128, approxCharsPerLine * (maxVisualLines + 1) * 2);
            int upperLimit = Math.Min(newlineCapLen, heuristicUpper);

            // 만약 개행 캡핑에 걸리지 않았는데 upperLimit 전체가 한 페이지에 들어간다면 범위를 확장
            while (upperLimit < newlineCapLen && MeasureHeight(full.Substring(startIdx, upperLimit), typeface, safeFontSize, safeLineHeight, settings.PixelsPerDip, maxWidth) <= maxHeight)
            {
                upperLimit = Math.Min(newlineCapLen, upperLimit * 2);
            }

            if (upperLimit == remaining && MeasureHeight(full.Substring(startIdx, remaining), typeface, safeFontSize, safeLineHeight, settings.PixelsPerDip, maxWidth) <= maxHeight)
            {
                return full.Length;
            }

            // 2단계: 보장 하한(lo) 계산 — 전각 한글(폭 <= 1.15 * FontSize) 기준으로 1줄당 최소 들어가는 글자 수 활용
            int guaranteedCharsFirstLine = Math.Max(1, (int)(maxWidth / (safeFontSize * 1.2)));
            int lo = Math.Min(upperLimit, guaranteedCharsFirstLine);
            int hi = upperLimit;
            int best = 1;

            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) / 2);
                double h = MeasureHeight(full.Substring(startIdx, mid), typeface, safeFontSize, safeLineHeight, settings.PixelsPerDip, maxWidth);
                if (h <= maxHeight)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            int cut = startIdx + best;

            // 단어 중간 절단 방지: 페이지 경계 직전 20자 이내에 공백이 있으면 공백 다음으로 줄바꿈 정렬
            if (cut < full.Length && !char.IsWhiteSpace(full[cut]) && !char.IsWhiteSpace(full[cut - 1]))
            {
                int lookbackLimit = Math.Max(startIdx + 1, cut - 20);
                for (int i = cut - 1; i >= lookbackLimit; i--)
                {
                    if (char.IsWhiteSpace(full[i]))
                    {
                        cut = i + 1;
                        break;
                    }
                }
            }

            // 페이지 끝 바로 다음 문자가 개행이면 현재 페이지에서 소비해 다음 페이지 첫 줄 빈 줄 발생 방지
            if (cut < full.Length && full[cut] == '\n')
            {
                cut++;
            }

            // 원본 바이트 오프셋이 반드시 전진하도록 보장 (무한 제자리 페이지 방지)
            long startByte = block.CharToRawByteOffset[startIdx];
            while (cut < full.Length && block.CharToRawByteOffset[cut] <= startByte)
            {
                cut++;
            }

            return Math.Min(full.Length, Math.Max(startIdx + 1, cut));
        }

        private static double MeasureHeight(
            string text,
            Typeface typeface,
            double fontSize,
            double lineHeight,
            double pixelsPerDip,
            double maxWidth)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            double safeDip = (double.IsNaN(pixelsPerDip) || double.IsInfinity(pixelsPerDip) || pixelsPerDip <= 0)
                ? 1.0
                : pixelsPerDip;

            var ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                Brushes.Black,
                null,
                TextFormattingMode.Display,
                safeDip);

            ft.MaxTextWidth = maxWidth;
            ft.LineHeight = lineHeight;
            ft.Trimming = TextTrimming.None;
            return ft.Height;
        }

        private static FilteredBlock BuildFilteredBlock(
            string rawText,
            long chunkStartByteOffset,
            Encoding encoding,
            bool compressBlankLines,
            bool autoIndentParagraphs)
        {
            int[] rawCharToByte = FastFileReader.BuildCharToByteMap(rawText, encoding);

            var sb = new StringBuilder(rawText.Length + 256);
            var map = new List<long>(rawText.Length + 257);

            int consecutiveNewlines = 0;
            bool atLineStart = true;

            for (int i = 0; i < rawText.Length; i++)
            {
                char c = rawText[i];
                long bytePos = chunkStartByteOffset + rawCharToByte[i];

                if (c == '\r')
                {
                    // Normalize \r\n or lone \r into \n
                    if (i + 1 < rawText.Length && rawText[i + 1] == '\n')
                    {
                        i++;
                    }
                    consecutiveNewlines++;
                    atLineStart = true;

                    if (compressBlankLines && consecutiveNewlines > 2)
                        continue;

                    sb.Append('\n');
                    map.Add(bytePos);
                    continue;
                }

                if (c == '\n')
                {
                    consecutiveNewlines++;
                    atLineStart = true;

                    if (compressBlankLines && consecutiveNewlines > 2)
                        continue;

                    sb.Append('\n');
                    map.Add(bytePos);
                    continue;
                }

                // 빈 줄 압축(화면 전용): 공백/탭/전각공백만 있는 줄은 빈 줄로 간주해 공백 문자를 건너뜀
                // (원본 파일은 변경하지 않으며, 표시 문자열에서만 제외되어 바이트 오프셋 매핑은 그대로 유지됨)
                if (compressBlankLines && atLineStart && char.IsWhiteSpace(c))
                {
                    int j = i;
                    while (j < rawText.Length && rawText[j] != '\r' && rawText[j] != '\n' && char.IsWhiteSpace(rawText[j]))
                        j++;

                    if (j < rawText.Length && (rawText[j] == '\r' || rawText[j] == '\n'))
                    {
                        i = j - 1;
                        continue;
                    }
                }

                consecutiveNewlines = 0;

                if (atLineStart)
                {
                    atLineStart = false;
                    if (autoIndentParagraphs && ShouldAutoIndentChar(c))
                    {
                        sb.Append('\u3000'); // Full-width space
                        map.Add(bytePos);
                    }
                }

                sb.Append(c);
                map.Add(bytePos);
            }

            long finalBytePos = chunkStartByteOffset + rawCharToByte[rawText.Length];
            map.Add(finalBytePos);

            return new FilteredBlock
            {
                DisplayText = sb.ToString(),
                CharToRawByteOffset = map.ToArray()
            };
        }

        private static bool ShouldAutoIndentChar(char firstChar)
        {
            if (char.IsWhiteSpace(firstChar) || firstChar == '\u3000')
                return false;

            switch (firstChar)
            {
                case '"':
                case '\'':
                case '「':
                case '『':
                case '“':
                case '‘':
                case '(':
                case '[':
                case '<':
                case '-':
                case '*':
                case '=':
                case '#':
                    return false;
                default:
                    return true;
            }
        }
    }

    /// <summary>
    /// 탭별로 최근 방문/계산된 페이지 스프레드와 이전 페이지 오프셋 연결을 메모리에 보관하는 LRU 캐시.
    /// 레이아웃 설정이나 인코딩이 변경되면 자동으로 초기화됩니다.
    /// </summary>
    public sealed class PageSpreadCache
    {
        private readonly object _lock = new object();
        private readonly int _maxSpreads;
        private readonly int _maxOffsetLinks;
        private readonly Dictionary<long, LinkedListNode<KeyValuePair<long, PageSpread>>> _spreadMap =
            new Dictionary<long, LinkedListNode<KeyValuePair<long, PageSpread>>>();
        private readonly LinkedList<KeyValuePair<long, PageSpread>> _lruList =
            new LinkedList<KeyValuePair<long, PageSpread>>();
        private readonly Dictionary<long, long> _prevAnchorByNextOffset = new Dictionary<long, long>();
        private readonly Queue<long> _offsetLinkOrder = new Queue<long>();
        private string _layoutKey;

        public int CachedSpreadCount
        {
            get { lock (_lock) { return _spreadMap.Count; } }
        }

        public int CachedLinkCount
        {
            get { lock (_lock) { return _prevAnchorByNextOffset.Count; } }
        }

        public PageSpreadCache(int maxSpreads = 200, int maxOffsetLinks = 1000)
        {
            _maxSpreads = Math.Max(1, maxSpreads);
            _maxOffsetLinks = Math.Max(1, maxOffsetLinks);
        }

        public void Clear()
        {
            lock (_lock)
            {
                ClearUnsafe();
            }
        }

        private void ClearUnsafe()
        {
            _spreadMap.Clear();
            _lruList.Clear();
            _prevAnchorByNextOffset.Clear();
            _offsetLinkOrder.Clear();
            _layoutKey = null;
        }

        private void EnsureLayoutKeyUnsafe(string layoutKey)
        {
            if (!string.Equals(_layoutKey, layoutKey, StringComparison.Ordinal))
            {
                ClearUnsafe();
                _layoutKey = layoutKey;
            }
        }

        public bool TryGetSpread(long anchorOffset, string layoutKey, out PageSpread spread)
        {
            lock (_lock)
            {
                EnsureLayoutKeyUnsafe(layoutKey);
                LinkedListNode<KeyValuePair<long, PageSpread>> node;
                if (_spreadMap.TryGetValue(anchorOffset, out node))
                {
                    _lruList.Remove(node);
                    _lruList.AddFirst(node);
                    spread = node.Value.Value;
                    return true;
                }

                spread = null;
                return false;
            }
        }

        public bool ContainsSpread(long anchorOffset, string layoutKey)
        {
            lock (_lock)
            {
                return string.Equals(_layoutKey, layoutKey, StringComparison.Ordinal)
                    && _spreadMap.ContainsKey(anchorOffset);
            }
        }

        public void StoreSpread(PageSpread spread, string layoutKey)
        {
            if (spread == null)
                return;

            lock (_lock)
            {
                EnsureLayoutKeyUnsafe(layoutKey);

                LinkedListNode<KeyValuePair<long, PageSpread>> existing;
                if (_spreadMap.TryGetValue(spread.AnchorOffset, out existing))
                {
                    _lruList.Remove(existing);
                    existing.Value = new KeyValuePair<long, PageSpread>(spread.AnchorOffset, spread);
                    _lruList.AddFirst(existing);
                }
                else
                {
                    var node = new LinkedListNode<KeyValuePair<long, PageSpread>>(
                        new KeyValuePair<long, PageSpread>(spread.AnchorOffset, spread));
                    _lruList.AddFirst(node);
                    _spreadMap[spread.AnchorOffset] = node;

                    while (_spreadMap.Count > _maxSpreads && _lruList.Last != null)
                    {
                        var last = _lruList.Last;
                        _lruList.RemoveLast();
                        _spreadMap.Remove(last.Value.Key);
                    }
                }

                if (spread.NextOffset > spread.AnchorOffset)
                {
                    RecordLinkUnsafe(spread.NextOffset, spread.AnchorOffset);
                }
            }
        }

        public bool TryGetPreviousAnchor(long currentAnchorOffset, string layoutKey, out long prevAnchorOffset)
        {
            lock (_lock)
            {
                EnsureLayoutKeyUnsafe(layoutKey);
                return _prevAnchorByNextOffset.TryGetValue(currentAnchorOffset, out prevAnchorOffset);
            }
        }

        public void RecordPreviousChain(IList<long> spreadAnchorChain, long endAnchorOffset, string layoutKey)
        {
            if (spreadAnchorChain == null || spreadAnchorChain.Count == 0)
                return;

            lock (_lock)
            {
                EnsureLayoutKeyUnsafe(layoutKey);

                for (int i = 1; i < spreadAnchorChain.Count; i++)
                {
                    if (spreadAnchorChain[i] > spreadAnchorChain[i - 1])
                    {
                        RecordLinkUnsafe(spreadAnchorChain[i], spreadAnchorChain[i - 1]);
                    }
                }

                long last = spreadAnchorChain[spreadAnchorChain.Count - 1];
                if (endAnchorOffset > last)
                {
                    RecordLinkUnsafe(endAnchorOffset, last);
                }
            }
        }

        private void RecordLinkUnsafe(long nextOffset, long prevAnchorOffset)
        {
            if (!_prevAnchorByNextOffset.ContainsKey(nextOffset))
            {
                _offsetLinkOrder.Enqueue(nextOffset);
                while (_offsetLinkOrder.Count > _maxOffsetLinks)
                {
                    long oldestKey = _offsetLinkOrder.Dequeue();
                    _prevAnchorByNextOffset.Remove(oldestKey);
                }
            }

            _prevAnchorByNextOffset[nextOffset] = prevAnchorOffset;
        }
    }
}
