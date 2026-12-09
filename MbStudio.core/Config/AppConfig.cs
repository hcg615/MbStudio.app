namespace MbStudio.core.Config
{
    /// <summary>
    /// config.json 的根。改这个文件就能换设备、换点位，不用重新编译。
    ///
    /// 放在 core 而不是 app：配置是数据，不认识 WPF。
    /// 以后做 CLI 版或后台服务版，这三个类和 ConfigStore 能直接复用。
    /// </summary>
    public sealed class AppConfig
    {
        public SerialConfig Serial { get; set; } = new();

        /// <summary>界面右侧"从站地址"的默认值</summary>
        public byte SlaveId { get; set; } = 1;

        public List<TagConfig> Tags { get; set; } = new();
    }

    /// <summary>
    /// 串口参数。校验位和停止位存字符串而不是枚举：
    /// JSON 里写 "parity": 0 没人看得懂，写 "None" 才是可读的配置文件。
    /// </summary>
    public sealed class SerialConfig
    {
        public string Port { get; set; } = "";
        public int BaudRate { get; set; } = 9600;
        public int DataBits { get; set; } = 8;
        public string Parity { get; set; } = "None";     // None / Odd / Even
        public string StopBits { get; set; } = "One";    // One / OnePointFive / Two
    }

    /// <summary>
    /// 一个点位（点表的一行）。这是"我打算从哪个地址读什么"的声明，
    /// 设备本身只知道"地址 0 里有个 16 位整数"，名字、单位、缩放全由这里解释。
    /// </summary>
    public sealed class TagConfig
    {
        public ushort Address { get; set; }
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";

        /// <summary>缩放：设备传 235、Scale 0.1 → 23.5</summary>
        public double Scale { get; set; } = 1.0;

        /// <summary>显示几位小数。默认 1，整数点位显式写 0</summary>
        public int Decimals { get; set; } = 1;

        /// <summary>
        /// 16 位按有符号解释。露点 -5.5℃ 在线上是 65531，
        /// 不当 short 读会显示成 6553.1。
        /// </summary>
        public bool Signed { get; set; }
    }
}
