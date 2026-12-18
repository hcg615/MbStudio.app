using MbStudio.app.Mvvm;
using MbStudio.app.Services;
using MbStudio.core.Config;
using MbStudio.core.Interface;
using MbStudio.core.Service;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using System.Net;
using System.Windows.Input;

namespace MbStudio.app.ViewModels
{
    /// <summary>
    /// 主界面唯一的 ViewModel：**所有状态和所有动作都在这里**。
    ///
    /// 分工：
    ///   · 属性 —— 界面能看见的一切（串口参数、连接状态、手动调试输入、报文、日志、状态栏）
    ///   · 命令 —— 界面能触发的一切（打开/关闭、读、写、开始/停止采集、清空日志）
    ///   · 事件订阅 —— 静态日志总线、串口调度回调
    ///
    /// 这个类里**不应该出现**任何 System.Windows 的控件类型。
    /// 三处必须由界面提供的能力，都做成了构造函数参数（依赖注入）：
    ///   ① IDialogService  —— 弹窗（要有 owner 窗口）
    ///   ② uiPost          —— 回到 UI 线程（后台采集要改表格和日志）
    ///   ③ 绑定本身        —— CanExecute / IsEnabled 由 WPF 自己问
    /// </summary>
    public class MainViewModel : ObservableObject
    {
        /// <summary>日志最多留多少行。日志框是 TextBox，行数不设上限会越用越卡</summary>
        private const int MaxLogLines = 500;

        private readonly IDialogService _dialogs;

        /// <summary>把一段代码送回 UI 线程执行。已经在 UI 线程上就直接跑，不做无谓的延迟</summary>
        private readonly Action<Action> _uiPost;

        // ================= 连接状态 =================

