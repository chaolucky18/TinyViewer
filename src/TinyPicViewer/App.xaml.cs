using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace TinyPicViewer
{
    public partial class App : Application
    {
        private bool showingError;

        public App()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Trace.TraceError("Unhandled UI exception: {0}", e.Exception);
            if (e.Exception is OutOfMemoryException)
            {
                // The terminating domain handler reports fatal failures once.
                return;
            }
            if (!showingError)
            {
                showingError = true;
                try
                {
                    MessageBox.Show(
                        $"程序遇到未处理的错误：{e.Exception.Message}\n\n程序将尝试继续运行。",
                        "TinyViewer",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                finally
                {
                    showingError = false;
                }
            }
            e.Handled = true;
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception;
            Trace.TraceError("Unhandled domain exception (terminating={0}): {1}", e.IsTerminating, exception);
            if (e.IsTerminating)
            {
                ReportFatal(exception);
            }
        }

        private void ReportFatal(Exception exception)
        {
            if (showingError)
            {
                return;
            }
            showingError = true;
            try
            {
                string detail = exception?.Message ?? "未知错误";
                MessageBox.Show(
                    $"程序发生严重错误，即将退出：{detail}",
                    "TinyViewer",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (Exception)
            {
                // Best effort error reporting.
            }
            finally
            {
                showingError = false;
            }
        }
    }
}
