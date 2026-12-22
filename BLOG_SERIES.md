# SnapRead 개발기 (블로그 4회 연재)

---

## [1회] 개발 목적: 수십 MB짜리 텍스트 문서, 왜 마음 편히 볼 뷰어가 없을까?

가끔 PC에서 용량이 꽤 큰 `.txt` 텍스트 문서나 장편 자료를 읽을 때면 의외로 딱 맞는 뷰어를 찾기가 어렵습니다.

기본 메모장은 파일 크기가 몇십 MB만 넘어가도 열 때 한참 멈칫거리기 일쑤고, 전문 코드 에디터는 글 읽기용으로 쓰기엔 화면이 너무 딱딱합니다. 그렇다고 시중에 있는 뷰어들을 쓰자니 인코딩이 안 맞아 한글이 깨지거나, 무거운 런타임을 따로 설치해야 하거나, 내가 원하는 여백과 색감을 맞추는 데 손이 많이 갔습니다.

무엇보다 답답했던 건 몇 가지 사소한 불편들이었습니다.
- 텍스트 문서 특유의 문단 사이 빈 줄 때문에 화면이 금방 차버리는 점
- 여러 파일을 열어두고 번갈아 읽다가 껐다 켰을 때, 이전에 보던 페이지 위치가 살짝 어긋나거나 초기화되는 점
- 창 크기를 조금만 늘려도 보고 있던 글이 어디로 갔는지 한참 다시 찾아야 하는 점

그래서 아예 **"내가 쓰기 편한 1인 전용 텍스트 뷰어를 직접 만들자"**고 마음먹었습니다. 프로젝트 이름은 책장을 넘기듯 가볍고 빠르게 반응한다는 뜻에서 **SnapRead**로 정했습니다.

이번 프로젝트에서 세운 원칙은 단순했습니다.
1. 별도 설치 과정 없이 Windows에 기본으로 들어 있는 `.NET Framework 4.8`과 `WPF`만으로 가볍게 돌아갈 것
2. 수십 MB짜리 파일도 전체를 메모리에 올리지 않고 필요한 부분만 읽어 지연 없이 바로 열릴 것
3. 창이 넓어지면 종이책처럼 자동으로 2단 양면으로 펼쳐지고, 화면 크기를 바꿔도 지금 읽고 있는 첫 줄 위치는 절대 놓치지 않을 것
4. 폴더 목록, 목차, 검색, 테마 프리셋, 파일 정리까지 독서에 필요한 기능만 군더더기 없이 담을 것

---

## [2회] 개발 진행 결과: SnapRead 구조와 주요 기능 소개

목표를 정한 뒤 C#과 WPF를 기반으로 **SnapRead**의 뼈대를 잡고 하나씩 기능을 채워 나갔습니다. 외부 NuGet 패키지 없이 순수 .NET Framework 4.8 기본 라이브러리만 사용해 배포나 실행이 아주 가볍습니다.

### 전체 구조
크게 본 프로그램인 `SnapRead`와, 핵심 엔진의 동작을 자동으로 검증해 주는 `SnapRead.Tests` 두 프로젝트로 나누어 구성했습니다.

### 주요 기능 정리
1. **대용량 파일 즉시 열기 (`FastFileReader`)**
   - `MemoryMappedFile`과 단일 `MemoryMappedViewAccessor`를 재사용해, 20MB가 넘는 파일도 64KB 단위로 필요한 위치만 쏙쏙 읽어옵니다.
   - `UTF-8`(BOM 유무 포함)과 `CP949` 인코딩을 자동으로 판별해 주며, 혹시라도 글자가 깨져 보일 때는 상단 버튼 한 번으로 인코딩을 바로 전환할 수 있습니다.

```csharp
// FastFileReader.cs — 단일 뷰 재사용으로 커널 핸들 생성 없이 64KB 청크 즉시 읽기
if (TotalBytes <= 512L * 1024 * 1024)
{
    _viewAccessor = _mmf.CreateViewAccessor(0, TotalBytes, MemoryMappedFileAccess.Read);
}

// ReadRawBytes 내부
if (_viewAccessor != null)
{
    _viewAccessor.ReadArray(offset, buffer, 0, actualCount);
    return buffer;
}
```

2. **기준점 고정 1단/2단 조판 (`PageEngine`)**
   - 지금 화면 왼쪽 맨 위에 보이는 첫 글자의 원본 파일 바이트 위치(`AnchorOffset`)를 기준점으로 삼아 `FormattedText`로 페이지를 계산합니다.
   - 읽기 영역 폭이 `1,000px` 이상이 되면 종이책처럼 자동으로 2단 양면 보기로 바뀌고, 원하면 1단/2단 고정도 가능합니다.

