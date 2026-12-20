using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SnapRead.Core
{
    public sealed class TocEntry
    {
        public string Title { get; set; }
        public long ByteOffset { get; set; }
        public string PositionPercent { get; set; }
    }

    /// <summary>
    /// 정규식 패턴(제N장, N화, Chapter, 프롤로그 등)으로 대용량 텍스트의 챕터/목차 위치를 비동기 추출합니다.
    /// </summary>
    public sealed class TocExtractor
    {
        private static readonly Regex ChapterRegex = new Regex(
            @"^(?:제\s*\d+\s*[장화회편부절권].*|\d+\s*[화회권장편](?:[\.\s:\-].*|$)|(?:Chapter|CHAPTER|Part|PART|Episode|EPISODE)\s+\d+.*|(?:프롤로그|에필로그|외전|Prologue|Epilogue|PROLOGUE|EPILOGUE)(?:[\s:\.\-].*|$)|[\[<【「].{1,40}[\]>】」])$",
            RegexOptions.Compiled);

        public Task<List<TocEntry>> ExtractAsync(FastFileReader reader, int maxEntries, CancellationToken ct)
        {
            return Task.Run(() =>
            {
                var entries = new List<TocEntry>();
                if (reader == null || reader.TotalBytes == 0)
                    return entries;

                const int blockSize = 524288; // 512KB
                long offset = reader.ContentStartOffset;
                long lastMatchedOffset = -1;

                while (offset < reader.TotalBytes && entries.Count < maxEntries)
                {
                    ct.ThrowIfCancellationRequested();

                    var chunk = reader.ReadChunk(offset, blockSize);
                    if (chunk.RawBytes.Length == 0)
                        break;

                    string text = chunk.Text;
                    int[] charToByte = null;

                    int lineStart = 0;
                    int scanEnd = text.Length;

                    // If not EOF, stop at the last newline so the last partial line is cleanly scanned in the next chunk
                    long nextChunkOffset = chunk.EndOffset;
                    if (chunk.EndOffset < reader.TotalBytes)
                    {
                        int lastNl = text.LastIndexOf('\n');
                        int lastRawNl = Array.LastIndexOf(chunk.RawBytes, (byte)'\n');
                        if (lastNl > 0 && lastRawNl >= 0)
                        {
                            scanEnd = lastNl + 1;
                            nextChunkOffset = chunk.StartOffset + lastRawNl + 1;
                        }
                    }

                    while (lineStart < scanEnd && entries.Count < maxEntries)
                    {
                        int nl = text.IndexOf('\n', lineStart, scanEnd - lineStart);
                        int lineEnd = nl >= 0 ? nl : scanEnd;
                        int len = lineEnd - lineStart;

                        if (len > 0 && len <= 80)
                        {
                            string line = text.Substring(lineStart, len).Trim();
                            if (line.Length >= 2 && line.Length <= 65 && ChapterRegex.IsMatch(line))
                            {
                                if (charToByte == null)
                                    charToByte = FastFileReader.BuildCharToByteMap(text, reader.CurrentEncoding);

                                long lineByteOffset = chunk.StartOffset + charToByte[lineStart];
                                if (lineByteOffset > lastMatchedOffset)
                                {
                                    lastMatchedOffset = lineByteOffset;
                                    double pct = reader.TotalBytes > 0
                                        ? (lineByteOffset * 100.0 / reader.TotalBytes)
                                        : 0.0;

                                    entries.Add(new TocEntry
                                    {
                                        Title = line,
                                        ByteOffset = lineByteOffset,
                                        PositionPercent = pct.ToString("F1") + "%"
                                    });
                                }
                            }
                        }

                        lineStart = nl >= 0 ? nl + 1 : scanEnd;
                    }

                    if (nextChunkOffset <= offset)
                        break;
                    offset = nextChunkOffset;
                }

                return entries;
            }, ct);
        }
    }
}
