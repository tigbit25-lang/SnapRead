# SnapRead 개발 설계서 (C# .NET Framework 4.8 WPF)

> **최종 갱신일:** 2026-12-25 (단일 인스턴스 실행 제어, 설정·로그 파일 실행 파일 동일 폴더 저장 및 기존 `Data/` 자동 이관, `Release` 자동 코드 서명 반영)

## 1. 프로젝트 개요
* **목표:** Windows 로컬 환경에서 수십~수백 MB의 대용량 텍스트(`.txt`) 파일을 지연 없이 즉시 열고, 종이책처럼 쾌적하게 읽을 수 있는 초경량 1인 전용 데스크톱 뷰어 구축
* **기술 기준:** C# / **.NET Framework 4.8** / **WPF (Windows Presentation Foundation)**
* **핵심 가치:**
  1. **무설치·무의존성 실행:** 외부 NuGet 패키지 0개, Windows 기본 내장 `.NET Framework 4.8` 런타임만으로 즉시 동작
  2. **압도적 대용량 처리:** `MemoryMappedFile` + 단일 지연 페이징 `MemoryMappedViewAccessor` 재사용, 2단 조판 단일 청크 공유 및 탭별 이전 페이지 LRU 메모리 캐시로 20MB 한글 파일 기준 오픈 **~5ms**, 중간 64KB 청크 읽기 **~1ms**, 앞·뒤 페이지 이동 즉시 응답
  3. **1인 맞춤형 로컬 편의성:** 폴더 목록 팝업 창, 멀티 탭 독서, 최근 책 최대 20권 히스토리, `F1`~`F3` 프리셋 및 수동 테마 편집기, 마지막 위치 및 모든 설정값 자동 저장·복원
* **제외 범위 (Non-Goals):** Android/모바일 지원, 클라우드 동기화, TTS(음성 읽기), 책갈피(제거됨), 다중 사용자 기능

---

## 2. 기술 스택
* **UI 프레임워크:** WPF (`System.Windows`, XAML) — DirectWrite / ClearType 한글 폰트 렌더링
* **대용량 파일 I/O:** `System.IO.MemoryMappedFiles.MemoryMappedFile`, `MemoryMappedViewAccessor`
* **인코딩 감지 및 디코딩:**
  * `System.Text.Encoding.UTF8` (BOM 및 앞부분 16KB 엄격 바이트 검증, 끝부분 불완전 멀티바이트 트림 포함)
  * `System.Text.Encoding.GetEncoding(949)` (한국어 완성형 CP949 / EUC-KR 기본 내장)
* **텍스트 조판(페이지 분할):** `System.Windows.Media.FormattedText` + `LineStackingStrategy.BlockLineHeight`
* **로컬 데이터 저장:** `System.Web.Script.Serialization.JavaScriptSerializer` (`System.Web.Extensions`) — 실행 파일과 동일 폴더의 `history.json`, `config.json` 원자적 저장(`.tmp` 교체)
* **시스템 다이얼로그:** `System.Windows.Forms` (`FolderBrowserDialog`, `ColorDialog`)
* **앱 아이콘:** 멀티 해상도(`16/32/48/64/128/256px`) 투명 배경의 하늘색 그라데이션 책 모양 `Assets/app.ico`

---

## 3. 시스템 아키텍처 및 프로젝트 구조