```csharp
// PageEngine.cs — 2단 보기 시 단일 청크와 필터 블록을 좌/우 페이지가 공유
int chunkSize = settings.IsTwoColumn ? 49152 : 32768;
var chunk = reader.ReadChunk(alignedAnchor, chunkSize);
var block = BuildFilteredBlock(
    chunk.Text, chunk.StartOffset, reader.CurrentEncoding,
    settings.CompressBlankLines, settings.AutoIndentParagraphs);

int leftNextCursor;
var left = SlicePageFromBlock(block, 0, settings, typeface, chunkReachesEof, out leftNextCursor);
if (settings.IsTwoColumn && left.EndOffset < reader.TotalBytes && leftNextCursor < block.DisplayText.Length)
{
    int rightNextCursor;
    right = SlicePageFromBlock(block, leftNextCursor, settings, typeface, chunkReachesEof, out rightNextCursor);
}
```
3. **깔끔한 탐색 도구 (폴더 목록 · 목차 · 검색)**
   - **폴더 목록 팝업 (`Ctrl + L`):** 처음에는 왼쪽 사이드바로 두었다가, 본문 공간을 넓게 쓰기 위해 팝업 창 형태로 바꿨습니다. 파일명 필터링과 하위 폴더 포함 조회, 파일별 용량과 진행률(%)까지 한눈에 볼 수 있습니다.
   - **목차 & 본문 검색 (`Ctrl + T` / `Ctrl + F`):** `제1장`, `1화`, `Chapter`, `프롤로그` 같은 패턴을 정규식으로 뽑아내어 목차를 만들고, 512KB 블록 단위로 본문 키워드를 빠르게 찾아줍니다.
4. **멀티 탭과 나만의 테마 (`F1`~`F3`, `Ctrl + ,`)**
   - 여러 파일을 탭으로 열어두고 `Ctrl + Tab`으로 오가며 읽을 수 있습니다.
   - `F1`(밝은 주간), `F2`(다크 야간), `F3`(밝은 고대비 큰글씨) 프리셋을 기본 제공하고, 테마 설정 창에서는 추천 팔레트 7종이나 직접 고른 색상, 글꼴, 줄 간격, 여백을 본문과 실시간 비교하며 맞출 수 있습니다.
5. **화면 전용 빈 줄 압축 & HDD 절전 대비 `메모리 로드`**
   - `빈 줄 압축`은 원본 파일을 건드리지 않고 화면에서만 2줄 이상 연속된 빈 줄(공백 전용 줄 포함)을 1줄로 줄여 보여줍니다.
   - `메모리 로드`를 켜면 앱 기동이나 파일 열기를 막지 않고 백그라운드에서 파일 전체를 RAM에 올려, 오래 대기해 HDD가 절전 모드에 들어가도 렉 없이 바로 읽을 수 있습니다.

---

## [3회] 개발 방법 및 문제점 해결 과정

기능을 붙이는 것보다 더 많은 시간을 들인 건, 실제로 긴 텍스트 문서 파일을 넣고 읽으면서 발견한 사소한 버벅거림과 엣지 케이스들을 잡는 과정이었습니다.

### 1. 다음 페이지는 빠른데 이전 페이지가 느렸던 문제
다음 페이지로 넘길 때는 현재 페이지를 계산할 때 이미 다음 시작 위치(`NextOffset`)를 알고 있어 한 번만 조판하면 됩니다. 반면 이전 페이지로 갈 때는 현재 위치 앞의 64KB 청크를 처음부터 끝까지 다시 조판해 가며 직전 페이지의 시작점을 찾아야 해서 체감상 확실히 느렸습니다.

이를 해결하기 위해 탭마다 최근에 본 `PageSpread`(최대 200개)와 이전 페이지 연결 정보(최대 1,000개)를 메모리에 보관하는 LRU 캐시(`PageSpreadCache`)를 만들었습니다. 한 번 역방향 청크를 계산할 때 구해진 이전 페이지들의 연결 고리도 몽땅 캐시에 넣어두니, 뒤로 연속해서 넘길 때도 기다림 없이 바로 화면이 바뀌었습니다. 물론 창 크기나 글꼴, 인코딩이 바뀌면 캐시는 자동으로 비워집니다.

```csharp
// PageEngine.cs — 탭별 LRU 캐시 조회 및 레이아웃/인코딩 변경 시 자동 무효화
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
```

