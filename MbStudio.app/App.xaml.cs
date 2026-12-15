using System.Windows;
using MbStudio.app.Services;
using MbStudio.app.ViewModels;

namespace MbStudio.app
{
    /// <summary>
    /// 组合根：整个程序里"谁 new 谁"只在这里决定一次。
    ///
    /// 为什么不用 StartupUri：VM 有两个构造参数（弹窗服务、回到 UI 线程的入口），
    /// 其中一个还要求先有窗口对象（MessageBox 的 owner）。XAML 里 new 不出来，
    /// 所以窗口先建、VM 后建，再手工塞进去当 DataContext。
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            MainWindow window = new MainWindow();

            MainViewModel vm = new MainViewModel(
                new MessageBoxDialogService(window),
                // 已经在 UI 线程上就直接执行；否则排到 Dispatcher 队列（后台采集走这条路）
                action =>
                {
                    if (window.Dispatcher.CheckAccess()) action();
                    else window.Dispatcher.InvokeAsync(action);
                });

            window.DataContext = vm;

            window.Closed += (_, _) =>
            {
                vm.SaveConfigQuietly();        // 关窗时把当前参数落到 config.json
                vm.Shutdown();                 // 退订静态日志事件，否则下次建 VM 会重复打日志

                // 窗口已经在销毁，这里没有"回到 UI 线程再更新界面"的必要，
                // 也不该为了等干净而拖住退出。只发取消信号 + 兜底关端口；
                // 进程结束时内核会回收串口句柄。
                _ = vm.StopAndCloseAsync();
            };

            window.Show();
        }
    }
}
