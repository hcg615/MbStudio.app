using System.Windows.Controls;
using MbStudio.app.ViewModels;

namespace MbStudio.app.Views
{
    public partial class ConnectionPanel : UserControl
    {
        public ConnectionPanel() => InitializeComponent();

        /// <summary>
        /// 唯一留在 code-behind 的一处：ICommand 表达不了"下拉框被展开了"这件事。
        /// 这不是逻辑，是"给个时机刷列表"——所以数据怎么刷还是 VM 的 RefreshPort。
        /// </summary>
        private void CmbPort_DropDownOpened(object? sender, EventArgs e) =>
            (DataContext as MainViewModel)?.RefreshPort();
    }
}