### 2. 프로그램 실행 직후 첫 페이지 이동이 굼뜬 현상
앱을 켜자마자 첫 페이지를 넘기면 유독 잠깐 멈칫하는 느낌이 있었습니다. 원인을 따라가 보니 두 가지가 겹쳐 있었습니다.
- 시작하자마자 백그라운드에서 전체 페이지 수를 추산하는 `BuildPageMapAsync`가 파일 전체를 돌며 문자 경계를 맞추느라 디스크 I/O와 락을 계속 잡고 있었습니다.
- 시작 시점에 폴더 내 파일 목록을 전부 훑고 있었고, 다음/이전 페이지 캐시도 아직 비어 있는 상태였습니다.

그래서 페이지 수 추산은 디스크 접근 없이 산술 계산으로만 처리하도록 바꾸고, 폴더 스캔은 사용자가 실제로 `폴더 목록` 팝업을 열 때 하도록 미뤘습니다. 여기에 현재 페이지를 그린 직후 백그라운드에서 **앞으로 최대 3페이지, 뒤로 최대 2페이지**를 미리 계산해 캐시에 올려두는 프리페치(`StartBackgroundPrefetch`)를 붙이자 첫 페이지 이동부터 곧바로 반응하게 되었습니다.

```csharp
// MainWindow.xaml.cs — 현재 페이지 렌더링 직후 앞 3페이지·뒤 2페이지 선행 캐싱
long forwardOffset = currentSpread.NextOffset;
for (int step = 0; step < 3 && !ct.IsCancellationRequested && forwardOffset < reader.TotalBytes; step++)
{
    PageSpread nextSpread;
    if (!cache.TryGetSpread(forwardOffset, layoutKey, out nextSpread))
    {
        nextSpread = _pageEngine.CalculateSpread(reader, forwardOffset, settings);
        if (!ct.IsCancellationRequested && nextSpread != null)
            cache.StoreSpread(nextSpread, layoutKey);
    }
    if (nextSpread == null || nextSpread.NextOffset <= forwardOffset)
        break;
    forwardOffset = nextSpread.NextOffset;
}
```

### 3. 조판 엔진과 인코딩 처리 속도 끌어올리기
대사가 많아 한 줄이 짧은 텍스트 문서에서는 한 페이지에 들어가는 글자 수에 비해 줄바꿈이 훨씬 많습니다. 이를 활용해 `FormattedText`로 높이를 재기 전에 한 컬럼에 들어갈 수 있는 최대 줄 수 이상의 개행(`\n`)은 미리 잘라내어 불필요한 측정 연산을 크게 줄였습니다. 또한 2단 보기에서는 좌/우 페이지가 같은 청크와 정제 데이터를 공유하도록 바꾸고, `CP949` 파일에서 문자마다 `Encoding.GetByteCount`를 호출하던 부분도 64KB 룩업 테이블 조회로 대체해 속도를 한층 더 끌어올렸습니다.

```csharp
// PageEngine.cs — 한 페이지 최대 줄 수 이상의 개행(\n) 상한 캡핑
int maxVisualLines = Math.Max(1, (int)Math.Floor(maxHeight / safeLineHeight) + 1);
int newlineCapLen = remaining;
int newlineCount = 0;
for (int i = startIdx; i < full.Length; i++)
{
    if (full[i] == '\n' && ++newlineCount > maxVisualLines)
    {
        newlineCapLen = (i - startIdx) + 1;
        break;
    }
}
```

```csharp
// FastFileReader.cs — CP949 64KB 정적 룩업 테이블로 O(1) 바이트 길이 조회
byte[] cp949Table = GetCp949ByteLengthTable(encoding);
for (int i = 0; i < text.Length; i++)
{
    map[i] = bytePos;
    char c = text[i];
    bytePos += (c < 0x80) ? 1 : cp949Table[c];
}
```

### 4. 빈 줄 압축: 원본 파일 수정 방식에서 안전한 화면 전용 필터로 정리
초기에는 버튼 한 번으로 실제 파일의 빈 줄을 지워 저장하는 기능도 실험해 보았지만, 텍스트 문서 파일의 원본을 의도치 않게 훼손할 위험이 있어 최종적으로는 **원본 파일은 절대 건드리지 않고 화면 조판 단계(`BuildFilteredBlock`)에서만 2줄 이상 연속된 빈 줄(공백 전용 줄 포함)을 1줄로 줄여 표시**하는 방식으로 정리했습니다.

```csharp
// PageEngine.cs — 화면 전용 빈 줄 압축 (원본 파일 무변경, 바이트 오프셋 매핑 유지)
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
```

### 5. 오래 대기 시 HDD 절전 모드 렉 방지 (`메모리 로드` 백그라운드 적재)
`MemoryMappedFile`은 가볍지만, 오래 대기해 HDD가 절전 모드로 들어가면 다음 페이지를 넘길 때 디스크가 깨어나면서 순간 렉이 걸릴 수 있습니다. 이를 막기 위해 파일 전체를 RAM에 올려놓는 `메모리 로드` 옵션을 추가하되, 최초 실행 속도가 느려지지 않도록 앱 기동 직후 백그라운드 스레드에서 활성 탭부터 순차 적재하도록 구성했습니다.

