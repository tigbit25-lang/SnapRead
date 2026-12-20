using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using SnapRead.Core;
using SnapRead.Models;

namespace SnapRead.Views
{
    /// <summary>
    /// 멀티 탭 독서에서 개별 열린 텍스트 파일의 세션 상태(FastFileReader, AnchorOffset, 페이지 맵 등)를 보관합니다.
    /// </summary>
    public sealed class BookTabSession : INotifyPropertyChanged, IDisposable
    {
        private bool _isActive;
        private Brush _tabBackground = Brushes.Transparent;
        private Brush _tabForeground = Brushes.Black;
        private Brush _tabBorderBrush = Brushes.Transparent;

        public FastFileReader Reader { get; private set; }
        public BookRecord Record { get; set; }
        public long AnchorOffset { get; set; }
        public PageSpread CurrentSpread { get; set; }
        public PageMapResult CurrentPageMap { get; set; }
        public PageSpreadCache PageCache { get; } = new PageSpreadCache();

        public string Title
        {
            get { return Reader != null ? Reader.FileName : string.Empty; }
        }

        public string FilePath
        {
            get { return Reader != null ? Reader.FilePath : string.Empty; }
        }

        public bool IsActive
        {
            get { return _isActive; }
            set
            {
                if (_isActive != value)
                {
                    _isActive = value;
                    OnPropertyChanged(nameof(IsActive));
                    OnPropertyChanged(nameof(TitleWeight));
                }
            }
        }

        public FontWeight TitleWeight
        {
            get { return _isActive ? FontWeights.SemiBold : FontWeights.Normal; }
        }

        public Brush TabBackground
        {
            get { return _tabBackground; }
            set
            {
                if (_tabBackground != value)
                {
                    _tabBackground = value;
                    OnPropertyChanged(nameof(TabBackground));
                }
            }
        }

        public Brush TabForeground
        {
            get { return _tabForeground; }
            set
            {
                if (_tabForeground != value)
                {
                    _tabForeground = value;
                    OnPropertyChanged(nameof(TabForeground));
                }
            }
        }

        public Brush TabBorderBrush
        {
            get { return _tabBorderBrush; }
            set
            {
                if (_tabBorderBrush != value)
                {
                    _tabBorderBrush = value;
                    OnPropertyChanged(nameof(TabBorderBrush));
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public BookTabSession(FastFileReader reader, BookRecord record, long initialOffset)
        {
            Reader = reader;
            Record = record;
            AnchorOffset = initialOffset;
        }

        public void UpdateTheme(Brush activeBg, Brush inactiveBg, Brush activeFg, Brush inactiveFg, Brush borderBrush)
        {
            TabBackground = _isActive ? activeBg : inactiveBg;
            TabForeground = _isActive ? activeFg : inactiveFg;
            TabBorderBrush = _isActive ? borderBrush : Brushes.Transparent;
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>
        /// 원본 파일 수정(예: 빈 줄 압축 저장) 전에 열려 있는 파일 핸들을 안전하게 해제합니다.
        /// </summary>
        public void ReleaseReader()
        {
            PageCache.Clear();
            CurrentSpread = null;
            CurrentPageMap = null;
            if (Reader != null)
            {
                Reader.Dispose();
                Reader = null;
            }
        }

        /// <summary>
        /// 파일 수정 후 새로 연 FastFileReader와 갱신된 BookRecord, 매핑된 오프셋으로 탭 세션을 교체합니다.
        /// </summary>
        public void ReplaceReader(FastFileReader newReader, BookRecord newRecord, long newAnchorOffset)
        {
            ReleaseReader();
            Reader = newReader;
            Record = newRecord;
            AnchorOffset = newAnchorOffset;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(FilePath));
        }

        public void Dispose()
        {
            ReleaseReader();
        }
    }
}
