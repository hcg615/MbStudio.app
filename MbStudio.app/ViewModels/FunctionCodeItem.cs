namespace MbStudio.app.ViewModels
{
    /// <summary>
    /// 功能码下拉项。
    /// 原来在 XAML 里写 &lt;ComboBoxItem Tag="15" /&gt;，功能码藏在字符串里：
    /// 每次用都要 GetSelectedTag + TryParse，写错一个字符不报错、只是行为怪。
    /// 换成一个强类型对象后，"下拉项"和"要发给从站的字节"绑在一起，不可能对不上。
    /// </summary>
    public sealed class FunctionCodeItem
    {
        public byte Code { get; init; }
        public string Display { get; init; } = string.Empty;

        /// <summary>ComboBox 不设 DisplayMemberPath 时也显示成人话，调试点起来方便</summary>
        public override string ToString() => Display;
    }
}
