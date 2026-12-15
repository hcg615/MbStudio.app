namespace MbStudio.app.Services
{
    /// <summary>
    /// VM 需要的"弹窗"能力抽象。
    /// 只有一句话的接口：VM 不引用 System.Windows，才能在无界面环境下被构造和测试。
    /// </summary>
    public interface IDialogService
    {
        /// <param name="title">标题，同时也当作分类（"参数错误" / "从站拒绝请求" / "通讯失败"）</param>
        /// <param name="message">正文</param>
        void ShowWarning(string title, string message);
    }
}
