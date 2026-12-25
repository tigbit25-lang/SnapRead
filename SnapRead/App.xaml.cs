using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SnapRead.Views;

namespace SnapRead
{
    /// <summary>
    /// SnapRead 애플리케이션 진입점.
    /// 단일 인스턴스 제어, CLI 인자 파일 열기, OnMainWindowClose 종료 정책, 전역 예외 처리 및 Data/error.log 기록을 담당합니다.
    /// </summary>
    public partial class App : Application
    {
        private const string SingleInstanceMutexName = @"Local\SnapRead_SingleInstance_Mutex";
        private const string SingleInstancePipeName = "SnapRead_SingleInstance_Pipe";

        private Mutex _instanceMutex;
        private bool _ownsMutex;
        private CancellationTokenSource _ipcCts;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            ShutdownMode = ShutdownMode.OnMainWindowClose;

            string initialFile = null;
            if (e.Args != null && e.Args.Length > 0 && !string.IsNullOrWhiteSpace(e.Args[0]))
            {
                try
                {
                    if (File.Exists(e.Args[0]))
                        initialFile = Path.GetFullPath(e.Args[0]);
                }
                catch
                {
                    // 잘못된 경로 문자열이 CLI 인자로 들어와도 기동을 방해하지 않음
                }
            }

            try
            {
                bool createdNew;
                _instanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew);
                _ownsMutex = createdNew;
            }
            catch (AbandonedMutexException)
            {
                // 비정상 종료된 이전 프로세스의 뮤텍스를 정상 인계받음
                _ownsMutex = true;
            }

            if (!_ownsMutex)
            {
                NotifyExistingInstance(initialFile);
                Shutdown(0);
                return;
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            var mainWindow = new MainWindow(initialFile);
            MainWindow = mainWindow;
            mainWindow.Closed += (s, args) =>
            {
                try
                {
                    Shutdown(0);
                }
                catch (InvalidOperationException)
                {
                    // 이미 종료 절차가 진행 중인 경우 무시
                }
            };
            mainWindow.Show();

            StartIpcServer();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_ipcCts != null)
            {
                _ipcCts.Cancel();
                _ipcCts.Dispose();
                _ipcCts = null;
            }

            if (_instanceMutex != null)
            {
                if (_ownsMutex)
                {
                    try
                    {
                        _instanceMutex.ReleaseMutex();
                    }
                    catch (ApplicationException)
                    {
                        // 종료 스레드 불일치 시 해제 오류 무시
                    }
                    _ownsMutex = false;
                }
                _instanceMutex.Dispose();
                _instanceMutex = null;
            }

            base.OnExit(e);
        }

        private static void NotifyExistingInstance(string filePath)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", SingleInstancePipeName, PipeDirection.Out))
                {
                    client.Connect(1500);
                    string payload = filePath ?? string.Empty;
                    byte[] bytes = Encoding.UTF8.GetBytes(payload);
                    client.Write(bytes, 0, bytes.Length);
                    client.Flush();
                }
            }
            catch (Exception ex)
            {
                LogException("SingleInstanceClient", ex);
            }
        }

        private void StartIpcServer()
        {
            _ipcCts = new CancellationTokenSource();
            var ct = _ipcCts.Token;

            Task.Run(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        using (var server = new NamedPipeServerStream(
                            SingleInstancePipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous))
                        {
                            var waitTask = server.WaitForConnectionAsync(ct);
                            waitTask.GetAwaiter().GetResult();

                            string receivedPath = null;
                            using (var reader = new StreamReader(server, Encoding.UTF8))
                            {
                                string text = reader.ReadToEnd().Trim();
                                if (!string.IsNullOrEmpty(text))
                                    receivedPath = text;
                            }

                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                var main = MainWindow as MainWindow;
                                if (main != null)
                                {
                                    main.ActivateFromExternalInstance(receivedPath);
                                }
                            }));
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        LogException("SingleInstanceServer", ex);
                        if (ct.IsCancellationRequested)
                            break;
                        Thread.Sleep(200);
                    }
                }
            }, ct);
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
        /// 예외 상세 정보와 스택 트레이스를 실행 파일 폴더의 error.log에 기록합니다. 로그가 2MB를 초과하면 이전 백업으로 회전합니다.
        /// </summary>
        public static void LogException(string source, Exception ex)
        {
            if (ex == null)
                return;

            try
            {
                string dataDir = AppDomain.CurrentDomain.BaseDirectory;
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