```text
SnapRead/
├── README.md                           # GitHub 저장소 소개 및 빠른 빌드/테스트 안내
├── SPEC_net_4_8_wpf.md                 # 개발 설계서 (본 문서)
├── USER_MANUAL.md                      # 사용자 매뉴얼
├── SnapRead/
│   ├── SnapRead.csproj            # net48, UseWPF, ApplicationIcon, 외부 NuGet 0개
│   ├── Assets/
│   │   └── app.ico                     # 6개 해상도 멀티 레이어 전용 북리더 아이콘
│   ├── App.xaml / App.xaml.cs          # ShutdownMode="OnMainWindowClose", 단일 인스턴스(Mutex+NamedPipe), CLI 인자 열기, 전역 예외 로그(error.log)
│   ├── Core/
│   │   ├── FastFileReader.cs           # MMF 단일 뷰 재사용 청크 로더, UTF-8/CP949 감지, 고속 UTF-8 바이트 매핑, 스트림 검색
│   │   ├── PageEngine.cs               # FormattedText 기반 1단/2단 조판(단일 청크 공유), 기준점 고정 리플로우, 탭별 이전 페이지 LRU 캐시(PageSpreadCache)
│   │   ├── TocExtractor.cs             # 정규식 기반 챕터/목차 비동기 추출기 (원본 바이트 개행 탐색 최적화)
│   │   ├── DuplicateChapterRemover.cs  # 중복 회차 탐지(SHA-256 해시·Jaccard 유사도), 필수 백업 후 교체 및 복사본 저장기
│   │   └── LocalStorageManager.cs      # 로컬 JSON 저장기 (최근 책 최대 20권 제한, File.Replace 원자적 저장, 창/폴더/탭/프리셋 저장)
│   ├── Models/
│   │   ├── BookRecord.cs               # BookRecord, WindowStateRecord(폴더·멀티탭 포함), HistoryData
│   │   └── ReaderPreset.cs             # F1~F3 색상·글꼴·줄간격·여백 모델
│   └── Views/
│       ├── BookTabSession.cs           # 개별 열린 파일 탭 세션 모델 (FastFileReader, AnchorOffset, PageMap, PageSpreadCache)
│       ├── FolderLibraryWindow.xaml/.cs# 폴더 내 .txt 파일 목록·필터·하위 폴더 탐색 팝업 창 (Ctrl+L)
│       ├── MainWindow.xaml / .cs       # 전체 너비 멀티 탭 바, 1단/2단 독서 화면, 테마 설정 ▾ 서브 메뉴(F1~F3 통합), 단축키, 500ms 디바운스 자동 저장
│       ├── SearchAndTocWindow.xaml/.cs # 목차(Ctrl+T) 및 본문 검색(Ctrl+F) 보조 창
│       ├── DuplicateRemoverWindow.xaml/.cs # 중복 회차 검사·선택·백업 후 제거 및 복사본 저장 창
│       ├── ThemeSettingsWindow.xaml/.cs# 수동 테마 설정 창 (색상 피커, HEX, 추천 팔레트, 글꼴/여백 실시간 미리보기)
│       └── HelpWindow.xaml / .cs       # 프로그램 내장 간단 설명서 및 단축키 안내 창 (Ctrl+H)
└── SnapRead.Tests/
    ├── SnapRead.Tests.csproj           # 외부 패키지 없는 net48 자동화 테스트 러너
    └── Program.cs                      # 12개 코어·캐시·화면전용 빈줄압축·메모리로드·예외복원·성능·UI 초기화 자동화 검증 테스트
```

---

## 4. 핵심 엔진 및 안정성 설계

### 4.1. 초고속 청크 로더 (`FastFileReader.cs`)
* **단일 지연 페이징 뷰 재사용 및 메모리 로드 옵션:** 512MB 이하 파일은 생성 시 `MemoryMappedViewAccessor` 1개를 생성해 재사용하고(초과 시 요청별 뷰 폴백), OS가 접근 페이지만 지연 로드하므로 RAM 점유율을 최소화하면서 커널 핸들 생성 부하를 제거했습니다. 또한 `메모리 로드` 옵션(`LoadFileInMemory`) 활성화 시 최초 기동은 MMF로 즉시 연 뒤 백그라운드 스레드에서 파일 전체를 RAM(`byte[]`)에 적재해 HDD 절전 복귀 렉을 원천 차단합니다.
* **무설정 인코딩 판별 및 멀티바이트 경계 보정:**
  * UTF-8 BOM(`EF BB BF`) 확인 후 미존재 시 앞 16KB 샘플 끝의 불완전 UTF-8 시퀀스를 트림해 엄격 디코딩을 수행하고, 실패 시 `CP949(949)`로 자동 전환합니다.
  * `AlignOffsetForward` / `AlignOffsetBackward`로 UTF-8(3바이트) 및 CP949(2바이트) 중간 절단 깨짐을 방지합니다.
  * UTF-8 전용 `BuildCharToByteMap` 고속 분기를 적용해 `Encoding.GetByteCount` 호출 오버헤드를 제거했습니다.

