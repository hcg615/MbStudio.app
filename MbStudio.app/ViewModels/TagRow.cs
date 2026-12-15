using System.ComponentModel;
using System.Runtime.CompilerServices;
using MbStudio.core.Config;

namespace MbStudio.app.ViewModels
{
    /// <summary>
    /// 数据监控表格的一行（行级 ViewModel）。
    /// DataGrid 绑定的是"属性名"，所以要在值变化时发 PropertyChanged，否则界面不会刷新。
    ///
    /// 为什么它是 VM 而不是 Model：Address / Name / Unit 来自配置，属于数据；
    /// 而 Value 是"四舍五入到几位小数、单位要不要拼上"这类**为了显示**的加工结果。
    /// 把这些留在这里，界面就只需要一句 {Binding Value}。
    /// </summary>
    public sealed class TagRow : INotifyPropertyChanged
    {

        //不可变的熟悉，从配置中来
        public ushort Address { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Unit { get; init; } = string.Empty;

        /// <summary>缩放因子：设备传 235，实际是 23.5℃</summary>
        public double Scale { get; init; } = 1.0;

        /// <summary>
        /// 显示几位小数。用一个显式字段，而不是从 Scale 反推——
        /// Scale 0.1 想显示 "25.30" 这种需求真实存在，反推做不到。
        /// </summary>
        public int Decimals { get; init; } = 1;

        /// <summary>
        /// 16 位按有符号解释。露点 -5.5℃ 在线上是 65531，
        /// 不当 short 读就是 6553.1。
        /// </summary>
        public bool Signed { get; init; }

        // 需要通知 UI 变的动态属性（采集来）
        private string _value = "—";
        private string _quality = "—";
        private string _updatedAt = "—";

        public string Value { get => _value; private set => Set(ref _value, value); }
        public string Quality { get => _quality; private set => Set(ref _quality, value); }
        public string UpdatedAt { get => _updatedAt; private set => Set(ref _updatedAt, value); }

        /// <summary>从配置造一行：映射集中在这里，调用方不用逐字段抄一遍</summary>
        public static TagRow FromConfig(TagConfig config) => new()
        {
            Address = config.Address,
            Name = config.Name,
            Unit = config.Unit,
            Scale = config.Scale,
            Decimals = config.Decimals,
            Signed = config.Signed,
        };

        public void Update(ushort raw, DateTime time)
        {
            // unchecked + (short)：把同一串 16 位重新解释一遍，不是数值转换。
            // 65531 当 short 看就是 -5。
            int value = Signed ? unchecked((short)raw) : raw;

            // Decimals 来自配置文件，属于不可信输入：填个 -1 会让 ToString("F-1") 抛异常
            int digits = Math.Clamp(Decimals, 0, 6);

            Value = (value * Scale).ToString("F" + digits);
            Quality = "良好";
            UpdatedAt = time.ToString("HH:mm:ss");
        }

        public void MarkFailure(string quality)
        {
            Value = "—";
            Quality = quality;
            UpdatedAt = DateTime.Now.ToString("HH:mm:ss");
        }

        /// <summary>
        /// 这一轮没读它：地址落在采集窗口之外。
        /// 值保留（不清成 "—"），因为它是上一轮真实读到的数；质量写明原因，
        /// 让人一眼看出"这行不是坏了，是这次没采它"。
        /// </summary>
        public void MarkSkipped(string reason) => Quality = reason;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set(ref string field, string value, [CallerMemberName] string? propertyName = null)
        {
            if (field == value) return;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
