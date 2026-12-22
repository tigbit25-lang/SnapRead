using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using SnapRead.Core;

namespace SnapRead.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        [STAThread]
        private static int Main()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SnapRead_Tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                RunTest("UTF-8 BOM detection & chunk alignment", () => TestUtf8Bom(tempDir));
                RunTest("UTF-8 no-BOM >16KB split-Hangul detection", () => TestUtf8NoBomLargeSampleBoundary(tempDir));
                RunTest("CP949 auto-detection & multibyte boundary alignment", () => TestCp949DetectionAndAlignment(tempDir));
                RunTest("PageEngine 1-col / 2-col, filters & backward navigation", () => TestPageEngine(tempDir));
                RunTest("PageSpreadCache previous-page memory caching & invalidation", () => TestPageSpreadCache(tempDir));
                RunTest("TocExtractor & SearchAllAsync accuracy", () => TestTocAndSearch(tempDir));
                RunTest("LocalStorageManager persistence & 20-book history limit", () => TestLocalStorage(tempDir));
                RunTest("20MB large file open & chunk speed", () => TestLargeFilePerformance(tempDir));
                RunTest("ThemeSettingsWindow instantiation & live apply", TestThemeSettingsWindow);
                RunTest("Edge cases, CP949 lookup table & resilience", () => TestEdgeCasesAndResilience(tempDir));
                RunTest("View-only blank-line compression (original untouched)", () => TestViewOnlyBlankLineCompression(tempDir));
                RunTest("Full-file in-memory load & dynamic mode toggle", () => TestFullFileInMemoryMode(tempDir));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }

            Console.WriteLine();
            Console.WriteLine(string.Format("TOTAL: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action action)
        {
            try
            {
                action();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new Exception(message);
        }

        private static void TestUtf8Bom(string dir)
        {
            string path = Path.Combine(dir, "utf8_bom.txt");
            string content = "프롤로그\r\n한글 테스트 문장입니다. 가나다라마바사아자차카타파하.\r\n";
            File.WriteAllText(path, content, new UTF8Encoding(true));

            using (var reader = new FastFileReader(path))
            {
                Assert(reader.EncodingCodePage == FastFileReader.CodePageUtf8, "Expected UTF-8");
                Assert(reader.HasUtf8Bom, "Expected UTF-8 BOM flag");
                Assert(reader.ContentStartOffset == 3, "Expected ContentStartOffset == 3");

                // Probe mid-character offsets (Korean chars are 3 bytes in UTF-8)
                for (long off = 3; off < reader.TotalBytes; off++)
                {
                    var chunk = reader.ReadChunk(off, 32);
                    Assert(!chunk.Text.Contains("\uFFFD"), "Garbled UTF-8 character at offset " + off);
                }
            }
        }

        private static void TestUtf8NoBomLargeSampleBoundary(string dir)
        {
            string path = Path.Combine(dir, "utf8_nobom_boundary.txt");
            // Create a >20KB UTF-8 file where byte 16384 lands inside a 3-byte Hangul character
            var sb = new StringBuilder();
            sb.Append("A"); // 1 byte shift so 3-byte chars straddle 16384
            for (int i = 0; i < 7000; i++)
            {
                sb.Append("가");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

            using (var reader = new FastFileReader(path))
            {
                Assert(reader.EncodingCodePage == FastFileReader.CodePageUtf8, "Should detect UTF-8 without BOM even when 16KB slices Hangul");
                Assert(!reader.HasUtf8Bom, "Should not have BOM");
            }
        }

        private static void TestCp949DetectionAndAlignment(string dir)
        {
            string path = Path.Combine(dir, "cp949.txt");
            string content = "제1장 강호출도\r\n바람이 차갑게 불어왔다. 주인공은 검을 고쳐 잡았다.\r\n\"누구냐!\"\r\n";
            Encoding cp949 = Encoding.GetEncoding(949);
            File.WriteAllBytes(path, cp949.GetBytes(content));

            using (var reader = new FastFileReader(path))
            {
                Assert(reader.EncodingCodePage == FastFileReader.CodePageCp949, "Expected CP949 auto-detection");
                var full = reader.ReadChunk(0, 4096);
                Assert(full.Text == content, "Decoded CP949 content mismatch");

                // Test every single offset alignment
                for (long off = 0; off < reader.TotalBytes; off++)
                {
                    long fwd = reader.AlignOffsetForward(off);
                    long bwd = reader.AlignOffsetBackward(off);
                    Assert(fwd >= off && fwd <= reader.TotalBytes, "Invalid forward alignment at " + off);
                    Assert(bwd <= off && bwd >= 0, "Invalid backward alignment at " + off);
                    var chunk = reader.ReadChunk(fwd, 17);
                    Assert(!chunk.Text.Contains("\uFFFD"), "Garbled CP949 at offset " + off);
                }

                // Test manual toggle
                reader.ToggleEncoding();
                Assert(reader.EncodingCodePage == FastFileReader.CodePageUtf8, "Toggle to UTF-8 failed");
                reader.ToggleEncoding();
                Assert(reader.EncodingCodePage == FastFileReader.CodePageCp949, "Toggle back to CP949 failed");
            }
        }

        private static void TestPageEngine(string dir)
        {
            string path = Path.Combine(dir, "novel_sample.txt");
            var sb = new StringBuilder();
            for (int i = 1; i <= 120; i++)
            {
                sb.AppendLine("문단 " + i + ": 깊은 산속에 안개가 자욱하게 깔려 있었다. 그는 천천히 발걸음을 옮기며 주위를 살폈다.");
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine();
                sb.AppendLine("\"거기 누구 있소?\"");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

            var engine = new PageEngine();
            using (var reader = new FastFileReader(path))
            {
                var settings = new PageLayoutSettings
                {
                    ColumnWidth = 420,
                    ColumnHeight = 600,
                    FontFamilyName = "Malgun Gothic",
                    FontSize = 17,
                    LineHeight = 29.75,
                    PixelsPerDip = 1.0,
                    IsTwoColumn = true,
                    CompressBlankLines = true,
                    AutoIndentParagraphs = true
                };

                var spread1 = engine.CalculateSpread(reader, 0, settings);
                Assert(spread1.LeftPage != null && !string.IsNullOrEmpty(spread1.LeftPage.DisplayText), "Left page empty");
                Assert(spread1.RightPage != null && !string.IsNullOrEmpty(spread1.RightPage.DisplayText), "Right page empty");
                Assert(spread1.LeftPage.EndOffset == spread1.RightPage.StartOffset, "2-column boundary mismatch");
                Assert(spread1.LeftPage.DisplayText.Contains("\u3000문단 1:"), "Auto-indent should indent narrative paragraph");
                Assert(!spread1.LeftPage.DisplayText.Contains("\u3000\"거기"), "Auto-indent should NOT indent dialogue");
                Assert(!spread1.LeftPage.DisplayText.Contains("\n\n\n"), "CompressBlankLines should collapse 3+ newlines");

                var spread2 = engine.CalculateSpread(reader, spread1.NextOffset, settings);
                Assert(spread2.AnchorOffset == spread1.NextOffset, "Next spread anchor mismatch");
                Assert(spread2.NextOffset > spread2.AnchorOffset, "Spread 2 did not advance");

                long prevOffset = engine.CalculatePreviousPageOffset(reader, spread2.AnchorOffset, settings, 2);
                Assert(prevOffset <= spread1.AnchorOffset + 64, "Backward navigation should return near spread 1");

                long nextLine = engine.CalculateNextLineOffset(reader, 0, settings);
                Assert(nextLine > 0 && nextLine < spread1.LeftPage.EndOffset, "Next line offset invalid");
            }
        }

        private static void TestPageSpreadCache(string dir)
        {
            string path = Path.Combine(dir, "page_cache.txt");
            var sb = new StringBuilder();
            for (int i = 0; i < 400; i++)
            {
                sb.AppendLine("캐시 테스트 문장 번호 " + i + " 입니다. 이전 페이지 이동이 즉시 처리되어야 합니다.");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

            var engine = new PageEngine();
            var cache = new PageSpreadCache(maxSpreads: 4, maxOffsetLinks: 10);
            var settings = new PageLayoutSettings
            {
                ColumnWidth = 360,
                ColumnHeight = 320,
                FontFamilyName = "Malgun Gothic",
                FontSize = 16,
                LineHeight = 26,
                IsTwoColumn = false
            };

            using (var reader = new FastFileReader(path))
            {
                string key = settings.GetCacheKey(reader.EncodingCodePage);

                var s1 = engine.CalculateSpread(reader, 0, settings);
                cache.StoreSpread(s1, key);
                var s2 = engine.CalculateSpread(reader, s1.NextOffset, settings);
                cache.StoreSpread(s2, key);
                var s3 = engine.CalculateSpread(reader, s2.NextOffset, settings);
                cache.StoreSpread(s3, key);

                long prevFrom3;
                Assert(cache.TryGetPreviousAnchor(s3.AnchorOffset, key, out prevFrom3), "Expected cached previous anchor for s3");
                Assert(prevFrom3 == s2.AnchorOffset, "Expected s2 anchor");

                PageSpread cachedS2;
                Assert(cache.TryGetSpread(prevFrom3, key, out cachedS2), "Expected cached spread s2");
                Assert(object.ReferenceEquals(cachedS2, s2), "Expected exact cached spread instance");

                // Backward chain from uncached offset
                System.Collections.Generic.List<long> chain;
                long backOffset = engine.CalculatePreviousPageOffsetWithHistory(reader, s3.NextOffset, settings, 1, out chain);
                Assert(chain != null && chain.Count > 0, "Expected backward chain");
                cache.RecordPreviousChain(chain, s3.NextOffset, key);

                long linkedPrev;
                Assert(cache.TryGetPreviousAnchor(s3.NextOffset, key, out linkedPrev), "Expected recorded backward link");
                Assert(linkedPrev == backOffset, "Expected recorded link to match backOffset");

                // Layout change invalidates cache
                settings.FontSize = 20;
                string newKey = settings.GetCacheKey(reader.EncodingCodePage);
                PageSpread invalidated;
                Assert(!cache.TryGetSpread(s2.AnchorOffset, newKey, out invalidated), "Expected cache invalidation on layout change");

                // LRU eviction test (maxSpreads = 4)
                for (int i = 0; i < 6; i++)
                {
                    cache.StoreSpread(new PageSpread { AnchorOffset = i * 100L, LeftPage = new PageSlice { StartOffset = i * 100L, EndOffset = (i + 1) * 100L } }, newKey);
                }
                Assert(cache.CachedSpreadCount == 4, "Expected LRU cache to stay bounded at 4");
                PageSpread evicted;
                Assert(!cache.TryGetSpread(0, newKey, out evicted), "Expected oldest spread to be evicted");
                PageSpread kept;
                Assert(cache.TryGetSpread(500, newKey, out kept), "Expected newest spread to be kept");

                // Background-thread prefetch verification (ensures FormattedText + PageSpreadCache work off UI thread)
                var bgCache = new PageSpreadCache();
                var bgSettings = new PageLayoutSettings
                {
                    ColumnWidth = 360,
                    ColumnHeight = 320,
                    FontFamilyName = "Malgun Gothic",
                    FontSize = 16,
                    LineHeight = 26,
                    IsTwoColumn = true
                };
                string bgKey = bgSettings.GetCacheKey(reader.EncodingCodePage);
                var current = engine.CalculateSpread(reader, s2.AnchorOffset, bgSettings);
                bgCache.StoreSpread(current, bgKey);

                System.Threading.Tasks.Task.Run(() =>
                {
                    var next = engine.CalculateSpread(reader, current.NextOffset, bgSettings);
                    bgCache.StoreSpread(next, bgKey);
                    System.Collections.Generic.List<long> bgChain;
                    long prevOff = engine.CalculatePreviousPageOffsetWithHistory(reader, current.AnchorOffset, bgSettings, 2, out bgChain);
                    bgCache.RecordPreviousChain(bgChain, current.AnchorOffset, bgKey);
                    var prev = engine.CalculateSpread(reader, prevOff, bgSettings);
                    bgCache.StoreSpread(prev, bgKey);
                }).GetAwaiter().GetResult();

                PageSpread prefetchedNext;
                Assert(bgCache.TryGetSpread(current.NextOffset, bgKey, out prefetchedNext), "Expected background-prefetched next spread");
                long prefetchedPrevAnchor;
                Assert(bgCache.TryGetPreviousAnchor(current.AnchorOffset, bgKey, out prefetchedPrevAnchor), "Expected background-prefetched prev anchor");
                PageSpread prefetchedPrev;
                Assert(bgCache.TryGetSpread(prefetchedPrevAnchor, bgKey, out prefetchedPrev), "Expected background-prefetched prev spread");
            }
        }

        private static void TestTocAndSearch(string dir)
        {
            string path = Path.Combine(dir, "toc_search.txt");
            var sb = new StringBuilder();
            sb.AppendLine("프롤로그");
            sb.AppendLine("여기는 시작 부분입니다. 비밀의 열쇠가 숨겨져 있다.");
            sb.AppendLine();
            sb.AppendLine("제1장 폭풍의 전야");
            sb.AppendLine("먹구름이 몰려오고 있었다.");
            sb.AppendLine();
            sb.AppendLine("제2장 결전");
            sb.AppendLine("마침내 비밀의 열쇠를 찾아냈다!");
            sb.AppendLine();
            sb.AppendLine("Chapter 3 Aftermath");
            sb.AppendLine("Everything became peaceful.");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

            var tocExtractor = new TocExtractor();
            using (var reader = new FastFileReader(path))
            {
                var toc = tocExtractor.ExtractAsync(reader, 100, CancellationToken.None).GetAwaiter().GetResult();
                Assert(toc.Count >= 4, "Expected at least 4 TOC entries, got " + toc.Count);
                Assert(toc.Any(t => t.Title.Contains("프롤로그")), "Missing 프롤로그");
                Assert(toc.Any(t => t.Title.Contains("제1장")), "Missing 제1장");
                Assert(toc.Any(t => t.Title.Contains("제2장")), "Missing 제2장");
                Assert(toc.Any(t => t.Title.Contains("Chapter 3")), "Missing Chapter 3");

                var matches = reader.SearchAllAsync("비밀의 열쇠", 100, CancellationToken.None).GetAwaiter().GetResult();
                Assert(matches.Count == 2, "Expected 2 search matches, got " + matches.Count);

                // Verify byte offset points directly to keyword
                var verifyChunk = reader.ReadChunk(matches[1].ByteOffset, 64);
                Assert(verifyChunk.Text.StartsWith("비밀의 열쇠"), "Search byte offset inaccurate: " + verifyChunk.Text);
            }
        }

        private static void TestLocalStorage(string dir)
        {
            string dataDir = Path.Combine(dir, "Data");
            string bookPath = Path.Combine(dir, "book.txt");
            File.WriteAllText(bookPath, "테스트 소설 내용입니다.", new UTF8Encoding(false));

            var mgr1 = new LocalStorageManager(dataDir);
            Assert(mgr1.Presets.Count == 3, "Expected 3 default presets");

            string bookId;
            using (var reader = new FastFileReader(bookPath))
            {
                bookId = reader.BookId;
                var rec = mgr1.GetOrCreateBook(reader);
                mgr1.UpdateBookProgress(rec, 12, reader.EncodingCodePage);
                mgr1.History.WindowState.ActivePresetIndex = 1;
                mgr1.History.WindowState.LibraryFolderPath = dir;
                mgr1.History.WindowState.IsLibraryPanelOpen = true;
                mgr1.History.WindowState.LibraryPanelWidth = 310;
                mgr1.History.WindowState.IncludeSubfolders = true;
                mgr1.History.WindowState.IsMaximized = true;
                mgr1.History.WindowState.LastOpenedFilePath = bookPath;
                mgr1.History.WindowState.ColumnMode = "Double";
                mgr1.History.WindowState.CompressBlankLines = true;
                mgr1.History.WindowState.AutoIndentParagraphs = true;
                mgr1.History.WindowState.OpenTabPaths.Add(bookPath);
                mgr1.History.WindowState.ActiveTabIndex = 0;
                mgr1.Presets[1].FontSize = 21;
                mgr1.SaveHistory();
                mgr1.SavePresets();
            }

            // Reload from disk
            var mgr2 = new LocalStorageManager(dataDir);
            var reloaded = mgr2.FindBook(bookId);
            Assert(reloaded != null, "Book record not persisted");
            Assert(mgr2.FindBookByPath(bookPath) != null, "FindBookByPath failed");
            Assert(reloaded.AnchorOffset == 12, "AnchorOffset not persisted");
            Assert(mgr2.History.WindowState.ActivePresetIndex == 1, "WindowState preset not persisted");
            Assert(mgr2.History.WindowState.LibraryFolderPath == dir, "LibraryFolderPath not persisted");
            Assert(mgr2.History.WindowState.LibraryPanelWidth == 310, "LibraryPanelWidth not persisted");
            Assert(mgr2.History.WindowState.IncludeSubfolders, "IncludeSubfolders not persisted");
            Assert(mgr2.History.WindowState.IsMaximized, "IsMaximized not persisted");
            Assert(mgr2.History.WindowState.LastOpenedFilePath == bookPath, "LastOpenedFilePath not persisted");
            Assert(mgr2.History.WindowState.OpenTabPaths.Count == 1 && mgr2.History.WindowState.OpenTabPaths[0] == bookPath, "OpenTabPaths not persisted");
            Assert(mgr2.History.WindowState.ColumnMode == "Double", "ColumnMode not persisted");
            Assert(mgr2.History.WindowState.CompressBlankLines && mgr2.History.WindowState.AutoIndentParagraphs, "Filter settings not persisted");
            Assert(Math.Abs(mgr2.Presets[1].FontSize - 21) < 0.01, "Preset FontSize not persisted");

            // Verify history limit is strictly capped at 20 books
            for (int i = 1; i <= 25; i++)
            {
                string p = Path.Combine(dir, "hist_" + i + ".txt");
                File.WriteAllText(p, "히스토리 테스트 파일 번호 " + i, new UTF8Encoding(false));
                using (var r = new FastFileReader(p))
                {
                    var rec = mgr2.GetOrCreateBook(r);
                    mgr2.UpdateBookProgress(rec, i, r.EncodingCodePage);
                }
            }
            mgr2.SaveHistory();
            var mgr3 = new LocalStorageManager(dataDir);
            Assert(mgr3.GetRecentBooks().Count == LocalStorageManager.MaxHistoryCount && LocalStorageManager.MaxHistoryCount == 20,
                "Expected history capped at 20, got " + mgr3.GetRecentBooks().Count);
            Assert(mgr3.GetRecentBooks()[0].FileName == "hist_25.txt", "Most recent book should be first");
        }

        private static void TestLargeFilePerformance(string dir)
        {
            string path = Path.Combine(dir, "large_20mb.txt");
            byte[] lineBytes = Encoding.UTF8.GetBytes("제100화 대용량 성능 테스트 문장입니다. 메모리 맵 파일로 즉시 열려야 합니다.\r\n");
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long written = 0;
                long target = 20L * 1024 * 1024; // 20MB
                while (written < target)
                {
                    fs.Write(lineBytes, 0, lineBytes.Length);
                    written += lineBytes.Length;
                }
            }

            var sw = Stopwatch.StartNew();
            using (var reader = new FastFileReader(path))
            {
                long openMs = sw.ElapsedMilliseconds;
                var midChunk = reader.ReadChunk(reader.TotalBytes / 2, 65536);
                long readMs = sw.ElapsedMilliseconds - openMs;

                Assert(reader.TotalBytes >= 20L * 1024 * 1024, "File size mismatch");
                Assert(!string.IsNullOrEmpty(midChunk.Text) && !midChunk.Text.Contains("\uFFFD"), "Mid-file chunk garbled");
                Assert(openMs < 1000, "Open took too long: " + openMs + "ms");
                Console.WriteLine(string.Format("       (20MB open: {0}ms, mid 64KB chunk read: {1}ms)", openMs, readMs));

                var engine = new PageEngine();
                var map = engine.BuildPageMapAsync(reader, reader.TotalBytes / 2, 2048, true, CancellationToken.None).GetAwaiter().GetResult();
                Assert(map.TotalPages > 5000, "Expected >5000 estimated pages for 20MB file");
                Assert(Math.Abs(map.ProgressPercent - 50.0) < 1.0, "Expected ~50% progress at midpoint");
            }
        }

        private static void TestThemeSettingsWindow()
        {
            var presets = SnapRead.Models.ReaderPreset.CreateDefaults();
            int appliedIndex = -1;
            var win = new SnapRead.Views.ThemeSettingsWindow(presets, 1, idx => appliedIndex = idx);
            Assert(win.SelectedPresetIndex == 1, "Expected initial preset index 1");
            win.Close();
            Assert(appliedIndex == 1, "Expected live apply callback on close/cancel");

            var helpWin = new SnapRead.Views.HelpWindow();
            helpWin.Close();

            var libWin = new SnapRead.Views.FolderLibraryWindow();
            libWin.UpdateData(null, new System.Collections.Generic.List<SnapRead.Views.LibraryFileItem>(), false, null);
            libWin.ForceClose();
        }

        private static void TestEdgeCasesAndResilience(string dir)
        {
            // 1. CP949 fast lookup table exactness vs GetByteCount
            var cp949 = Encoding.GetEncoding(FastFileReader.CodePageCp949);
            string sample = "ABC 가나다라 1234 !@#$ 「대화문」 『특수기호』 漢字 테스트\r\n줄바꿈";
            int[] map = FastFileReader.BuildCharToByteMap(sample, cp949);
            Assert(map[sample.Length] == cp949.GetByteCount(sample), "CP949 total byte count mismatch");
            for (int i = 0; i < sample.Length; i++)
            {
                int expected = cp949.GetByteCount(sample.Substring(0, i));
                Assert(map[i] == expected, "CP949 offset mismatch at char " + i);
            }

            // 2. Empty 0-byte file & post-dispose safety
            string emptyPath = Path.Combine(dir, "empty.txt");
            File.WriteAllBytes(emptyPath, new byte[0]);
            var engine = new PageEngine();
            using (var emptyReader = new FastFileReader(emptyPath))
            {
                var emptySpread = engine.CalculateSpread(emptyReader, 0, null);
                Assert(emptySpread != null && emptySpread.LeftPage.DisplayText == string.Empty, "Expected safe empty spread");
            }

            // 3. Post-dispose CP949 alignment & chunk read safety (no crash)
            string cpPath = Path.Combine(dir, "disposed_cp949.txt");
            File.WriteAllBytes(cpPath, cp949.GetBytes("동해물과 백두산이 마르고 닳도록 하느님이 보우하사"));
            var disposedReader = new FastFileReader(cpPath);
            disposedReader.Dispose();
            var safeChunk = disposedReader.ReadChunk(5, 32);
            Assert(safeChunk != null && safeChunk.RawBytes.Length == 0, "Expected safe empty chunk after Dispose");
            long safeAligned = disposedReader.AlignOffsetForward(5);
            Assert(safeAligned >= 0, "Expected safe alignment after Dispose");

            // 4. Dialogue-heavy short lines newline-cap & extreme/invalid layout settings resilience
            string dlgPath = Path.Combine(dir, "dialogue.txt");
            var sb = new StringBuilder();
            for (int i = 0; i < 200; i++)
            {
                sb.AppendLine("\"짧은 대사 " + i + "\"");
            }
            File.WriteAllText(dlgPath, sb.ToString(), new UTF8Encoding(false));
            using (var dlgReader = new FastFileReader(dlgPath))
            {
                var badSettings = new PageLayoutSettings
                {
                    ColumnWidth = double.NaN,
                    ColumnHeight = -50,
                    FontFamilyName = "NonExistentFont_XYZ_123",
                    FontSize = -5,
                    LineHeight = 0,
                    PixelsPerDip = double.PositiveInfinity,
                    IsTwoColumn = true
                };
                var spread = engine.CalculateSpread(dlgReader, 0, badSettings);
                Assert(spread != null && !string.IsNullOrEmpty(spread.LeftPage.DisplayText), "Expected resilient spread with invalid settings");
                Assert(spread.NextOffset > 0, "Expected forward progress with invalid settings");
            }

            // 5. Corrupted config.json preset sanitization & path dictionary snapshot
            string badDataDir = Path.Combine(dir, "BadConfigData");
            Directory.CreateDirectory(badDataDir);
            File.WriteAllText(
                Path.Combine(badDataDir, "config.json"),
                "[{\"Name\":\"P1\",\"FontSize\":-99,\"LineHeightRatio\":0},{\"Name\":\"P2\",\"FontSize\":999,\"LineHeightRatio\":99},{\"Name\":\"P3\",\"FontFamily\":\"\"}]",
                Encoding.UTF8);
            var storage = new LocalStorageManager(badDataDir);
            Assert(storage.Presets[0].FontSize == 17.0 && storage.Presets[0].LineHeightRatio == 1.75, "Expected sanitized preset 1");
            Assert(storage.Presets[1].FontSize == 17.0 && storage.Presets[1].LineHeightRatio == 1.75, "Expected sanitized preset 2");
            Assert(storage.Presets[2].FontFamily == "Malgun Gothic", "Expected sanitized preset 3 font");

            // 6. 이전 버전 기본 테마의 1회 전환, 사용자 색상 유지
            string legacyDir = Path.Combine(dir, "LegacyThemeData");
            var legacy = new LocalStorageManager(legacyDir);
            legacy.Presets[0].Name = "F1 미색 주간";
            legacy.Presets[0].BackgroundHex = "#F5F1E6";
            legacy.Presets[0].ForegroundHex = "#2B2620";
            legacy.Presets[0].SecondaryForegroundHex = "#6E655A";
            legacy.Presets[0].PanelBackgroundHex = "#EAE3D2";
            legacy.Presets[0].BorderHex = "#D6CCB8";
            legacy.Presets[0].FontSize = 20;
            legacy.Presets[2].Name = "F3 고대비 큰글씨";
            legacy.Presets[2].BackgroundHex = "#123456";
            legacy.History.WindowState.ActivePresetIndex = 1;
            legacy.SavePresets();
            legacy.SaveHistory();

            var upgraded = new LocalStorageManager(legacyDir);
            Assert(upgraded.Presets[0].BackgroundHex == "#FFFFFF" && upgraded.Presets[0].FontSize == 20, "Expected bright F1 with font size kept");
            Assert(upgraded.Presets[2].BackgroundHex == "#123456", "Customized preset must not be replaced");
            Assert(upgraded.History.WindowState.ActivePresetIndex == 0, "Expected bright preset selected after upgrade");
            upgraded.History.WindowState.ActivePresetIndex = 1;
            upgraded.SaveHistory();
            Assert(new LocalStorageManager(legacyDir).History.WindowState.ActivePresetIndex == 1, "Theme upgrade must run only once");
        }

        private static void TestViewOnlyBlankLineCompression(string dir)
        {
            // 화면 전용 빈 줄 압축: 원본 파일은 절대 변경되지 않고, 표시 텍스트에서만 연속 빈 줄이 1줄로 줄어야 함
            string path = Path.Combine(dir, "view_compress.txt");
            string content = "첫 번째 문단입니다.\r\n\r\n   \r\n\r\n두 번째 문단입니다.\r\n\r\n세 번째 문단입니다.\r\n\u3000\r\n\r\n\r\n네 번째 문단입니다.\r\n";
            File.WriteAllText(path, content, new UTF8Encoding(true));
            byte[] before = File.ReadAllBytes(path);

            var engine = new PageEngine();
            var plain = new PageLayoutSettings { ColumnWidth = 600, ColumnHeight = 800, FontSize = 16, LineHeight = 26, CompressBlankLines = false };
            var packed = new PageLayoutSettings { ColumnWidth = 600, ColumnHeight = 800, FontSize = 16, LineHeight = 26, CompressBlankLines = true };

            using (var reader = new FastFileReader(path))
            {
                var spreadPlain = engine.CalculateSpread(reader, reader.ContentStartOffset, plain);
                var spreadPacked = engine.CalculateSpread(reader, reader.ContentStartOffset, packed);
                string tPlain = spreadPlain.LeftPage.DisplayText;
                string tPacked = spreadPacked.LeftPage.DisplayText;

                Assert(tPlain.Contains("\n\n\n"), "Expected plain view to keep consecutive blank lines");
                Assert(!tPacked.Contains("\n\n\n"), "Expected packed view to have no 2+ consecutive blank lines");
                Assert(tPacked.Contains("첫 번째 문단입니다.\n\n두 번째 문단입니다."), "Expected consecutive (incl. whitespace-only) blank lines reduced to one");
                Assert(tPacked.Contains("두 번째 문단입니다.\n\n세 번째 문단입니다."), "Expected single paragraph blank line preserved");
                Assert(tPacked.Contains("세 번째 문단입니다.\n\n네 번째 문단입니다."), "Expected whitespace-only + blank run reduced to one blank line");
            }

            byte[] after = File.ReadAllBytes(path);
            Assert(before.Length == after.Length && before.SequenceEqual(after), "Original file must remain byte-identical");
        }

        private static void TestFullFileInMemoryMode(string dir)
        {
            string path = Path.Combine(dir, "memory_mode.txt");
            var sb = new StringBuilder();
            for (int i = 0; i < 500; i++)
            {
                sb.AppendLine("HDD 절전 방지용 메모리 전체 로드 테스트 문장 " + i);
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

            // 1. Open directly in full-memory mode; disk handle is released immediately
            using (var reader = new FastFileReader(path, null, loadInMemory: true))
            {
                Assert(reader.IsInMemory, "Expected IsInMemory == true");
                var mid = reader.ReadChunk(reader.TotalBytes / 2, 1024);
                Assert(!string.IsNullOrEmpty(mid.Text) && !mid.Text.Contains("\uFFFD"), "Expected clean mid-chunk read from memory");

                // Even if the file is deleted/unmounted or HDD sleeps, reading from RAM still succeeds
                File.Delete(path);
                var tail = reader.ReadChunk(reader.TotalBytes - 200, 200);
                Assert(!string.IsNullOrEmpty(tail.Text), "Expected in-memory read to succeed without disk access");
            }

            // 2. Recreate file and test dynamic toggle MMF -> Memory -> MMF
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            using (var reader = new FastFileReader(path, null, loadInMemory: false))
            {
                Assert(!reader.IsInMemory, "Expected initial IsInMemory == false");
                Assert(reader.SetMemoryMode(true), "Expected SetMemoryMode(true) to succeed");
                Assert(reader.IsInMemory, "Expected IsInMemory == true after toggle");

                var chunk = reader.ReadChunk(100, 256);
                Assert(!string.IsNullOrEmpty(chunk.Text), "Expected valid read after switching to memory");

                Assert(reader.SetMemoryMode(false), "Expected SetMemoryMode(false) to succeed");
                Assert(!reader.IsInMemory, "Expected IsInMemory == false after switching back");
                var chunk2 = reader.ReadChunk(100, 256);
                Assert(chunk2.Text == chunk.Text, "Expected identical text after switching back to MMF");
            }
        }
    }
}