### 4.2. 기준점 고정 페이지네이션 및 이전 페이지 메모리 캐시 (`PageEngine.cs`)
* 화면 좌측 상단 첫 글자의 원본 바이트 오프셋(`AnchorOffset`)을 기준으로 `FormattedText` 이진 탐색 조판을 수행합니다.
* **단일 청크 공유 및 Typeface 재사용:** 2단 보기 시 좌/우 페이지가 동일한 청크와 필터 블록을 공유하고 `Typeface` 인스턴스를 재사용하여 I/O·디코딩·조판 비용을 절감했습니다. 1줄 이동(`↑`/`↓`) 시에도 소형 청크(4KB/8KB)만 읽어 반응 속도를 높였습니다.
* **이전 페이지 LRU 메모리 캐시 (`PageSpreadCache`):** 탭별로 최근 방문·계산된 `PageSpread`(최대 200개)와 이전 페이지 오프셋 연결(최대 1,000개)을 메모리에 보관합니다. 캐시 미스 구간에서 뒤로 이동할 때도 한 번 계산한 64KB 청크의 전체 이전 페이지 체인을 캐시에 기록해 연속 뒤로 가기가 즉시 동작하며, 창 크기·글꼴·줄 간격·필터·인코딩 변경 시 `LayoutCacheKey`로 자동 무효화됩니다.
* **1단/2단 자동 전환:** 읽기 영역 가로 폭이 `1,000px` 이상일 때 자동으로 2단 양면 펼침을 적용하며, 수동 `자동 / 1단 / 2단` 전환을 지원합니다.
* **텍스트 정제 필터 1:1 오프셋 매핑:** 연속 빈 줄 압축, 문단 첫 줄 들여쓰기(대화문 제외) 적용 시 표시 문자 인덱스와 원본 파일 바이트 오프셋 매핑 테이블을 구축해 리사이즈·필터 전환 시에도 독서 위치가 어긋나지 않습니다.
* **2-Track 백그라운드 페이지 맵:** 현재 화면은 UI 스레드에서 즉시 렌더링하고, 전체 페이지 맵(`List<long>`) 및 진행률은 `Task.Run`으로 비동기 계산합니다(창 리사이즈 `150ms` 디바운스, 최소화 시 렌더링 생략).

### 4.3. 멀티 탭 · 폴더 라이브러리 · 로컬 영구 저장 (`LocalStorageManager.cs`)
* **실행 파일(`SnapRead.exe`)과 같은 폴더**의 `history.json` 및 `config.json`에 모든 상태를 저장합니다. (첫 실행 시 기존 `Data/` 하위 파일이 있으면 자동 복사·이관)
* **히스토리 상한:** 최근 읽은 책 목록(`History.Books`)은 최신순 **최대 20권**(`MaxHistoryCount = 20`)까지만 보관합니다.
* **자동 저장:** 페이지 이동·스크롤 시 `500ms` 디바운스 자동 저장, 설정·탭·폴더 변경 및 창 종료 시 즉시 저장을 수행합니다.
* **저장 스키마 (`history.json`):**
```json
{
  "Books": [
    {
      "BookId": "15482910_A1B2C3D4...",
      "FileName": "샘플문서.txt",
      "LastKnownPath": "D:\\Documents\\샘플문서.txt",
      "EncodingCodePage": 949,
      "TotalBytes": 15482910,
      "AnchorOffset": 4829104,
      "LastReadTime": "2026-12-09T11:20:00"
    }
  ],
  "WindowState": {
    "Width": 1200,
    "Height": 850,
    "Left": 100,
    "Top": 100,
    "IsMaximized": false,
    "ActivePresetIndex": 0,
    "ColumnMode": "Auto",
    "CompressBlankLines": false,
    "AutoIndentParagraphs": false,
    "LoadFileInMemory": false,
    "LastOpenedBookId": "15482910_A1B2C3D4...",
    "LastOpenedFilePath": "D:\\Documents\\샘플문서.txt",
    "LibraryFolderPath": "D:\\Documents",
    "IsLibraryPanelOpen": true,
    "LibraryPanelWidth": 260,
    "IncludeSubfolders": false,
    "OpenTabPaths": [ "D:\\Documents\\샘플문서.txt" ],
    "ActiveTabIndex": 0
  }
}
```

