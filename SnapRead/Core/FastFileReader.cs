using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SnapRead.Core
{
    /// <summary>
    /// 멀티바이트 경계가 보정된 파일 청크 읽기 결과.
    /// </summary>
    public sealed class TextChunk
    {
        public long StartOffset { get; set; }
        public long EndOffset { get; set; }
        public string Text { get; set; }
        public byte[] RawBytes { get; set; }
    }

    /// <summary>
    /// 본문 스트림 검색 결과 항목.
    /// </summary>
    public sealed class SearchMatch
    {
        public long ByteOffset { get; set; }
        public string Preview { get; set; }
        public string PositionPercent { get; set; }
    }

    /// <summary>
    /// MemoryMappedFile 기반 대용량 텍스트 고속 청크 로더 및 UTF-8/CP949 인코딩 감지기.
    /// 전체 파일을 메모리에 올리지 않고 현재 위치 기준 64KB 단위로 즉시 읽습니다.
    /// </summary>
    public sealed class FastFileReader : IDisposable
    {
        public const int DefaultChunkSize = 65536; // 64KB
        public const int CodePageUtf8 = 65001;
        public const int CodePageCp949 = 949;
        public const long MaxMemoryLoadBytes = 512L * 1024 * 1024; // 512MB

        private readonly object _lifecycleLock = new object();
        private FileStream _fileStream;
        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _viewAccessor;
        private byte[] _memoryBuffer;
        private bool _disposed;

        public string FilePath { get; private set; }
        public string FileName { get; private set; }
        public long TotalBytes { get; private set; }
        public string BookId { get; private set; }
        public bool HasUtf8Bom { get; private set; }
        public int EncodingCodePage { get; private set; }
        public Encoding CurrentEncoding { get; private set; }
        public bool IsInMemory { get; private set; }

        public long ContentStartOffset
        {
            get { return (EncodingCodePage == CodePageUtf8 && HasUtf8Bom) ? 3L : 0L; }
        }

        public string EncodingDisplayName
        {
            get { return EncodingCodePage == CodePageUtf8 ? "UTF-8" : "CP949"; }
        }

        public FastFileReader(string filePath, int? preferredCodePage = null, bool loadInMemory = false)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentNullException(nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException("텍스트 파일을 찾을 수 없습니다.", filePath);

            FilePath = Path.GetFullPath(filePath);
            FileName = Path.GetFileName(FilePath);

            try
            {
                _fileStream = new FileStream(
                    FilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                TotalBytes = _fileStream.Length;

                if (loadInMemory && TotalBytes > 0 && TotalBytes <= MaxMemoryLoadBytes)
                {
                    try
                    {
                        _memoryBuffer = ReadStreamFully(_fileStream, (int)TotalBytes);
                        IsInMemory = true;
                        _fileStream.Dispose();
                        _fileStream = null;
                    }
                    catch (OutOfMemoryException)
                    {
                        _memoryBuffer = null;
                        IsInMemory = false;
                        _fileStream.Position = 0;
                    }
                }
                else if (loadInMemory && TotalBytes == 0)
                {
                    IsInMemory = true;
                }

                if (_memoryBuffer == null && TotalBytes > 0)
                {
                    _mmf = MemoryMappedFile.CreateFromFile(
                        _fileStream,
                        null,
                        0,
                        MemoryMappedFileAccess.Read,
                        HandleInheritability.None,
                        true);

                    // Reuse a single lazy-paged view accessor for fast zero-churn random reads
                    if (TotalBytes <= MaxMemoryLoadBytes)
                    {
                        try
                        {
                            _viewAccessor = _mmf.CreateViewAccessor(0, TotalBytes, MemoryMappedFileAccess.Read);
                        }
                        catch
                        {
                            _viewAccessor = null;
                        }
                    }
                }

                BookId = ComputeBookId();
                int detected = DetectEncodingInternal();

                if (preferredCodePage.HasValue && (preferredCodePage.Value == CodePageUtf8 || preferredCodePage.Value == CodePageCp949))
                {
                    SetEncoding(preferredCodePage.Value);
                }
                else
                {
                    SetEncoding(detected);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void SetEncoding(int codePage)
        {
            if (codePage == CodePageCp949)
            {
                EncodingCodePage = CodePageCp949;
                CurrentEncoding = Encoding.GetEncoding(CodePageCp949);
            }
            else
            {
                EncodingCodePage = CodePageUtf8;
                CurrentEncoding = new UTF8Encoding(false, false);
            }
        }

        public void ToggleEncoding()
        {
            SetEncoding(EncodingCodePage == CodePageUtf8 ? CodePageCp949 : CodePageUtf8);
        }

        /// <summary>
        /// 파일 크기와 앞부분 16KB의 SHA-256 해시를 조합해 경로 변경에도 유지되는 BookId를 생성합니다.
        /// </summary>
        private string ComputeBookId()
        {
            int sampleSize = (int)Math.Min(TotalBytes, 16384L);
            byte[] sample = sampleSize > 0 ? ReadRawBytes(0, sampleSize) : new byte[0];

            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(sample);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("X2"));
                }
                return TotalBytes.ToString() + "_" + sb.ToString();
            }
        }

        /// <summary>
        /// BOM(EF BB BF) 확인 및 앞부분 16KB 엄격 UTF-8 검증을 통해 UTF-8 / CP949를 자동 판별합니다.
        /// </summary>
        private int DetectEncodingInternal()
        {
            HasUtf8Bom = false;
            if (TotalBytes == 0)
                return CodePageUtf8;

            int sampleSize = (int)Math.Min(TotalBytes, 16384L);
            byte[] sample = ReadRawBytes(0, sampleSize);

            if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
            {
                HasUtf8Bom = true;
                return CodePageUtf8;
            }

            int validLen = sample.Length;
            if (TotalBytes > sampleSize)
            {
                validLen = TrimIncompleteTrailingUtf8(sample, validLen);
            }

            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                strictUtf8.GetString(sample, 0, validLen);
                return CodePageUtf8;
            }
            catch (DecoderFallbackException)
            {
                return CodePageCp949;
            }
        }

        public byte[] ReadRawBytes(long offset, int count)
        {
            if (count <= 0 || TotalBytes == 0 || offset >= TotalBytes)
                return new byte[0];

            if (offset < 0)
                offset = 0;

            int actualCount = (int)Math.Min(count, TotalBytes - offset);
            if (actualCount <= 0)
                return new byte[0];

            lock (_lifecycleLock)
            {
                if (_disposed)
                    return new byte[0];

                if (_memoryBuffer != null)
                {
                    int available = _memoryBuffer.Length - (int)offset;
                    if (available <= 0)
                        return new byte[0];
                    int copyLen = Math.Min(actualCount, available);
                    byte[] memSlice = new byte[copyLen];
                    Buffer.BlockCopy(_memoryBuffer, (int)offset, memSlice, 0, copyLen);
                    return memSlice;
                }

                if (_mmf == null)
                    return new byte[0];

                try
                {
                    byte[] buffer = new byte[actualCount];
                    if (_viewAccessor != null)
                    {
                        _viewAccessor.ReadArray(offset, buffer, 0, actualCount);
                        return buffer;
                    }

                    using (var accessor = _mmf.CreateViewAccessor(offset, actualCount, MemoryMappedFileAccess.Read))
                    {
                        accessor.ReadArray(0, buffer, 0, actualCount);
                        return buffer;
                    }
                }
                catch (ObjectDisposedException)
                {
                    return new byte[0];
                }
                catch (IOException)
                {
                    // 외장 드라이브 분리 또는 일시적 파일 접근 오류 시 빈 배열 반환으로 비정상 종료 방지
                    return new byte[0];
                }
                catch (UnauthorizedAccessException)
                {
                    return new byte[0];
                }
            }
        }

        /// <summary>
        /// 임의의 바이트 오프셋이 멀티바이트 문자 중간에 걸리지 않도록 앞쪽(오른쪽) 문자 경계로 보정합니다.
        /// </summary>
        public long AlignOffsetForward(long offset)
        {
            if (TotalBytes == 0)
                return 0;

            long minStart = ContentStartOffset;
            if (offset <= minStart)
                return minStart;
            if (offset >= TotalBytes)
                return TotalBytes;

            if (EncodingCodePage == CodePageUtf8)
            {
                byte[] probe = ReadRawBytes(offset, 4);
                int shift = 0;
                while (shift < probe.Length && (probe[shift] & 0xC0) == 0x80)
                {
                    shift++;
                }
                return Math.Min(TotalBytes, offset + shift);
            }
            else
            {
                return AlignCp949Offset(offset, forward: true);
            }
        }

        public long AlignOffsetBackward(long offset)
        {
            if (TotalBytes == 0)
                return 0;

            long minStart = ContentStartOffset;
            if (offset <= minStart)
                return minStart;
            if (offset >= TotalBytes)
                return TotalBytes;

            if (EncodingCodePage == CodePageUtf8)
            {
                long probeStart = Math.Max(minStart, offset - 3);
                int probeLen = (int)(offset - probeStart + 1);
                byte[] probe = ReadRawBytes(probeStart, probeLen);
                int idx = probe.Length - 1;
                while (idx > 0 && (probe[idx] & 0xC0) == 0x80)
                {
                    idx--;
                }
                return probeStart + idx;
            }
            else
            {
                return AlignCp949Offset(offset, forward: false);
            }
        }

        private long AlignCp949Offset(long offset, bool forward)
        {
            long windowStart = Math.Max(0L, offset - 512);
            int windowLen = (int)Math.Min(TotalBytes - windowStart, (offset - windowStart) + 4);
            byte[] buf = ReadRawBytes(windowStart, windowLen);
            if (buf.Length == 0)
                return offset;

            int targetIdx = Math.Min(buf.Length, (int)(offset - windowStart));

            // CP949 후속 바이트는 0x41~0x5A, 0x61~0x7A, 0x81~0xFE 뿐이므로 0x41 미만 바이트(공백/개행/숫자/기호)는 항상 1바이트 동기화 지점
            int syncIdx = 0;
            for (int i = targetIdx - 1; i >= 0; i--)
            {
                if (buf[i] < 0x41)
                {
                    syncIdx = i + 1;
                    break;
                }
                if (buf[i] < 0x80 && i > 0 && buf[i - 1] < 0x80)
                {
                    syncIdx = i;
                    break;
                }
            }

            int pos = syncIdx;
            int prevPos = syncIdx;
            while (pos < targetIdx && pos < buf.Length)
            {
                prevPos = pos;
                byte b = buf[pos];
                if (b < 0x80)
                {
                    pos += 1;
                }
                else if (IsCp949LeadByte(b) && pos + 1 < buf.Length && IsCp949TrailByte(buf[pos + 1]))
                {
                    pos += 2;
                }
                else
                {
                    pos += 1;
                }
            }

            if (pos == targetIdx)
                return offset;

            // targetIdx fell in the middle of a 2-byte character [prevPos, prevPos+1]
            return forward ? Math.Min(TotalBytes, windowStart + pos) : (windowStart + prevPos);
        }

        /// <summary>
        /// 지정 오프셋부터 최대 maxBytes(기본 64KB)를 읽어 시작/끝 멀티바이트 경계를 보정한 문자열 청크를 반환합니다.
        /// </summary>
        public TextChunk ReadChunk(long startOffset, int maxBytes = DefaultChunkSize)
        {
            if (TotalBytes == 0)
            {
                return new TextChunk
                {
                    StartOffset = 0,
                    EndOffset = 0,
                    Text = string.Empty,
                    RawBytes = new byte[0]
                };
            }

            long alignedStart = AlignOffsetForward(startOffset);
            if (alignedStart >= TotalBytes)
            {
                return new TextChunk
                {
                    StartOffset = TotalBytes,
                    EndOffset = TotalBytes,
                    Text = string.Empty,
                    RawBytes = new byte[0]
                };
            }

            byte[] raw = ReadRawBytes(alignedStart, maxBytes);
            int validLen = raw.Length;

            if (alignedStart + validLen < TotalBytes)
            {
                if (EncodingCodePage == CodePageUtf8)
                {
                    validLen = TrimIncompleteTrailingUtf8(raw, validLen);
                }
                else
                {
                    validLen = TrimIncompleteTrailingCp949(raw, validLen);
                }
            }

            if (validLen < raw.Length)
            {
                byte[] trimmed = new byte[validLen];
                Buffer.BlockCopy(raw, 0, trimmed, 0, validLen);
                raw = trimmed;
            }

            string decoded = CurrentEncoding.GetString(raw, 0, raw.Length);
            return new TextChunk
            {
                StartOffset = alignedStart,
                EndOffset = alignedStart + raw.Length,
                Text = decoded,
                RawBytes = raw
            };
        }

        public TextChunk ReadBackwardChunk(long endOffset, int maxBytes = DefaultChunkSize)
        {
            if (TotalBytes == 0)
            {
                return new TextChunk
                {
                    StartOffset = 0,
                    EndOffset = 0,
                    Text = string.Empty,
                    RawBytes = new byte[0]
                };
            }

            long alignedEnd = AlignOffsetBackward(Math.Min(TotalBytes, endOffset));
            long minStart = ContentStartOffset;
            if (alignedEnd <= minStart)
            {
                return new TextChunk
                {
                    StartOffset = minStart,
                    EndOffset = minStart,
                    Text = string.Empty,
                    RawBytes = new byte[0]
                };
            }

            long rawStart = Math.Max(minStart, alignedEnd - maxBytes);
            long alignedStart = AlignOffsetForward(rawStart);
            if (alignedStart >= alignedEnd)
            {
                alignedStart = minStart;
            }

            int byteCount = (int)(alignedEnd - alignedStart);
            byte[] raw = ReadRawBytes(alignedStart, byteCount);
            string decoded = CurrentEncoding.GetString(raw, 0, raw.Length);

            return new TextChunk
            {
                StartOffset = alignedStart,
                EndOffset = alignedStart + raw.Length,
                Text = decoded,
                RawBytes = raw
            };
        }

        public string GetPreviewAt(long offset, int maxChars = 40)
        {
            var chunk = ReadChunk(offset, 512);
            if (string.IsNullOrEmpty(chunk.Text))
                return "(빈 내용)";

            string cleaned = chunk.Text.Replace("\r", " ").Replace("\n", " ").Trim();
            while (cleaned.Contains("  "))
            {
                cleaned = cleaned.Replace("  ", " ");
            }
            if (cleaned.Length > maxChars)
                return cleaned.Substring(0, maxChars) + "...";
            return string.IsNullOrEmpty(cleaned) ? "(공백)" : cleaned;
        }

        /// <summary>
        /// 512KB 블록 스트리밍 방식으로 대용량 파일 전체에서 키워드 일치 위치(바이트 오프셋)를 비동기 검색합니다.
        /// </summary>
        public Task<List<SearchMatch>> SearchAllAsync(string keyword, int maxResults, CancellationToken ct)
        {
            return Task.Run(() =>
            {
                var results = new List<SearchMatch>();
                if (string.IsNullOrEmpty(keyword) || TotalBytes == 0)
                    return results;

                const int blockSize = 524288; // 512KB per scan step
                int overlap = Math.Max(256, Encoding.UTF8.GetByteCount(keyword) * 4);
                long offset = ContentStartOffset;
                long lastMatchedOffset = -1;

                while (offset < TotalBytes && results.Count < maxResults)
                {
                    ct.ThrowIfCancellationRequested();

                    var chunk = ReadChunk(offset, blockSize);
                    if (chunk.RawBytes.Length == 0)
                        break;

                    string text = chunk.Text;
                    int searchIdx = 0;
                    int[] charToByteMap = null;

                    while (searchIdx < text.Length && results.Count < maxResults)
                    {
                        int found = text.IndexOf(keyword, searchIdx, StringComparison.OrdinalIgnoreCase);
                        if (found < 0)
                            break;

                        if (charToByteMap == null)
                        {
                            charToByteMap = BuildCharToByteMap(text, CurrentEncoding);
                        }

                        long matchByteOffset = chunk.StartOffset + charToByteMap[found];
                        if (matchByteOffset > lastMatchedOffset)
                        {
                            lastMatchedOffset = matchByteOffset;
                            int snippetStart = Math.Max(0, found - 18);
                            int snippetLen = Math.Min(text.Length - snippetStart, keyword.Length + 46);
                            string snippet = text.Substring(snippetStart, snippetLen)
                                .Replace("\r", " ")
                                .Replace("\n", " ")
                                .Trim();

                            double pct = TotalBytes > 0 ? (matchByteOffset * 100.0 / TotalBytes) : 0.0;
                            results.Add(new SearchMatch
                            {
                                ByteOffset = matchByteOffset,
                                Preview = snippet,
                                PositionPercent = pct.ToString("F1") + "%"
                            });
                        }

                        searchIdx = found + Math.Max(1, keyword.Length);
                    }

                    if (chunk.EndOffset >= TotalBytes)
                        break;

                    long nextOffset = chunk.EndOffset - overlap;
                    if (nextOffset <= offset)
                        nextOffset = chunk.EndOffset;
                    offset = nextOffset;
                }

                return results;
            }, ct);
        }

        private static byte[] s_cp949ByteLengths;
        private static readonly object s_cp949TableLock = new object();

        /// <summary>
        /// CP949 BMP 문자(0x0000~0xFFFF)별 인코딩 바이트 길이(1 또는 2) 고속 조회 테이블을 초기화합니다.
        /// 매 문자마다 Encoding.GetByteCount 가상 메서드를 호출하는 오버헤드를 제거합니다.
        /// </summary>
        private static byte[] GetCp949ByteLengthTable(Encoding cp949)
        {
            if (s_cp949ByteLengths != null)
                return s_cp949ByteLengths;

            lock (s_cp949TableLock)
            {
                if (s_cp949ByteLengths != null)
                    return s_cp949ByteLengths;

                byte[] table = new byte[65536];
                char[] buf = new char[1];
                for (int c = 0; c < 65536; c++)
                {
                    if (c < 0x80)
                    {
                        table[c] = 1;
                    }
                    else if (c >= 0xD800 && c <= 0xDFFF)
                    {
                        table[c] = 1;
                    }
                    else
                    {
                        buf[0] = (char)c;
                        table[c] = (byte)cp949.GetByteCount(buf, 0, 1);
                    }
                }

                s_cp949ByteLengths = table;
                return table;
            }
        }

        /// <summary>
        /// 디코딩된 문자열의 각 문자 인덱스가 원본 바이트 배열 내 어느 상대 오프셋에서 시작하는지 매핑 테이블을 생성합니다.
        /// UTF-8 비트 연산 분기 및 CP949 룩업 테이블을 통해 대용량 청크에서도 초고속으로 동작합니다.
        /// </summary>
        public static int[] BuildCharToByteMap(string text, Encoding encoding)
        {
            if (string.IsNullOrEmpty(text))
                return new int[] { 0 };

            int[] map = new int[text.Length + 1];
            int bytePos = 0;

            if (encoding == null || encoding.CodePage == CodePageUtf8)
            {
                // UTF-8 고속 분기: Encoding.GetByteCount 호출 없이 코드포인트 범위로 바이트 길이 산출
                for (int i = 0; i < text.Length; i++)
                {
                    map[i] = bytePos;
                    char c = text[i];

                    if (c < 0x80)
                    {
                        bytePos += 1;
                    }
                    else if (c < 0x800)
                    {
                        bytePos += 2;
                    }
                    else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        map[i + 1] = bytePos;
                        bytePos += 4;
                        i++;
                    }
                    else
                    {
                        bytePos += 3;
                    }
                }

                map[text.Length] = bytePos;
                return map;
            }

            if (encoding.CodePage == CodePageCp949)
            {
                // CP949 고속 분기: 사전 계산된 64KB 룩업 테이블로 O(1) 바이트 길이 조회
                byte[] cp949Table = GetCp949ByteLengthTable(encoding);
                char[] surrogatePair = null;
                for (int i = 0; i < text.Length; i++)
                {
                    map[i] = bytePos;
                    char c = text[i];

                    if (c < 0x80)
                    {
                        bytePos += 1;
                    }
                    else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        if (surrogatePair == null)
                            surrogatePair = new char[2];
                        surrogatePair[0] = c;
                        surrogatePair[1] = text[i + 1];
                        int bytes = encoding.GetByteCount(surrogatePair, 0, 2);
                        map[i + 1] = bytePos;
                        bytePos += bytes;
                        i++;
                    }
                    else
                    {
                        bytePos += cp949Table[c];
                    }
                }

                map[text.Length] = bytePos;
                return map;
            }

            char[] oneChar = new char[1];
            char[] pair = new char[2];

            for (int i = 0; i < text.Length; i++)
            {
                map[i] = bytePos;
                char c = text[i];

                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    pair[0] = c;
                    pair[1] = text[i + 1];
                    int bytes = encoding.GetByteCount(pair, 0, 2);
                    map[i + 1] = bytePos;
                    bytePos += bytes;
                    i++;
                }
                else
                {
                    if (c < 0x80)
                    {
                        bytePos += 1;
                    }
                    else
                    {
                        oneChar[0] = c;
                        bytePos += encoding.GetByteCount(oneChar, 0, 1);
                    }
                }
            }

            map[text.Length] = bytePos;
            return map;
        }

        private static int TrimIncompleteTrailingUtf8(byte[] data, int length)
        {
            if (length <= 0)
                return 0;

            int checkStart = Math.Max(0, length - 3);
            for (int i = length - 1; i >= checkStart; i--)
            {
                byte b = data[i];
                if ((b & 0x80) == 0)
                {
                    // ASCII byte: complete
                    return length;
                }
                if ((b & 0xC0) == 0xC0)
                {
                    // Lead byte of multi-byte UTF-8 sequence
                    int expectedLen = 1;
                    if ((b & 0xE0) == 0xC0) expectedLen = 2;
                    else if ((b & 0xF0) == 0xE0) expectedLen = 3;
                    else if ((b & 0xF8) == 0xF0) expectedLen = 4;

                    int remaining = length - i;
                    if (remaining < expectedLen)
                    {
                        return i;
                    }
                    return length;
                }
            }

            return length;
        }

        private static int TrimIncompleteTrailingCp949(byte[] data, int length)
        {
            if (length <= 0)
                return 0;

            int pos = 0;
            while (pos < length)
            {
                byte b = data[pos];
                if (b < 0x80)
                {
                    pos += 1;
                }
                else if (IsCp949LeadByte(b))
                {
                    if (pos + 1 >= length)
                    {
                        // Incomplete 2-byte sequence at the end
                        return pos;
                    }
                    if (IsCp949TrailByte(data[pos + 1]))
                    {
                        pos += 2;
                    }
                    else
                    {
                        pos += 1;
                    }
                }
                else
                {
                    pos += 1;
                }
            }

            return length;
        }

        private static bool IsCp949LeadByte(byte b)
        {
            return b >= 0x81 && b <= 0xFE;
        }

        private static bool IsCp949TrailByte(byte b)
        {
            return (b >= 0x41 && b <= 0x5A)
                || (b >= 0x61 && b <= 0x7A)
                || (b >= 0x81 && b <= 0xFE);
        }

        /// <summary>
        /// 실행 중 메모리 전체 로드 모드와 MemoryMappedFile 모드를 동적으로 전환합니다.
        /// </summary>
        public bool SetMemoryMode(bool loadInMemory)
        {
            lock (_lifecycleLock)
            {
                if (_disposed)
                    return false;

                if (TotalBytes == 0)
                {
                    IsInMemory = loadInMemory;
                    return true;
                }

                if (loadInMemory)
                {
                    if (_memoryBuffer != null)
                    {
                        IsInMemory = true;
                        return true;
                    }

                    if (TotalBytes > MaxMemoryLoadBytes)
                        return false;

                    try
                    {
                        byte[] buf = new byte[TotalBytes];
                        if (_viewAccessor != null)
                        {
                            _viewAccessor.ReadArray(0, buf, 0, (int)TotalBytes);
                        }
                        else if (_fileStream != null)
                        {
                            _fileStream.Position = 0;
                            buf = ReadStreamFully(_fileStream, (int)TotalBytes);
                        }
                        else
                        {
                            buf = File.ReadAllBytes(FilePath);
                        }

                        _memoryBuffer = buf;
                        IsInMemory = true;
                        ReleaseDiskHandlesUnsafe();
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }
                else
                {
                    if (_memoryBuffer == null)
                    {
                        IsInMemory = false;
                        return true;
                    }

                    try
                    {
                        if (!File.Exists(FilePath))
                            return false;

                        _fileStream = new FileStream(
                            FilePath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete);

                        _mmf = MemoryMappedFile.CreateFromFile(
                            _fileStream,
                            null,
                            0,
                            MemoryMappedFileAccess.Read,
                            HandleInheritability.None,
                            true);

                        if (TotalBytes <= MaxMemoryLoadBytes)
                        {
                            try
                            {
                                _viewAccessor = _mmf.CreateViewAccessor(0, TotalBytes, MemoryMappedFileAccess.Read);
                            }
                            catch
                            {
                                _viewAccessor = null;
                            }
                        }

                        _memoryBuffer = null;
                        IsInMemory = false;
                        return true;
                    }
                    catch
                    {
                        ReleaseDiskHandlesUnsafe();
                        return false;
                    }
                }
            }
        }

        private static byte[] ReadStreamFully(FileStream stream, int length)
        {
            byte[] buffer = new byte[length];
            int totalRead = 0;
            while (totalRead < length)
            {
                int read = stream.Read(buffer, totalRead, length - totalRead);
                if (read <= 0)
                    break;
                totalRead += read;
            }
            if (totalRead < length)
            {
                byte[] exact = new byte[totalRead];
                Buffer.BlockCopy(buffer, 0, exact, 0, totalRead);
                return exact;
            }
            return buffer;
        }

        private void ReleaseDiskHandlesUnsafe()
        {
            try
            {
                if (_viewAccessor != null)
                {
                    _viewAccessor.Dispose();
                    _viewAccessor = null;
                }
            }
            catch { }

            try
            {
                if (_mmf != null)
                {
                    _mmf.Dispose();
                    _mmf = null;
                }
            }
            catch { }

            try
            {
                if (_fileStream != null)
                {
                    _fileStream.Dispose();
                    _fileStream = null;
                }
            }
            catch { }
        }

        public void Dispose()
        {
            lock (_lifecycleLock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                _memoryBuffer = null;
                ReleaseDiskHandlesUnsafe();
            }
        }
    }
}