        private bool _isConnected;
        private string? _connectedPort;

        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                if (SetProperty(ref _isConnected, value))
                    NotifyConnectionDependents();
                OnPropertyChanged(nameof(CanSwitchMode));
            }
        }

        public string? ConnectionPort
        {
            get => _connectedPort;
            set
            {
                if (SetProperty(ref _connectedPort, value))
                    NotifyConnectionDependents();
            }
        }

        /// <summary>
        /// 派生属性的集中通知。
        /// 纪律：一个属性的 get 里读到了谁，那个谁的 setter 就必须负责通知它。
        /// 这里少一句的后果是"灯变绿了，按钮文字还是打开串口"——绑定失败从不报错，只是不刷新。
        /// </summary>
        private void NotifyConnectionDependents()
        {
            OnPropertyChanged(nameof(ConnectionText));
            OnPropertyChanged(nameof(OpenCloseText));
        }
        //$"已连接到:{ConnectionPort}" : "未连接"
        public string ConnectionText => IsConnected ? (IsTcpMod? $"已连接到:{IpAdress}:{TcpPortText}": $"已连接到" +
            $":{ConnectionPort}") : "未连接";
        public string OpenCloseText => IsConnected ? (IsTcpMod? "关闭TCP":"关闭串口"):(IsTcpMod?"打开TCP":"打开串口");

        // ================= 串口参数 =================

        /// <summary>本机可用端口。ItemsSource 绑它，所以必须是 public</summary>
        public ObservableCollection<string> Ports { get; } = new();

        private string? _portName;
        public string? PortName
        {
            get => _portName;
            set => SetProperty(ref _portName, value);
        }

        private string _baudRateText = "9600";
        public string BaudRateText
        {
            get => _baudRateText;
            set => SetProperty(ref _baudRateText, value);
        }

        private string _dataBitsText = "8";
        public string DataBitsText
        {
            get => _dataBitsText;
            set => SetProperty(ref _dataBitsText, value);
        }

        private string _stopBitsText = "1";
        public string StopBitsText
        {
            get => _stopBitsText;
            set => SetProperty(ref _stopBitsText, value);
        }

        private string _parityText = "无";
        public string ParityText
        {
            get => _parityText;
            set => SetProperty(ref _parityText, value);
        }

        /// <summary>重新枚举本机串口。下拉框展开时调用，所以插拔 USB 转 485 后点开就刷新</summary>
        public void RefreshPort()
        {
            string? current = PortName;

            Ports.Clear();
            foreach (string name in SerialPort.GetPortNames().OrderBy(PortNumber))
                Ports.Add(name);

            // 换列表时绑定的 SelectedItem 会被冲成 null，所以先把原选中存下来再恢复
            PortName = current is not null && Ports.Contains(current) ? current : Ports.FirstOrDefault();
        }

        /// <summary>按数值排序，否则 COM10 会排在 COM2 前面</summary>
        private static int PortNumber(string name) =>
            name.Length > 3 && int.TryParse(name.AsSpan(3), out int number) ? number : int.MaxValue;

        /// <summary>把配置文件里的串口参数回填到属性上</summary>
        private void LoadFrom(AppConfig config)
        {
            SerialConfig serial = config.Serial;

            // 配置里的口可能已经拔掉了，那就退到第一个可用口，不强行保留一个不存在的名字
            PortName = !string.IsNullOrEmpty(serial.Port) && Ports.Contains(serial.Port)
                ? serial.Port
                : Ports.FirstOrDefault();

            // 白名单：config.json 里是别的值时退回 9600。
            // 不校验的话 SelectedValue 匹配不到任何一项，下拉框会变成空白
            BaudRateText = serial.BaudRate is 4800 or 9600 or 19200 or 38400 or 115200
                ? serial.BaudRate.ToString()
                : "9600";

            DataBitsText = serial.DataBits is 8 or 7 ? serial.DataBits.ToString() : "8";

            StopBitsText = serial.StopBits switch
            {
                "OnePointFive" => "1.5",
                "Two" => "2",
                _ => "1",
            };

            ParityText = serial.Parity switch
            {
                "Odd" => "奇",
                "Even" => "偶",
                _ => "无",
            };
        }

        /// <summary>把属性收回配置对象（只改内存，不落盘）</summary>
        private void WriteTo(AppConfig config)
        {
            config.Serial = new SerialConfig
            {
                Port = PortName ?? string.Empty,
                BaudRate = int.TryParse(BaudRateText, out int baud) ? baud : 9600,
                DataBits = int.TryParse(DataBitsText, out int bits) ? bits : 8,
                StopBits = StopBitsText switch
                {
                    "1.5" => "OnePointFive",
                    "2" => "Two",
                    _ => "One",
                },
                Parity = ParityText switch
                {
                    "奇" => "Odd",
                    "偶" => "Even",
                    _ => "None",
                },
            };
        }

        // ================= 手动调试的输入 =================

        /// <summary>功能码下拉项。强类型，不再靠 Tag 字符串传值</summary>
        public ObservableCollection<FunctionCodeItem> FunctionCodes { get; } = new()
        {
            new() { Code = 0x01, Display = "01 读线圈" },
            new() { Code = 0x02, Display = "02 读离散输入" },
            new() { Code = 0x03, Display = "03 读保持寄存器" },
            new() { Code = 0x04, Display = "04 读输入寄存器" },
            new() { Code = 0x05, Display = "05 写单个线圈" },
            new() { Code = 0x06, Display = "06 写单个寄存器" },
            new() { Code = 0x0F, Display = "0F 写多个线圈" },
            new() { Code = 0x10, Display = "10 写多个寄存器" },
        };

        private FunctionCodeItem? _selectedFunctionCode;
        public FunctionCodeItem? SelectedFunctionCode
        {
            get => _selectedFunctionCode;
            set
            {
                if (!SetProperty(ref _selectedFunctionCode, value)) return;

                // 换功能码会连带改"数量"这一格的长相，所以在这里一并处理
                ApplyQuantityLock();
            }
        }

        private string _slaveIdText = "1";
        public string SlaveIdText
        {
            get => _slaveIdText;
            set => SetProperty(ref _slaveIdText, value);
        }

        private string _startAddressText = "0";
        public string StartAddressText
        {
            get => _startAddressText;
            set => SetProperty(ref _startAddressText, value);
        }

        private string _quantityText = "1";
        public string QuantityText
        {
            get => _quantityText;
            set => SetProperty(ref _quantityText, value);
        }

        private string _writeValueText = "0";
        public string WriteValueText
        {
            get => _writeValueText;
            set => SetProperty(ref _writeValueText, value);
        }

        /// <summary>进 05 / 06 之前用户填的数量，切走时原样还回去</summary>
        private string _quantityBackup = "1";

        /// <summary>数量格现在是不是被锁着（用来判断"要不要还原"）</summary>
        private bool _quantityLocked;

        /// <summary>
        /// 单点写（05 线圈 / 06 寄存器）锁数量：只有 1 这一种可能。
        /// 留着可编辑会让人以为能写多个——实际发出去的仍是单点帧。
        /// </summary>
        public bool IsQuantityLocked => SelectedFunctionCode?.Code is 0x05 or 0x06;

        /// <summary>锁定时给鼠标悬停看的解释，不锁时为 null（WPF 不显示空 ToolTip）</summary>
        public string? QuantityLockTip =>
            SelectedFunctionCode?.Code switch
            {
                0x05 => "05 写单个线圈：数量固定为 1",
                0x06 => "06 写单个寄存器：数量固定为 1",
                _ => null,
            };

        /// <summary>
        /// 锁 / 解锁数量格。只改属性，长相交给界面（IsReadOnly 走绑定、灰底走 DataTrigger）：
        /// 判断标准一句话——VM 里出现 System.Windows.Media 就是漏了。
        /// </summary>
        private void ApplyQuantityLock()
        {
            bool locked = IsQuantityLocked;

            if (locked && !_quantityLocked)
            {
                _quantityBackup = QuantityText;
                QuantityText = "1";
                _quantityLocked = true;
            }
            else if (!locked && _quantityLocked)
            {
                QuantityText = _quantityBackup;
                _quantityLocked = false;
            }

            OnPropertyChanged(nameof(IsQuantityLocked));
            OnPropertyChanged(nameof(QuantityLockTip));
        }

        // ================= 采集 =================

        /// <summary>点表。DataGrid 的 ItemsSource 绑它，所以必须是 public</summary>
        public ObservableCollection<TagRow> Tags { get; } = new();

        /// <summary>
        /// 采集窗口 = 点表自己的地址范围（最小地址 ~ 最大地址），数量 = 这个跨度。
        /// 为什么不跟手动调试的「起始地址 / 数量」走：
        ///   采集的目标是"把点表上的每个点都刷出来"，点表有 4 个点就必须读到第 4 个，
        ///   跟手动那两格毫无关系。手动调试里填的数量只属于那一次「读取 / 写入」。
        /// 显示在「数据监控」标题旁，采集期间显示的是**正在跑的**那一组（开始时锁进 _pollStart / _pollCount）。
        /// </summary>
        public string PollRangeText
        {
            get
            {
                if (Tags.Count == 0) return "点表为空";

                if (IsPolling)
                    return DescribeRange(_pollStart, _pollCount);

                if (!TryGetTagWindow(out int start, out int count))
                    return $"点表跨度 {count} 超过 125，无法一次采集";

                return DescribeRange(start, count);
            }
        }

        private static string DescribeRange(int start, int count) =>
            count == 1
                ? $"采集窗口 {start} · 1 个寄存器"
                : $"采集窗口 {start}~{start + count - 1} · {count} 个寄存器";

        /// <summary>
        /// 从点表算出要读的起始地址和数量：起始 = 最小地址，数量 = 最大地址 - 最小地址 + 1。
        /// 地址留空档也照读（多读几个没用的寄存器），因为 03 只能一次读一段**连续**地址。
        /// 返回 false 表示点表为空或跨度超过协议上限 125，此时 count 里带的是跨度，供提示文案用。
        /// </summary>
        private bool TryGetTagWindow(out int start, out int count)
        {
            start = 0;
            count = 0;

            if (Tags.Count == 0) return false;

            int min = Tags.Min(t => t.Address);
            int max = Tags.Max(t => t.Address);

            start = min;
            count = max - min + 1;

            // 03 一次最多 125 个寄存器，跨度超了就必须拆成多次读（这里先拦住并说明）
            return count <= 125;
        }

        private bool _isPolling;
        public bool IsPolling
        {
            get => _isPolling;
            private set
            {
                if (SetProperty(ref _isPolling, value))
                {
                    CommandManager.InvalidateRequerySuggested();   // 开始/停止两个按钮的亮灭跟着变
                    OnPropertyChanged(nameof(PollRangeText));      // 采集换用"已锁定"的窗口，标题要跟着换
                    OnPropertyChanged(nameof(CanSwitchMode));
                }
            }
        }

        // 开始采集时把「起始地址 / 数量」（由点表算出来的）锁进这两个字段：
        //   ① 后台线程不用每轮重算，也不必读界面的字符串；
        //   ② 标题旁显示的区间就是这轮实际发出去的区间，不会骗人。
        private int _pollStart;
        private int _pollCount;

        // 从站地址也一起锁：原来采集用 _config.SlaveId、日志用同一处，
        // 而手动读取用界面上的「从站地址」，两边可能不是同一个数——这类"看着一样其实两套"最难查。
        private byte _pollSlaveId;

        /// <summary>手动读 / 写的互斥标志：一次只允许一个在跑（同一条总线上，报文快照会被搅混）</summary>
        private bool _busy;

        // ================= 显示区 =================

        private string _sendFrameHex = "—";
        public string SendFrameHex
        {
            get => _sendFrameHex;
            set => SetProperty(ref _sendFrameHex, value);
        }

        private string _recvFrameHex = "—";
        public string RecvFrameHex
        {
            get => _recvFrameHex;
            set => SetProperty(ref _recvFrameHex, value);
        }

        /// <summary>
        /// 采集自己的报文快照，显示在「数据监控」底部。
        /// 为什么单独一格：采集每 500ms 一帧，如果写进手动调试那三个框，
        /// 手动读出来的内容活不过半秒 —— 看起来就像"数量填什么都没用"。
        /// </summary>
        private string _pollFrameText = "—";
        public string PollFrameText
        {
            get => _pollFrameText;
            set => SetProperty(ref _pollFrameText, value);
        }

        private string _parseResult = string.Empty;
        public string ParseResult
        {
            get => _parseResult;
            set => SetProperty(ref _parseResult, value);
        }

        private string _statusLeft = "发送 0 帧   失败 0   成功率 —   平均 —";
        public string StatusLeft
        {
            get => _statusLeft;
            private set => SetProperty(ref _statusLeft, value);
        }

        private string _statusRight = "就绪";
        public string StatusRight
        {
            get => _statusRight;
            private set => SetProperty(ref _statusRight, value);
        }

        private string _logText = string.Empty;
        public string LogText
        {
            get => _logText;
            private set => SetProperty(ref _logText, value);
        }

        /// <summary>日志行缓冲：只为裁剪用的队列，界面看的是拼好的 LogText</summary>
        private readonly Queue<string> _logLines = new();


        //TCP
        private bool _isTcpMod = false;
        public bool IsTcpMod
        {
            get => _isTcpMod;
            set
            {
                if (!CanSwitchMode) return;
                SetProperty(ref _isTcpMod, value);
                NotifyConnectionDependents();
            }
        }
        private string _ipAdress = "127.0.0.1";
        public string IpAdress
        {
            get => _ipAdress;
            set => SetProperty(ref _ipAdress, value);
        }

        private string _tcpPortText = "8083";
        public string TcpPortText
        {
            get => _tcpPortText;
            set => SetProperty(ref _tcpPortText, value);
        }
        public bool CanSwitchMode => !IsConnected && !IsPolling;
        // ================= 命令 =================

        public ICommand OpenCloseCommand { get; }
        public ICommand ReadCommand { get; }
        public ICommand WriteCommand { get; }
        public ICommand StartPollingCommand { get; }
        public ICommand StopPollingCommand { get; }
        public ICommand ClearLogCommand { get; }

        // ================= 底层对象 =================

        private IModbusTransport? _transport;
        private ModbusRtuMaster? _master;
        private PollingService? _poller;

        /// <summary>config.json 里的配置：串口参数 + 从站地址 + 点表</summary>
        private AppConfig _config = new();

        public MainViewModel(IDialogService dialogs, Action<Action> uiPost)
        {
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _uiPost = uiPost ?? throw new ArgumentNullException(nameof(uiPost));

            OpenCloseCommand = new AsyncRelayCommand(OpenCloseAsync, onError: ex => Log("操作失败：" + ex.Message, LogManage.LogLevel.error));

            // 读 / 写：连着才能点，且同一时刻只能有一个在跑（_busy）
            ReadCommand = new AsyncRelayCommand(ReadAsync, () => IsConnected && !_busy, ex => Log("操作失败：" + ex.Message, LogManage.LogLevel.error));
            WriteCommand = new AsyncRelayCommand(WriteAsync, () => IsConnected && !_busy, ex => Log("操作失败：" + ex.Message, LogManage.LogLevel.error));

            // 采集：连着才能开始，正在采集才能停
            StartPollingCommand = new AsyncRelayCommand(StartPollingAsync, () => IsConnected && !IsPolling, ex => Log("操作失败：" + ex.Message, LogManage.LogLevel.error));
            StopPollingCommand = new AsyncRelayCommand(StopPollingAsync, () => IsPolling, ex => Log("操作失败：" + ex.Message, LogManage.LogLevel.error));

            ClearLogCommand = new RelayCommand(ClearLog);

            // 先订阅日志，再读配置：配置读坏、点表跨度超限这类告警要能在界面上看见。
            // 反过来的话，Load 里发的日志会在没人监听时直接丢掉，界面毫无痕迹。
            LogManage.LogMessage += OnLogMessage;

            _config = ConfigStore.Load();

            InitTags();

            RefreshPort();
            LoadFrom(_config);
            SlaveIdText = _config.SlaveId.ToString();

            // 初始功能码取列表第一项（01 读线圈），并让数量格按它对齐一次
            SelectedFunctionCode = FunctionCodes[0];
            ApplyQuantityLock();

            // 启动时就是"未连接"：点表整列置为未连接，状态栏归零。
            // 走同一个 SetConnected，保证和"断开"完全同一条路径
            SetConnected(false);

            Log("就绪：选一个串口后点「打开串口」。插拔 USB 转 485 后重新点开下拉框即可刷新列表。", LogManage.LogLevel.Info);
        }

        /// <summary>
        /// 点表来自 config.json：换设备只改配置，不用改代码。
        /// 这是"练习项目"和"工具"的分界线——用户不该为了换个点位去重新编译。
        ///
        /// 顺序按**地址由低到高**，不信配置文件里的书写顺序：
        /// 点表这个概念本身就该是"地址从下往上排"，配置文件是人手写的，
        /// 谁往里插一行都不该让表格看起来像乱的。
        /// </summary>
        private void InitTags()
        {
            Tags.Clear();

            foreach (TagConfig tag in _config.Tags.OrderBy(t => t.Address))
                Tags.Add(TagRow.FromConfig(tag));

            // 采集窗口就是"最小地址 ~ 最大地址"，一次最多读 125 个寄存器（协议上限）。
            // 跨度超了没法一次读完，启动时就提醒一次，比让人点「开始采集」后被拦下来要好。
            if (Tags.Count >= 2)
            {
                int span = Tags.Max(t => t.Address) - Tags.Min(t => t.Address) + 1;
                if (span > 125)
                    Log($"点表地址跨度 {span} 超过 125，无法开始采集：请把点表拆成多段（分段读要另外实现）", LogManage.LogLevel.warning);
            }
        }
        /// <summary>
        /// 对端关闭连接后的统一收尾：停采集、释放 transport、把界面置回未连接。
        /// </summary>
        private async Task HandleConnectionLostAsync()
        {
            if (!IsConnected) return;

            Log("连接已被对端关闭，请重新打开。", LogManage.LogLevel.warning);

            await StopAndCloseAsync();   // 停轮询 + 清空 _poller/_master/_transport + Dispose
            SetConnected(false);         // 灯变红、点表置未连接、按钮状态刷新
        }


        // ================= 打开 / 关闭串口 =================

        private async Task OpenCloseAsync()
        {
            if (_transport?.IsOpen == true)
            {
                await CloseTransportAsync();
                return;
            }
            IModbusFrameCodec codec;
            IModbusTransport transport;
            string target;
            if (IsTcpMod)
            {
                string host = IpAdress.Trim();
                if (string.IsNullOrEmpty(host))
                {
                    Log("请填写设备 IP 地址。", LogManage.LogLevel.warning);
                    return;
                }
                if(!int.TryParse(TcpPortText,out int port) || port <1 || port > 65535)
                {
                    Log("端口必须是 1~65535 的整数。", LogManage.LogLevel.warning);
                    return;
                }
                transport = new TcpModbusTransport(host, port);
                codec = new ModbusTcpCodec();
                target = $"{host}:{port}";
            }
            else
            {
                string? portName = PortName;
                if (string.IsNullOrEmpty(portName))
                {
                    Log("未发现可用串口：检查 USB 转 485 是否插好、驱动是否已安装。", LogManage.LogLevel.warning);
                    return;
                }
                // 参数组合不合法（波特率越界、数据位 5/6）会在构造函数里就抛 ArgumentException，
                // 所以 new 和 Open 必须在同一个 try 里
                transport = new SerialRtuTransport(
                    portName,
                    int.Parse(BaudRateText),
                    ToParity(ParityText),
                    int.Parse(DataBitsText),
                    ToStopBits(StopBitsText));
                codec = new ModbusRtuCodec();
                target = portName;
            }
            try
            {
                transport.Open();

                _transport = transport;
                _master = new ModbusRtuMaster(transport, codec);

                // 调度层持有 master：所有读写都从它出去，VM 这层不再碰锁和 Task
                _poller = new PollingService(_master);

                SetConnected(true,target);
                Log($"已打开：{target}", LogManage.LogLevel.Info);
            }
            catch (Exception ex)
            {
                // 打开一半失败：把建了一半的字段清掉，否则下次点"打开"会看到残留的旧对象
                _transport = null;
                _master = null;
                _poller = null;
                transport.Dispose();
                SetConnected(false);
                Log($"打开失败：{DescribeOpenError(ex, target)}", LogManage.LogLevel.error);
            }
        }

        private async Task CloseTransportAsync()
        {
            await StopAndCloseAsync();
            SetConnected(false);
        }

        /// <summary>
        /// 停轮询 + 关端口。窗口关闭时也调它，所以是 public。
        /// **先摘字段、再 await**：await 期间 UI 线程照常跑，用户可能又点"打开串口"，
        /// 那时它看到的是 null，不会和这里正在收尾的旧对象打架。
        /// </summary>
        public async Task StopAndCloseAsync()
        {
            PollingService? poller = _poller;
            IModbusTransport? transport = _transport;

            _poller = null;
            _master = null;
            _transport = null;
            IsPolling = false;

            if (poller is not null)
            {
                await poller.StopAsync();   // 顺序不能反：先停调度，再关端口
            }

            // 到这里后台循环已经退出，没有任何线程在碰串口了，可以安全释放
            transport?.Dispose();
        }

        /// <summary>
        /// 连接状态真的变了之后：改状态、清点表、存可用参数、刷统计。
        /// 按钮亮灭不在这一层——那是命令的 CanExecute 的事，WPF 自己问。
        /// </summary>
        private void SetConnected(bool connected,string?endPoint = null)
        {
            ConnectionPort = connected ? (endPoint ?? PortName) : null;
            IsConnected = connected;

            if (!connected)
            {
                foreach (TagRow tag in Tags) tag.MarkFailure("未连接");
            }
            else
            {
                // 这一组参数被证明能用（端口真的打开了），存下来，下次启动不用再选
                SaveConfigQuietly();
            }

            RefreshStatus();
            CommandManager.InvalidateRequerySuggested();   // 读 / 写 / 开始采集的亮灭跟着连接状态走
        }

        private static Parity ToParity(string text) => text switch
        {
            "奇" => Parity.Odd,
            "偶" => Parity.Even,
            _ => Parity.None
        };

        private static StopBits ToStopBits(string text) => text switch
        {
            "1.5" => StopBits.OnePointFive,
            "2" => StopBits.Two,
            _ => StopBits.One
        };

        /// <summary>把串口异常翻译成用户能看懂的一句话，原始 ex 留给调试</summary>
        private static string DescribeOpenError(Exception ex, string portName) => ex switch
        {
            UnauthorizedAccessException => $"{portName} 被其他程序占用（或系统拒绝访问），请关闭占用它的软件后重试",
            IOException => $"{portName} 不存在或设备已拔出，检查 USB 转 485 和驱动",
            ArgumentException => $"端口 {portName} 参数组合不合法（检查波特率 / 数据位 / 停止位）",
            _ => ex.Message
        };

        // ================= 手动读 =================

        private async Task ReadAsync()
        {
            ModbusRtuMaster? master = _master;
            PollingService? poller = _poller;
            if (master is null || poller is null)
            {
                Log("请先打开串口", LogManage.LogLevel.warning);
                return;
            }

            if (_busy)
            {
                Log("上一次操作还没结束", LogManage.LogLevel.warning);
                return;
            }

            if (!TryReadInputs(out byte slaveId, out byte functionCode, out ushort address, out ushort quantity))
                return;

            _busy = true;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                string text;

                // 锁和 Task 全在 PollingService 里，这里只管挑功能码 + 格式化结果。
                // 一行 Task.Run 都不用写，await 回来就在 UI 线程上。
                switch (functionCode)
                {
                    case 0x03:
                    case 0x04:
                    {
                        ushort[] regs = functionCode == 0x03
                            ? await poller.ReadHoldingRegistersAsync(slaveId, address, quantity)
                            : await poller.ReadInputRegistersAsync(slaveId, address, quantity);

                        // 把实际发出去的参数一起打出来：这样"我填 3 它读 4"这种情况
                        // 一眼就能看到到底是数量没传进去，还是看到的根本不是这一次的帧
                        text = $"读取成功（从站 {slaveId} · 0x{functionCode:X2} · 起始 {address} · 数量 {quantity}）：{regs.Length} 个寄存器"
                               + Environment.NewLine
                               + string.Join("  ", regs.Select((v, i) => $"[{address + i}]={v}"));
                        break;
                    }
                    case 0x01:
                    case 0x02:
                    {
                        bool[] coils = functionCode == 0x01
                            ? await poller.ReadCoilsAsync(slaveId, address, quantity)
                            : await poller.ReadDiscreteInputsAsync(slaveId, address, quantity);

                        text = $"读取成功（从站 {slaveId} · 0x{functionCode:X2} · 起始 {address} · 数量 {quantity}）：{coils.Length} 个线圈"
                               + Environment.NewLine
                               + string.Join("  ", coils.Select((v, i) => $"[{address + i}]={(v ? 1 : 0)}"));
                        break;
                    }
                    default:
                        throw new InvalidOperationException($"功能码 0x{functionCode:X2} 不是读操作");
                }

                // 报文快照放在锁外读：此时那一次请求已经结束，_busy 保证没人再改它们
                ShowFrames(master.LastRequestHex, master.LastResponseHex, text);
            }
            catch (ModbusSlaveException ex)
            {

                // 从站明确拒绝：它活着，只是不执行这个请求（功能码不支持、地址越界、值非法）。
                // 这是最该弹出来的一类 —— 用户能立刻知道"我选的功能码这个从站根本不支持"，
                // 而不是盯着日志猜。应答帧已经完整收到并解析过，报文框照样显示。
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "从站拒绝：" + ex.Message);
                ShowError("从站拒绝请求", ex.Message, LogManage.LogLevel.error);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // 参数错 / 用法错：重试一万次答案也一样，不是通讯故障。
                // 这类必须弹窗 —— 只有用户自己能改，藏在日志里他只会觉得"点了没反应"。
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "参数错误：" + ex.Message);
                ShowInputError(ex.Message);
            }
            catch (Exception ex)
            {
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "读取失败：" + ex.Message);
                ShowError("通讯失败", ex.Message, LogManage.LogLevel.error);

                if (_transport is not null && !_transport.IsOpen)
                    await HandleConnectionLostAsync();
            }

            finally
            {
                _busy = false;
                RefreshStatus();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        // ================= 手动写 =================

        private async Task WriteAsync()
        {
            ModbusRtuMaster? master = _master;
            PollingService? poller = _poller;
            if (master is null || poller is null)
            {
                Log("请先打开串口", LogManage.LogLevel.warning);
                return;
            }

            if (_busy)
            {
                Log("上一次操作还没结束", LogManage.LogLevel.warning);
                return;
            }

            if (!TryReadInputs(out byte slaveId, out byte functionCode, out ushort address, out ushort quantity))
                return;

            ushort value = 0;
            bool[]? coilBits = null;
            ushort[]? regValues = null;

            if (functionCode == 0x0F)
            {
                string bits = WriteValueText.Trim();
                if (bits.Length != quantity)
                {
                    Log($"位串长度必须等于数量 {quantity}", LogManage.LogLevel.warning);
                    return;
                }
                if (bits.Any(c => c != '0' && c != '1'))
                {
                    Log("位串只能包含 0 和 1，例如 1011", LogManage.LogLevel.warning);
                    return;
                }
                coilBits = bits.Select(c => c == '1').ToArray();
            }
            else if (functionCode == 0x10)
            {
                string[] parts = WriteValueText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length != quantity)
                {
                    Log($"寄存器值个数必须等于数量 {quantity}，用逗号分隔", LogManage.LogLevel.warning);
                    return;
                }

                regValues = new ushort[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                {
                    if (!ushort.TryParse(parts[i], out regValues[i]))
                    {
                        Log($"第 {i + 1} 个寄存器值不是 0~65535 的整数：{parts[i]}", LogManage.LogLevel.warning);
                        return;
                    }
                }
            }
            else if (!ushort.TryParse(WriteValueText, out value))
            {
                Log("写入值必须是 0~65535 的整数", LogManage.LogLevel.warning);
                return;
            }



            _busy = true;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                string text;

                switch (functionCode)
                {
                    case 0x06:
                        await poller.WriteSingleRegisterAsync(slaveId, address, value);
                        text = $"写入成功：寄存器 [{address}] = {value}";
                        break;

                    case 0x05:
                        await poller.WriteSingleCoilAsync(slaveId, address, value != 0);
                        text = $"写入成功：线圈 [{address}] = {(value != 0 ? "ON(0xFF00)" : "OFF(0x0000)")}";
                        break;

                    case 0x10:
                    {
                            ushort[] values = regValues!;

                            await poller.WriteMultipleRegistersAsync(slaveId, address, values);
                            text = $"写入成功：{values.Length} 个寄存器 = {string.Join(", ", values)}";
                            break;
                        }

                    case 0x0F:
                    {
                            bool[] coils = coilBits!;

                            await poller.WriteMultipleCoilsAsync(slaveId, address, coils);
                            text = $"写入成功：{coils.Length} 个线圈 = {string.Join(",", coils.Select(c => c ? 1 : 0))}";
                            break;
                        }

                    default:
                        throw new InvalidOperationException($"功能码 0x{functionCode:X2} 不是写操作");
                }

                ShowFrames(master.LastRequestHex, master.LastResponseHex, text);
            }
            catch (ModbusSlaveException ex)
            {
                // 同读：从站拒绝是最有信息量的失败，必须弹出来
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "从站拒绝：" + ex.Message);
                ShowError("从站拒绝请求", ex.Message, LogManage.LogLevel.error);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // 同读：参数错走弹窗，不混进通讯失败
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "参数错误：" + ex.Message);
                ShowInputError(ex.Message);
            }
            catch (Exception ex)
            {
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "写入失败：" + ex.Message);
                ShowError("通讯失败", ex.Message, LogManage.LogLevel.error);

                if (_transport is not null && !_transport.IsOpen)
                    await HandleConnectionLostAsync();
            }

            finally
            {
                _busy = false;
                RefreshStatus();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        // ================= 采集 =================

        private Task StartPollingAsync()
        {
            PollingService? poller = _poller;
            if (poller is null) return Task.CompletedTask;

            // 从站地址还是界面上的那一个：它属于"连哪台设备"，不是"读几个"
            if (!byte.TryParse(SlaveIdText, out byte slaveId) || slaveId is 0 or > 247)
            {
                ShowInputError("从站地址必须是 1~247 的整数");
                return Task.CompletedTask;
            }

            // 采集窗口由**点表**决定，不读手动调试的起始地址 / 数量：
            //   采集要的是"点表上每一个点都刷出来"，手动那两格只服务于一次「读取 / 写入」。
            if (!TryGetTagWindow(out int start, out int quantity))
            {
                ShowInputError("点表为空，或地址跨度超过 125 个寄存器（03 功能码一次的上限）");
                return Task.CompletedTask;
            }

            _pollStart = start;
            _pollCount = quantity;
            _pollSlaveId = slaveId;

            poller.Start(PollOnce, 500);   // 500ms 一次

            IsPolling = true;              // 只改属性，两个按钮的亮灭由 CanExecute 决定

            string range = quantity == 1 ? $"{start}" : $"{start}~{start + quantity - 1}";
            Log($"开始采集：从站 {SlaveIdText}，保持寄存器 {range}（{quantity} 个，按点表），每 500ms 一次", LogManage.LogLevel.Info);
            return Task.CompletedTask;
        }

        private async Task StopPollingAsync()
        {
            PollingService? poller = _poller;
            if (poller is null)
            {
                IsPolling = false;
                return;
            }

            // 停止期间两个按钮都不可用：AsyncRelayCommand 在 await 期间挡住重复执行，
            // 而"开始"的 CanExecute 还要求 !IsPolling，所以它也是灰的。
            Log("正在停止采集…", LogManage.LogLevel.Info);

            try
            {
                await poller.StopAsync();
            }
            catch (Exception ex)
            {
                Log("停止采集出错：" + ex.Message, LogManage.LogLevel.error);
            }

            IsPolling = false;
            Log("已停止采集", LogManage.LogLevel.Info);
        }

        /// <summary>
        /// 一轮采样。由 PollingService 的循环调用，**已经在锁里、已经在后台线程上**，
        /// 所以这里直接调 master 的同步方法，不要 await、不要 Task.Run。
        /// 两条铁律：
        ///   ① 不能直接碰控件/集合，必须回到 UI 线程
        ///      （ObservableCollection 跨线程改会抛 NotSupportedException）
        ///   ② 异常必须自己接住 —— Task 里没人接的异常会静默消失，界面毫无反应
        /// </summary>
        private void PollOnce(IModbusMaster master)
        {
            try
            {
                // 窗口在 StartPollingAsync 里已经按点表算好并锁进字段：
                // 后台线程不碰属性、不读界面字符串，一轮里只有一套参数。
                int start = _pollStart;
                int quantity = _pollCount;

                ushort[] regs = master.ReadHoldingRegisters(_pollSlaveId, (ushort)start, (ushort)quantity);
                string requestHex = master.LastRequestHex;
                string responseHex = master.LastResponseHex;

                _uiPost(() =>
                {
                    DateTime now = DateTime.Now;

                    // 按地址换算下标：点表地址不要求从 0 开始、也不要求连续
                    foreach (TagRow tag in Tags)
                    {
                        int index = tag.Address - start;
                        if (index >= 0 && index < regs.Length)
                            tag.Update(regs[index], now);
                        else
                            tag.MarkSkipped("不在采集区间");   // 窗口外的点位保留旧值，但标明原因
                    }

                    // 采集的报文走自己那一格。
                    // 以前写进「手动调试」的发送/接收/解析三个框，结果是每 500ms 把
                    // 手动读出来的内容盖掉一次 —— 表现就是"数量填什么都没用，总是读全部"。
                    PollFrameText = $"发 {requestHex}{Environment.NewLine}收 {responseHex}";

                    RefreshStatus();
                });
            }
            catch (Exception ex)
            {
                string message = ex.Message;

                _uiPost(() =>
                {
                    Log("采集失败：" + message, LogManage.LogLevel.error);

                    if (_transport is not null && !_transport.IsOpen)
                    {
                        // 断线：走统一收尾，会顺带停掉轮询、置 IsPolling/IsConnected 为 false
                        _ = HandleConnectionLostAsync();
                    }
                    else if (IsConnected)
                    {
                        foreach (TagRow tag in Tags) tag.MarkFailure("通讯失败");
                        RefreshStatus();
                    }
                });
            }

        }

        // ================= 输入校验 =================

        private bool TryReadInputs(out byte slaveId, out byte functionCode, out ushort address, out ushort quantity)
        {
            slaveId = 0;
            functionCode = 0;
            address = 0;
            quantity = 1;

            if (!byte.TryParse(SlaveIdText, out slaveId))
            {
                ShowInputError("从站地址必须是 1~247 的整数");
                return false;
            }

            if (SelectedFunctionCode is null)
            {
                ShowInputError("功能码没选中");
                return false;
            }
            functionCode = SelectedFunctionCode.Code;

            if (!ushort.TryParse(StartAddressText, out address))
            {
                ShowInputError("起始地址必须是 0~65535 的整数");
                return false;
            }

            if (!ushort.TryParse(QuantityText, out quantity) || quantity == 0)
            {
                ShowInputError("数量必须是大于 0 的整数");
                return false;
            }

            // 数量上限跟功能码绑死。放在这里校验，而不是等 core 抛异常再回来：
            //   ① 用户马上看到提示，不用等一次"读取失败"；
            //   ② 请求根本不会发上总线，SuccessCount/FailCount 不会被"自己填错"污染。
            // 数字来自协议：01/02 最多 2000 位；03/04 最多 125 个寄存器；
            // 10 最多 123（帧里多一个字节数字段）；0F 最多 1968（位打包 246 字节）。
            int maxQuantity = functionCode switch
            {
                0x01 or 0x02 => 2000,
                0x03 or 0x04 => 125,
                0x0F => 1968,
                0x10 => 123,
                _ => 1,          // 05 / 06 单点写，只能是 1
            };

            if (quantity > maxQuantity)
            {
                ShowInputError($"功能码 0x{functionCode:X2} 一次最多 {maxQuantity} 个，当前填的是 {quantity}");
                return false;
            }

            return true;
        }

        // ================= 显示 / 日志 / 状态 =================

        /// <summary>
        /// 报文框显示。注意：LastRequestHex / LastResponseHex 在 Master 里已经是
        /// "01 03 00 00 00 04 44 09" 这种带空格的格式了，这里**不能**再按 2 字符切一遍。
        /// 再切一次会把空格也当数据：01 81 01 81 90 → "01  8 1 01  8 1 90"。
        /// </summary>
        private void ShowFrames(string send, string recv, string parseResult)
        {
            SendFrameHex = string.IsNullOrEmpty(send) ? "—" : send;
            RecvFrameHex = string.IsNullOrEmpty(recv) ? "—" : recv;
            ParseResult = parseResult;
        }

        private void RefreshStatus()
        {
            ModbusRtuMaster? master = _master;
            if (master is null)
            {
                StatusLeft = "发送 0 帧   失败 0   成功率 —   平均 —";
                StatusRight = "就绪";
                return;
            }

            int total = master.SuccessCount + master.FailCount;
            string rate = total == 0 ? "—" : (100.0 * master.SuccessCount / total).ToString("0") + "%";
            string avg = master.LastElapsedMs <= 0 ? "—" : master.LastElapsedMs.ToString("0") + " ms";

            StatusLeft = $"发送 {total} 帧   失败 {master.FailCount}   成功率 {rate}   平均 {avg}";
            StatusRight = master.FailCount > 0 && master.LastError.Length > 0 ? master.LastError : "就绪";
        }

        /// <summary>日志往静态总线上发一条。所有日志只有一个入口，避免出现两条格式不同的行</summary>
        private static void Log(string message, LogManage.LogLevel level) =>
            LogManage.Log(message, level);

        private void OnLogMessage(string message, LogManage.LogLevel level) =>
            _uiPost(() => AppendLog(message, level));

        private void AppendLog(string message, LogManage.LogLevel level)
        {
            string tag = level switch
            {
                LogManage.LogLevel.error => "ERR",
                LogManage.LogLevel.warning => "WRN",
                _ => "INF"
            };

            _logLines.Enqueue($"{DateTime.Now:HH:mm:ss.fff} [{tag}] {message}");
            while (_logLines.Count > MaxLogLines) _logLines.Dequeue();

            // TextBox 只能整体换文本，所以这里拼一次。500 行、每秒两三次，开销可以忽略
            LogText = string.Concat(_logLines.Select(line => line + Environment.NewLine));
        }

        private void ClearLog()
        {
            _logLines.Clear();
            LogText = string.Empty;
        }

        /// <summary>
        /// 出错时"日志 + 弹窗"两处都写。分工：
        ///   日志 —— 现场出问题能回溯"他当时填了什么、设备回了什么"；
        ///   弹窗 —— 用户不一定会去看日志，不弹他就只会觉得"点了没反应"。
        /// 用 Warning 图标而不是 Error：这是给人看的提示，不是程序崩了。
        /// </summary>
        private void ShowError(string title, string message, LogManage.LogLevel level)
        {
            Log($"{title}：{message}", level);
            _dialogs.ShowWarning(title, message);
        }

        /// <summary>输入不合法（用户自己填错）：日志记 warning，弹窗标题统一「参数错误」</summary>
        private void ShowInputError(string message) =>
            ShowError("参数错误", message, LogManage.LogLevel.warning);

        // ================= 配置 =================

        /// <summary>把属性收回配置对象（只改内存，不落盘）</summary>
        private void CollectFromUi()
        {
            WriteTo(_config);

            // 从站地址也属于"界面上的参数"，一起收
            if (byte.TryParse(SlaveIdText, out byte slave))
                _config.SlaveId = slave;
        }

        /// <summary>
        /// 存配置。磁盘写不进去（文件被占用、目录只读）不该让界面崩，
        /// 但必须让人知道——所以记日志，不弹窗。
        /// </summary>
        public void SaveConfigQuietly()
        {
            try
            {
                CollectFromUi();
                ConfigStore.Save(_config);
            }
            catch (Exception ex)
            {
                Log("配置保存失败：" + ex.Message, LogManage.LogLevel.warning);
            }
        }

        /// <summary>关窗时调：退订静态日志事件。不退订的话，下次再建 VM 会有两个订阅者，日志重复</summary>
        public void Shutdown() => LogManage.LogMessage -= OnLogMessage;
    }
}
