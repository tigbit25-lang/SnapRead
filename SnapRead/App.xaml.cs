using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SnapRead.Views;

namespace SnapRead
{
    /// <summary>
    /// SnapRead 애플리케이션 진입점.
    /// CLI 인자 파일 열기, OnMainWindowClose 종료 정책, 전역 예외 처리 및 Data/error.log 기록을 담당합니다.
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            ShutdownMode = ShutdownMode.OnMainWindowClose;
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            string initialFile = null;
            if (e.Args != null && e.Args.Length > 0 && !string.IsNullOrWhiteSpace(e.Args[0]))
            {
                try
                {
                    if (File.Exists(e.Args[0]))
                        initialFile = e.Args[0];
                }
                catch
                {
                    // 잘못된 경로 문자열이 CLI 인자로 들어와도 기동을 방해하지 않음
                }
            }

            var mainWindow = new MainWindow(initialFile);
            MainWindow = mainWindow;
            mainWindow.Closed += (s, args) =>
            {
                try
                {
                    Shutdown(0);
                }
                catch
                {
                }
            };
            mainWindow.Show();
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogException("UI", e.Exception);
            try
            {
                MessageBox.Show(
                    "예기치 않은 오류가 발생했습니다:\n" + e.Exception.Message,
                    "SnapRead 오류",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
            }
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception;
            if (ex != null)
            {
                LogException("Domain", ex);
            }
        }

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            LogException("Task", e.Exception);
            e.SetObserved();
        }

        /// <summary>
        /// 예외 상세 정보와 스택 트레이스를 Data/error.log에 기록합니다. 로그가 2MB를 초과하면 이전 백업으로 회전합니다.
        /// </summary>
        public static void LogException(string source, Exception ex)
        {
            if (ex == null)
                return;

            try
            {
                string dataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data");
                Directory.CreateDirectory(dataDir);
                string logPath = Path.Combine(dataDir, "error.log");

                if (File.Exists(logPath))
                {
                    var fi = new FileInfo(logPath);
                    if (fi.Length > 2L * 1024 * 1024)
                    {
                        string oldLog = Path.Combine(dataDir, "error.old.log");
                        if (File.Exists(oldLog))
                            File.Delete(oldLog);
                        File.Move(logPath, oldLog);
                    }
                }

                var sb = new StringBuilder();
                sb.AppendLine("========================================");
                sb.AppendLine(string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}", DateTime.Now, source, ex.GetType().FullName));
                sb.AppendLine(ex.Message);
                sb.AppendLine(ex.StackTrace);
                if (ex.InnerException != null)
                {
                    sb.AppendLine("--- InnerException ---");
                    sb.AppendLine(ex.InnerException.ToString());
                }
                File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}
