# SnapRead

대용량 로컬 텍스트(`.txt`) 파일을 지연 없이 즉시 열고 종이책처럼 편안하게 읽을 수 있는 Windows 전용 고속 텍스트 뷰어입니다.  
외부 NuGet 패키지 없이 Windows 기본 내장 **.NET Framework 4.8 + WPF**만으로 동작합니다.

---

## 주요 기능

- **초고속 대용량 파일 오픈:** `MemoryMappedFile` + 단일 뷰 재사용으로 20MB 이상 파일도 ~5ms 만에 즉시 오픈
- **HDD 절전 렉 방지 (`메모리 로드`):** 최초 기동 속도 저하 없이 백그라운드에서 파일 전체를 RAM에 적재(최대 512MB)
- **UTF-8 / CP949 자동 판별:** BOM 유무 및 멀티바이트 경계 보정, 상단 버튼으로 원클릭 인코딩 전환
- **1단 / 2단 자동 조판:** 읽기 영역 폭 1,000px 이상 시 종이책처럼 2단 양면 펼침(`자동 / 1단 / 2단`), 기준점(`AnchorOffset`) 고정 리플로우
- **빠른 앞·뒤 페이지 이동:** 탭별 LRU 메모리 캐시(`PageSpreadCache`) + 백그라운드 선행 프리페치(앞 3페이지 · 뒤 2페이지)
- **화면 전용 텍스트 정제:** `빈 줄 압축`(2줄 이상 연속 빈 줄·공백 줄을 화면에서만 1줄로 표시, 원본 무변경), `첫 줄 들여쓰기`
- **탐색 및 편의 도구:** 폴더 목록 팝업(`Ctrl+L`), 정규식 목차(`Ctrl+T`), 본문 고속 검색(`Ctrl+F`), 멀티 탭, 최근 책 20권, 테마 프리셋(`F1`~`F3`) 및 수동 테마 설정(`Ctrl+,`)

---

## 빌드 및 테스트

```powershell
# Release 빌드
dotnet build SnapRead\SnapRead.csproj -c Release

# 자동화 테스트 실행 (12개 항목)
dotnet build SnapRead.Tests\SnapRead.Tests.csproj -c Release
SnapRead.Tests\bin\Release\net48\SnapRead.Tests.exe
```

---

## 문서 안내

- [사용자 매뉴얼 (USER_MANUAL.md)](USER_MANUAL.md)
- [개발 설계서 (SPEC_net_4_8_wpf.md)](SPEC_net_4_8_wpf.md)
- [개발기 블로그 연재 초안 (BLOG_SERIES.md)](BLOG_SERIES.md)
