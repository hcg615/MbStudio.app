using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MbStudio.app
{
    /// <summary>
    /// 数据监控表格的一行。DataGrid 绑定的是“属性名”，
    /// 所以要在值变化时发 PropertyChanged，否则界面不会刷新。
    /// </summary>
    public sealed class TagRow : INotifyPropertyChanged
    {
        public ushort Address { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Unit { get; init; } = string.Empty;

        /// <summary>缩放因子：设备传 235，实际是 23.5℃</summary>
        public double Scale { get; init; } = 1.0;

        private string _value = "—";
        private string _quality = "—";
        private string _updatedAt = "—";

        public string Value { get => _value; private set => Set(ref _value, value); }
        public string Quality { get => _quality; private set => Set(ref _quality, value); }
        public string UpdatedAt { get => _updatedAt; private set => Set(ref _updatedAt, value); }

        public void Update(ushort raw, DateTime time)
        {
            Value = (raw * Scale).ToString(Scale >= 1 ? "0" : "0.0");
            Quality = "良好";
            UpdatedAt = time.ToString("HH:mm:ss");
        }

        public void MarkFailure(string quality)
        {
            Value = "—";
            Quality = quality;
            UpdatedAt = DateTime.Now.ToString("HH:mm:ss");
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set(ref string field, string value, [CallerMemberName] string? propertyName = null)
        {
            if (field == value) return;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