```csharp
// MainWindow.xaml.cs — 최초 실행은 MMF로 즉시 열고, 백그라운드에서 비동기 메모리 적재
reader = new FastFileReader(fullPath, null, loadInMemory: false);
// ...
int count = 0;
foreach (var tab in tabs)
{
    if (ct.IsCancellationRequested) break;
    if (tab?.Reader != null && tab.Reader.SetMemoryMode(true))
        count++;
}
```

### 6. 재시작 후 이전에 보던 위치가 달라지던 현상
프로그램을 껐다 켰을 때 가끔 이전 위치와 다른 곳이 열리는 경우도 원인을 좁혀가며 하나씩 잡았습니다.
- `Window_Loaded`에서 저장된 탭들을 복원하는 도중에 초기화 플래그가 먼저 켜져, 창 크기 이벤트가 미완성 상태를 덮어쓰던 문제를 복원 완료 후로 순서를 바로잡았습니다.
- 종료 시 현재 활성 탭뿐 아니라 열려 있는 모든 탭의 위치를 함께 저장하고, 앞쪽 탭 파일이 사라져 인덱스가 밀리더라도 마지막으로 보던 파일 경로(`LastOpenedFilePath`)를 우선 찾아 복원하도록 수정했습니다.
- `CP949` 파일의 바이트 경계 탐색 창도 64바이트에서 512바이트로 넉넉히 넓혀 긴 한글 문단에서도 위치가 밀리지 않도록 보완했습니다.

```csharp
// MainWindow.xaml.cs — 앞쪽 탭이 삭제되어 인덱스가 밀려도 마지막 파일 경로 우선 복원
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
```

---

## [4회] 최종결과 보고: 테스트 검증과 개발을 마치며

모든 수정과 최적화 작업을 마친 뒤, 자체 테스트 러너인 `SnapRead.Tests`로 핵심 기능과 예외 상황을 한 번에 돌려보며 마무리했습니다.

### 자동화 테스트 및 성능 확인 결과
Release 빌드 기준 경고 0개, 오류 0개로 빌드되었고, 준비한 12개 테스트 항목을 모두 통과했습니다.

```text
[PASS] UTF-8 BOM detection & chunk alignment
[PASS] UTF-8 no-BOM >16KB split-Hangul detection
[PASS] CP949 auto-detection & multibyte boundary alignment
[PASS] PageEngine 1-col / 2-col, filters & backward navigation
[PASS] PageSpreadCache previous-page memory caching & invalidation
[PASS] TocExtractor & SearchAllAsync accuracy
[PASS] LocalStorageManager persistence & 20-book history limit
       (20MB open: 5ms, mid 64KB chunk read: 1ms)
[PASS] 20MB large file open & chunk speed
[PASS] ThemeSettingsWindow instantiation & live apply
[PASS] Edge cases, CP949 lookup table & resilience
[PASS] View-only blank-line compression (original untouched)
[PASS] Full-file in-memory load & dynamic mode toggle

TOTAL: 12 passed, 0 failed
```

20MB짜리 한글 텍스트 파일을 여는 데 걸리는 시간은 **약 4~7ms**, 중간 지점 64KB 청크를 읽는 시간은 **0~1ms** 수준으로 목표했던 즉각적인 응답성을 충분히 확보했습니다.

여기에 더해 혹시 모를 상황에 대비해 전역 예외 로깅(`Data/error.log` 2MB 초과 시 자동 회전), `File.Replace`를 이용한 안전한 설정 파일 저장, 손상된 설정 수치 자동 보정, 외장 드라이브 분리 등 읽기 중 I/O 오류 방어, 창 종료 시 숨겨진 팝업까지 깔끔하게 정리되는 종료 처리까지 꼼꼼히 챙겼습니다.

### 마치며
처음에는 단순히 "내가 볼 텍스트 파일 하나 편하게 열어보자"는 가벼운 마음으로 시작했는데, 막상 대용량 파일을 다루다 보니 멀티바이트 문자 경계 보정부터 LRU 캐시, 백그라운드 프리페치, 바이트 단위 파일 정리까지 꽤 깊이 파고들게 되었습니다.

실제 텍스트 문서 파일을 넣어보고 거슬리는 부분들을 하나씩 고쳐나간 덕분에, 이제는 몇십 MB짜리 장편 텍스트 문서를 열어도 망설임 없이 바로 읽을 수 있는 손에 딱 맞는 뷰어가 완성된 것 같아 꽤 뿌듯합니다.
