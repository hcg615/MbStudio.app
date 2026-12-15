using System.Windows;

namespace MbStudio.app.Services
{
    /// <summary>
    /// IDialogService 的 WPF 实现：全程序**唯一**出现 MessageBox 的地方。
    /// owner 由构造时传入，所以弹窗始终贴在主窗口上，不会跑到屏幕角落、
    /// 也不会让主窗口还能被点到。
    /// </summary>
    public sealed class MessageBoxDialogService : IDialogService
    {
        private readonly Window _owner;

        public MessageBoxDialogService(Window owner) => _owner = owner;

        public void ShowWarning(string title, string message) =>
            MessageBox.Show(_owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
