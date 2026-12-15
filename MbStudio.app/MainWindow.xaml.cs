using System.Windows;

namespace MbStudio.app
{
    /// <summary>
    /// 外壳窗口：只有一个构造函数。
    /// DataContext（MainViewModel）由 App.OnStartup 注入——因为 VM 需要两个界面层才能提供的东西
    /// （弹窗的 owner 窗口、回到 UI 线程的入口），这两样都得等窗口存在了才能造出来。
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow() => InitializeComponent();
    }
}
