# SnapRead

수십 MB 대용량 로컬 텍스트(`.txt`) 파일을 지연 없이 즉시 열고 종이책처럼 편안하게 읽을 수 있는 Windows 전용 고속 텍스트 뷰어입니다.  
외부 NuGet 패키지 없이 Windows 기본 내장 **.NET Framework 4.8 + WPF**만으로 가볍게 동작합니다.

---

## 핵심 특징

- **초고속 대용량 파일 처리:** `MemoryMappedFile`과 단일 뷰 재사용으로 20MB 이상 파일도 약 5ms 만에 즉시 오픈
- **HDD 절전 렉 방지 (`메모리 로드`):** 최초 기동·열기 속도에 지장을 주지 않고 백그라운드에서 파일 전체를 RAM에 비동기 적재(최대 512MB)
- **UTF-8 / CP949 자동 감지:** BOM 유무 및 멀티바이트 문자 경계 보정, 상단 버튼 원클릭 인코딩 전환 및 파일별 기억
- **기준점 고정 1단 / 2단 조판:** 창 폭 `1,000px` 이상 시 자동 2단 양면 펼침(`자동 / 1단 / 2단`), 리사이즈 시 첫 글자 위치(`AnchorOffset`) 유지
- **즉각적인 앞·뒤 페이지 이동:** 탭별 LRU 메모리 캐시(`PageSpreadCache`) + 백그라운드 선행 프리페치(앞 3페이지 · 뒤 2페이지)
- **화면 전용 텍스트 정제:** `빈 줄 압축`(2줄 이상 연속 빈 줄·공백 줄을 화면에서만 1줄로 표시, 원본 무변경), `첫 줄 들여쓰기`
- **멀티 탭 & 탐색 도구:** 폴더 목록 팝업(`Ctrl+L`), 정규식 목차(`Ctrl+T`), 512KB 스트리밍 본문 검색(`Ctrl+F`), 최근 책 20권 히스토리
- **테마 프리셋 및 실시간 편집:** 상단 `테마 설정 ▾` 서브 메뉴 및 `F1`~`F3` 단축키 즉시 전환, 7종 추천 팔레트 및 색상/글꼴/줄간격/여백 실시간 미리보기(`Ctrl+,`)
- **중복 회차 삭제:** 현재 열린 문서 내 중복 회차를 탐지(해시 완전 일치 / 유사도 85% 이상)하여 원본 백업(`_백업.txt`) 생성 후 제거하거나 별도 복사본(`_중복제거.txt`)으로 저장
- **단일 인스턴스 실행:** 중복 실행을 방지하고 이미 열린 창을 앞으로 복원하며, 탐색기에서 연 `.txt` 파일은 기존 창의 새 탭으로 전달

---

## 주요 단축키

| 단축키 | 동작 |
| :--- | :--- |
| `Space` / `Enter` / `→` / `PageDown` | 다음 페이지 |
| `Shift+Space` / `Shift+Enter` / `←` / `PageUp` | 이전 페이지 |
| `↑` / `↓` | 1줄 단위 이동 |
| `Ctrl + 마우스 휠` / `+` `-` | 글자 크기(`10~42pt`) / 줄 간격(`1.20x~2.60x`) 조절 |
| `Ctrl + L` | 폴더 목록 팝업 열기 / 닫기 |
| `Ctrl + T` / `Ctrl + F` | 목차 추출 / 본문 고속 검색 |
| `Ctrl + O` / `Ctrl + W` / `Ctrl + Tab` | 파일 열기 / 탭 닫기 / 탭 전환 |
| `F1` ~ `F3` / `Ctrl + ,` | 테마 프리셋 전환 / 테마 설정 창 |
| `F11` / `Esc` | 몰입형 전체화면 전환 / 해제 |
| `Ctrl + H` | 내장 간단 설명서 |

---

## 프로젝트 구조

```text
SnapRead/
├── SnapRead/                   # 메인 WPF 애플리케이션 (.NET Framework 4.8)
│   ├── Core/                   # FastFileReader, PageEngine(PageSpreadCache), TocExtractor, DuplicateChapterRemover, LocalStorageManager
│   ├── Models/                 # BookRecord, WindowStateRecord, ReaderPreset
│   └── Views/                  # MainWindow, FolderLibraryWindow, SearchAndTocWindow, DuplicateRemoverWindow, ThemeSettingsWindow, HelpWindow
├── SnapRead.Tests/             # 자체 자동화 테스트 러너 (12개 검증 항목)
├── USER_MANUAL.md              # 사용자 매뉴얼
└── SPEC_net_4_8_wpf.md         # 개발 설계서
```

---

## 빌드 및 테스트

```powershell
# Release 빌드
dotnet build SnapRead\SnapRead.csproj -c Release

# 전체 자동화 테스트 실행 (12 / 12 PASS)
dotnet build SnapRead.Tests\SnapRead.Tests.csproj -c Release
SnapRead.Tests\bin\Release\net48\SnapRead.Tests.exe
```

---

## 로컬 데이터 저장 위치

별도 레지스트리나 외부 DB를 사용하지 않으며, **실행 파일(`SnapRead.exe`)과 같은 폴더**에 저장됩니다. (기존 `Data/` 하위 파일이 있으면 첫 실행 시 자동 복사·이관)
- `history.json`: 최근 책(최대 20권), 읽기 위치, 열린 탭, 창 크기/위치, 보기 옵션
- `config.json`: `F1`~`F3` 사용자 정의 테마 프리셋
- `error.log`: 예기치 않은 오류 진단 로그 (2MB 초과 시 자동 회전)

---

## 관련 문서

- [사용자 매뉴얼 (USER_MANUAL.md)](USER_MANUAL.md)
- [개발 설계서 (SPEC_net_4_8_wpf.md)](SPEC_net_4_8_wpf.md)