### 4.4. 중복 회차 삭제기 (`DuplicateChapterRemover.cs`)
* **회차 경계 탐지:** 일반 회차 정규식(`제N장/화`, `N화`, `Chapter`, `프롤로그` 등)과 숫자 단독 줄 뒤 구분선(`* * *`, `===`, `---` 등)이 오는 형식을 함께 지원합니다.
* **2단계 오탐 방지 탐지:** 본문 공백 정규화 SHA-256 해시 완전 일치(80자 이상)를 1차로 탐지하고, 동일 제목으로 묶인 회차 간 줄 단위 Jaccard 유사도 85% 이상을 2차로 탐지합니다.
* **안전한 백업 교체 및 복사본 저장:** 현재 열린 문서 정리 시 탭 파일 핸들을 먼저 해제한 뒤 `원본명_백업.txt`(중복 시 타임스탬프 부여)를 생성하고 임시 파일을 통해 원본을 교체한 후 탭을 다시 엽니다. 원본 인코딩(`UTF-8`, `UTF-8 BOM`, `CP949`)과 줄바꿈을 그대로 유지합니다.

### 4.5. 예외 처리 및 안전한 종료 보장
* `App.xaml`에 `ShutdownMode="OnMainWindowClose"`를 설정하고, 보조 팝업 창(`SearchAndTocWindow`, `FolderLibraryWindow`)에 `_isForceClosing` 플래그를 두어 메인 창 종료 시 숨겨진 보조 창으로 인한 좀비 프로세스 잔류를 원천 차단했습니다.
* `FastFileReader` 생성 실패 시 파일 핸들/MMF를 즉시 해제(`Dispose`)하고, 동시 해제 시 `ObjectDisposedException` 및 `AlignCp949Offset` 경계 초과를 방어합니다.
* `LocalStorageManager`는 읽기 전용 폴더 실행 시에도 예외 없이 메모리 기본값으로 기동되며, `File.Replace`를 사용해 설정 파일을 안전하게 원자적 교체합니다.
* `MainWindow.RenderCurrentSpread`는 예기치 않은 I/O 오류 발생 시 토스트 알림과 로그 기록으로 안전하게 복구하며, `DispatcherUnhandledException`, `AppDomain.UnhandledException`, `TaskScheduler.UnobservedTaskException` 전역 예외를 `error.log`에 자동 기록합니다.

---

## 5. 빌드 및 자동화 테스트
```powershell
# Release 빌드
dotnet build SnapRead\SnapRead.csproj -c Release

# 전체 자동화 테스트 실행 (12개 항목)
dotnet build SnapRead.Tests\SnapRead.Tests.csproj -c Release
SnapRead.Tests\bin\Release\net48\SnapRead.Tests.exe
```

* **검증 완료 항목 (12 / 12 PASS):**
  1. UTF-8 BOM 감지 및 멀티바이트 경계 정렬
  2. UTF-8 무BOM 16KB 경계 한글 절단 판별
  3. CP949 자동 감지, 전 바이트 경계 정렬 및 수동 인코딩 토글
  4. `PageEngine` 1단/2단 조판, 빈 줄 압축·들여쓰기 필터, 역방향 페이지·1줄 이동
  5. `PageSpreadCache` 이전 페이지 메모리 캐싱, 백그라운드 다중 프리페치, 레이아웃 변경 무효화 및 LRU 축출
  6. `TocExtractor` 목차 추출 및 `SearchAllAsync` 바이트 오프셋 정확도
  7. `LocalStorageManager` 전체 설정 저장/복원 및 히스토리 20권 상한 검증
  8. 20MB 대용량 한글 파일 오픈(약 4ms) 및 중간 청크 읽기(약 1ms) 성능
  9. `ThemeSettingsWindow`, `HelpWindow`, `FolderLibraryWindow` 생성 및 UI 바인딩 검증
  10. CP949 룩업 테이블 정확도, 0바이트 파일·해제 후 접근·비정상 레이아웃/설정값 예외 복원력 검증
  11. 화면 전용 빈 줄 압축(2줄 이상 연속·공백 전용 줄 → 1줄) 및 원본 파일 바이트 무변경 검증
  12. `FastFileReader` 전체 파일 메모리 로드(`LoadFileInMemory`) 및 실행 중 MMF ↔ 메모리 동적 전환 검증
