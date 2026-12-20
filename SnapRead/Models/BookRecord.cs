using System.Collections.Generic;

namespace SnapRead.Models
{
    /// <summary>
    /// 개별 텍스트 파일의 독서 진행 상태와 메타데이터를 보관하는 레코드.
    /// </summary>
    public class BookRecord
    {
        /// <summary>파일 전체 크기 + 앞 16KB SHA-256 해시로 생성된 고유 식별자.</summary>
        public string BookId { get; set; }
        /// <summary>표시용 파일명.</summary>
        public string FileName { get; set; }
        /// <summary>마지막으로 확인된 파일 전체 경로.</summary>
        public string LastKnownPath { get; set; }
        /// <summary>사용 중인 인코딩 코드 페이지 (65001: UTF-8, 949: CP949).</summary>
        public int EncodingCodePage { get; set; }
        /// <summary>파일 전체 바이트 크기.</summary>
        public long TotalBytes { get; set; }
        /// <summary>현재 화면 좌측 상단 첫 글자의 원본 파일 바이트 오프셋.</summary>
        public long AnchorOffset { get; set; }
        /// <summary>마지막 독서 시각 (ISO-8601 형식).</summary>
        public string LastReadTime { get; set; }
    }

    /// <summary>
    /// 창 배치, 사이드바, 열려 있던 탭, 필터 옵션 등 전역 UI 상태를 보관하는 레코드.
    /// </summary>
    public class WindowStateRecord
    {
        public double Width { get; set; } = 1200;
        public double Height { get; set; } = 850;
        public double Left { get; set; } = 100;
        public double Top { get; set; } = 100;
        public bool IsMaximized { get; set; } = false;
        /// <summary>활성 테마 프리셋 인덱스 (0: F1, 1: F2, 2: F3).</summary>
        public int ActivePresetIndex { get; set; } = 0;
        /// <summary>컬럼 보기 모드 ("Auto", "Single", "Double").</summary>
        public string ColumnMode { get; set; } = "Auto";
        /// <summary>3줄 이상 연속 빈 줄 압축 필터 활성화 여부.</summary>
        public bool CompressBlankLines { get; set; } = false;
        /// <summary>서술 문단 첫 줄 전각 공백 들여쓰기 활성화 여부.</summary>
        public bool AutoIndentParagraphs { get; set; } = false;
        /// <summary>HDD 절전 대기 시 렉 방지를 위해 파일 전체를 메모리에 올려놓고 읽을지 여부.</summary>
        public bool LoadFileInMemory { get; set; } = false;
        public string LastOpenedBookId { get; set; }
        public string LastOpenedFilePath { get; set; }
        /// <summary>좌측 폴더 목록에 지정된 로컬 디렉터리 경로.</summary>
        public string LibraryFolderPath { get; set; }
        public bool IsLibraryPanelOpen { get; set; } = true;
        public double LibraryPanelWidth { get; set; } = 260;
        public bool IncludeSubfolders { get; set; } = false;
        /// <summary>종료 시 열려 있던 멀티 탭 파일 경로 목록.</summary>
        public List<string> OpenTabPaths { get; set; } = new List<string>();
        /// <summary>종료 시 활성화되어 있던 탭 인덱스.</summary>
        public int ActiveTabIndex { get; set; } = 0;
    }

    /// <summary>
    /// Data/history.json 직렬화 루트 모델.
    /// </summary>
    public class HistoryData
    {
        public List<BookRecord> Books { get; set; } = new List<BookRecord>();
        public WindowStateRecord WindowState { get; set; } = new WindowStateRecord();
    }
}
