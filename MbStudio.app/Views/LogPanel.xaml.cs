using System.Windows.Controls;
using System.Windows.Threading;

namespace MbStudio.app.Views
{
    public partial class LogPanel : UserControl
    {
        public LogPanel() => InitializeComponent();

        /// <summary>
        /// 第二处（也是最后一处）留在 code-behind 的东西：滚动位置。
        /// 它不属于数据，是纯视图状态——VM 里存"滚到第几行"没有意义，窗口大小一改就错了。
        ///
        /// 为什么用 Background 优先级：Text 刚换完那一刻，新文本还没排版，
        /// 此时 ScrollToEnd 滚到的是"上一版内容的末尾"。排完再滚，才真的到底。
        /// </summary>
        private void TxtLog_TextChanged(object sender, TextChangedEventArgs e) =>
            Dispatcher.InvokeAsync(() => txtLog.ScrollToEnd(), DispatcherPriority.Background);
    }
}
