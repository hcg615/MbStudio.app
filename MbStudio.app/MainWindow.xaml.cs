using MbStudio.core.Config;
using MbStudio.core.Interface;
using MbStudio.core.Service;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MbStudio.app
{
    /// <summary>
    /// 外壳：把界面上的按钮，接到 core 里的 codec / transport / master 上。
    /// 这里不写协议逻辑——组帧、校验、拆数据全部在 core 里完成，
    /// 这一层只做三件事：取输入、调接口、把结果显示出来。
    /// </summary>
    public partial class MainWindow : Window
    {
        private const int MaxLogLines = 500;

        private readonly ModbusRtuCodec _codec = new();
        private readonly ObservableCollection<TagRow> _tags = new();

        /// <summary>config.json 读出来的配置：串口参数 + 从站地址 + 点表</summary>
        private AppConfig _config = new();
        private PollingService? _poller;

        private IModbusTransport? _transport;
        private ModbusRtuMaster? _master;
        private bool _busy;

        public MainWindow()
        {
            InitializeComponent();

            // 先订阅日志，再读配置：配置读坏、点表跨度超限这类告警要能在界面上看见。
            // 反过来的话，Load 里发的日志会在没人监听时直接丢掉，界面毫无痕迹。
            LogManage.LogMessage += OnLogMessage;

            // 读配置：InitTags 和串口参数回填都靠它
            _config = ConfigStore.Load();

            dgTags.ItemsSource = _tags;
            InitTags();
            RefreshPortList();
            ApplyConfigToUi();

            btnOpenClose.Click += BtnOpenClose_Click;
            btnRead.Click += BtnRead_Click;
            btnWrite.Click += BtnWrite_Click;
            btnStartPolling.Click += BtnStartPolling_Click;
            btnStopPolling.Click += BtnStopPolling_Click;
            btnClearLog.Click += (_, _) => txtLog.Clear();

            Closed += (_, _) =>
            {
                SaveConfigQuietly();            // 关窗时把当前参数落到 config.json
                LogManage.LogMessage -= OnLogMessage;

                // 窗口已经在销毁，这里没有"回到 UI 线程再更新界面"的必要，
                // 也不该为了等干净而拖住退出。只发取消信号 + 兜底关端口；
                // 进程结束时内核会回收串口句柄。
                _ = StopAndCloseTransportAsync();
            };

            SetConnectedState(false);
            UpdateStatus();

            // XAML 里 SelectedIndex="0" 触发的那次 SelectionChanged 太早（控件还没建全），
            // 这里按当前选中项再对齐一次，以后改初始项也不会错
            ApplyQuantityLock(GetSelectedTag(cmbFuncCode));

            AppendLog("就绪：选一个串口后点「打开串口」。插拔 USB 转 485 后重新点开下拉框即可刷新列表。", LogManage.LogLevel.Info);
        }

        /// <summary>
        /// 点表来自 config.json：换设备只改配置，不用改代码。
        /// 这是"练习项目"和"工具"的分界线——用户不该为了换个点位去重新编译。
        /// </summary>
        private void InitTags()
        {
            _tags.Clear();

            foreach (TagConfig tag in _config.Tags)
                _tags.Add(TagRow.FromConfig(tag));

            // 一次最多读 125 个寄存器（协议上限）。跨度超了的话，后面那些点位永远显示 "—"，
            // 在启动时提醒一次，比让人盯着表格猜要好。
            if (_tags.Count >= 2)
            {
                int span = _tags.Max(t => t.Address) - _tags.Min(t => t.Address) + 1;
                if (span > 125)
                    LogManage.Log($"点表地址跨度 {span} 超过 125，超出的点位不会采集", LogManage.LogLevel.warning);
            }
        }

        // ================= 配置 =================

        /// <summary>
        /// 把配置里的串口参数回填到界面。
        /// 端口是动态枚举的，配置里的口可能已经拔掉了——那就保持当前选中，不强行设成空。
        /// </summary>
        private void ApplyConfigToUi()
        {
            SerialConfig serial = _config.Serial;

            if (!string.IsNullOrEmpty(serial.Port) && cmbPort.Items.Contains(serial.Port))
                cmbPort.SelectedItem = serial.Port;

            SelectByText(cmbBaudRate, serial.BaudRate.ToString());
            SelectByText(cmbDataBits, serial.DataBits.ToString());
            SelectByText(cmbStopBits, StopBitsToText(serial.StopBits));
            SelectByText(cmbParity, ParityToText(serial.Parity));

            txtSlaveId.Text = _config.SlaveId.ToString();
        }

        /// <summary>把界面上的参数收回配置对象（只改内存，不落盘）</summary>
        private void CollectFromUi()
        {
            _config.Serial = new SerialConfig
            {
                Port = GetSelectedText(cmbPort),
                BaudRate = int.TryParse(GetSelectedText(cmbBaudRate), out int baud) ? baud : 9600,
                DataBits = int.TryParse(GetSelectedText(cmbDataBits), out int bits) ? bits : 8,
                Parity = GetSelectedText(cmbParity) switch
                {
                    "奇" => "Odd",
                    "偶" => "Even",
                    _ => "None",
                },
                StopBits = GetSelectedText(cmbStopBits) switch
                {
                    "1.5" => "OnePointFive",
                    "2" => "Two",
                    _ => "One",
                },
            };

            if (byte.TryParse(txtSlaveId.Text, out byte slave))
                _config.SlaveId = slave;
        }

        /// <summary>
        /// 存配置。磁盘写不进去（文件被占用、目录只读）不该让界面崩，
        /// 但必须让人知道——所以记日志，不弹窗。
        /// </summary>
        private void SaveConfigQuietly()
        {
            try
            {
                CollectFromUi();
                ConfigStore.Save(_config);
            }
            catch (Exception ex)
            {
                AppendLog("配置保存失败：" + ex.Message, LogManage.LogLevel.warning);
            }
        }

        /// <summary>按显示文本选中某一项；找不到就保持原样，不抛异常</summary>
        private static void SelectByText(ComboBox combo, string text)
        {
            foreach (object item in combo.Items)
            {
                string? content = item is ComboBoxItem ci ? ci.Content?.ToString() : item.ToString();
                if (content == text)
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
        }

        // 配置文件里存标准枚举名，界面显示中文/符号，两套名字的转换只在这两个方法里
        private static string ParityToText(string parity) => parity switch
        {
            "Odd" => "奇",
            "Even" => "偶",
            _ => "无",
        };

        private static string StopBitsToText(string stopBits) => stopBits switch
        {
            "OnePointFive" => "1.5",
            "Two" => "2",
            _ => "1",
        };

        // ================= 连接 =================

        private async void BtnOpenClose_Click(object sender, RoutedEventArgs e)
        {
            if (_transport?.IsOpen == true)
            {
                // 停止是异步的，await 期间用户还能再点。禁用按钮挡住重入，
                // 否则会走进"关一半又被打开"的中间态。
                btnOpenClose.IsEnabled = false;
                try
                {
                    await CloseTransportAsync();
                }
                finally
                {
                    btnOpenClose.IsEnabled = true;
                }
                return;
            }

            string portName = GetSelectedText(cmbPort);
            if (string.IsNullOrEmpty(portName))
            {
                AppendLog("未发现可用串口：检查 USB 转 485 是否插好、驱动是否已安装。", LogManage.LogLevel.warning);
                return;
            }

            try
            {
                IModbusTransport transport = new SerialRtuTransport(
                    portName,
                    int.Parse(GetSelectedText(cmbBaudRate)),
                    ToParity(GetSelectedText(cmbParity)),
                    int.Parse(GetSelectedText(cmbDataBits)),
                    ToStopBits(GetSelectedText(cmbStopBits)));

                transport.Open();

                _transport = transport;
                _master = new ModbusRtuMaster(transport, _codec);

                // 调度层持有 master：所有读写都从它出去，界面这层不再碰锁和 Task
                _poller = new PollingService(_master);

                SetConnectedState(true);
                AppendLog($"已打开：{portName}", LogManage.LogLevel.Info);
                UpdateStatus();

                // 这一组参数被证明能用（端口真的打开了），存下来，下次启动不用再选
                SaveConfigQuietly();
            }
            catch (Exception ex)
            {
                AppendLog($"打开失败：{DescribeOpenError(ex, portName)}", LogManage.LogLevel.error);
                _transport = null;
                _master = null;
                SetConnectedState(false);
            }
        }

        /// <summary>把串口异常翻译成用户能看懂的一句话，原始 ex 留给调试</summary>
        private static string DescribeOpenError(Exception ex, string portName) => ex switch
        {
            UnauthorizedAccessException => $"{portName} 被其他程序占用（或系统拒绝访问），请关闭占用它的软件后重试",
            IOException => $"{portName} 不存在或设备已拔出，检查 USB 转 485 和驱动",
            ArgumentException => $"端口 {portName} 参数组合不合法（检查波特率 / 数据位 / 停止位）",
            _ => ex.Message
        };

        /// <summary>重新枚举本机串口。DropDownOpened 时调用，所以插拔后点开就生效</summary>
        private void RefreshPortList()
        {
            string current = GetSelectedText(cmbPort);

            cmbPort.Items.Clear();
            foreach (string name in SerialPort.GetPortNames().OrderBy(PortNumber))
                cmbPort.Items.Add(name);

            int index = cmbPort.Items.IndexOf(current);
            if (index >= 0)
            {
                cmbPort.SelectedIndex = index;
            }
            else if (cmbPort.Items.Count > 0)
            {
                cmbPort.SelectedIndex = 0;
            }
        }

        private void CmbPort_DropDownOpened(object? sender, EventArgs e) => RefreshPortList();

        /// <summary>按数值排序，否则 COM10 会排在 COM2 前面</summary>
        private static int PortNumber(string name) =>
            name.Length > 3 && int.TryParse(name.AsSpan(3), out int number) ? number : int.MaxValue;

        /// <summary>
        /// 停轮询 + 关端口。**先摘字段、再 await**：
        /// await 期间 UI 线程照常跑，用户可能又点"打开串口"，
        /// 那时它看到的是 null，不会和这里正在收尾的旧对象打架。
        /// </summary>
        private async Task StopAndCloseTransportAsync()
        {
            PollingService? poller = _poller;
            IModbusTransport? transport = _transport;

            _poller = null;
            _master = null;
            _transport = null;

            if (poller is not null)
            {
                await poller.StopAsync();   // 顺序不能反：先停调度，再关端口
            }

            // 到这里后台循环已经退出，没有任何线程在碰串口了，可以安全释放
            transport?.Dispose();
        }

        private async Task CloseTransportAsync()
        {
            await StopAndCloseTransportAsync();

            SetConnectedState(false);
            UpdateStatus();
        }

        private void SetConnectedState(bool connected)
        {
            btnOpenClose.Content = connected ? "关闭串口" : "打开串口";
            txtConnState.Text = connected ? "已连接" : "未连接";

            Brush brush = new SolidColorBrush(connected
                ? Color.FromRgb(0x1B, 0x8A, 0x4B)
                : Color.FromRgb(0xA3, 0x2D, 0x2D));

            ellStatus.Fill = brush;
            txtConnState.Foreground = brush;

            btnRead.IsEnabled = connected;
            btnWrite.IsEnabled = connected;
            btnStartPolling.IsEnabled = connected;
            btnStopPolling.IsEnabled = false;

            if (!connected)
            {
                foreach (TagRow tag in _tags) tag.MarkFailure("未连接");
            }
        }

        // ================= 手动读 / 写 =================

        private async void BtnRead_Click(object sender, RoutedEventArgs e)
        {
            ModbusRtuMaster? master = _master;
            PollingService? poller = _poller;
            if (master is null || poller is null)
            {
                AppendLog("请先打开串口", LogManage.LogLevel.warning);
                return;
            }

            if (_busy)
            {
                AppendLog("上一次操作还没结束", LogManage.LogLevel.warning);
                return;
            }

            if (!TryReadInputs(out byte slaveId, out byte functionCode, out ushort address, out ushort quantity))
                return;

            _busy = true;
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

                        text = $"读取成功：{regs.Length} 个寄存器" + Environment.NewLine +
                               string.Join("  ", regs.Select((v, i) => $"[{address + i}]={v}"));
                        break;
                    }
                    case 0x01:
                    case 0x02:
                    {
                        bool[] coils = functionCode == 0x01
                            ? await poller.ReadCoilsAsync(slaveId, address, quantity)
                            : await poller.ReadDiscreteInputsAsync(slaveId, address, quantity);

                        text = $"读取成功：{coils.Length} 个线圈" + Environment.NewLine +
                               string.Join("  ", coils.Select((v, i) => $"[{address + i}]={(v ? 1 : 0)}"));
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
                ShowDialogError(ex.Message, "从站拒绝请求", LogManage.LogLevel.error);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // 参数错 / 用法错：重试一万次答案也一样，不是通讯故障。
                // 这类必须弹窗 —— 只有用户自己能改，藏在日志里他只会觉得"点了没反应"。
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "参数错误：" + ex.Message);
                ShowInputError(ex.Message, "参数错误");
            }
            catch (Exception ex)
            {
                // 其余是通讯故障（超时 / CRC 错 / 端口掉了）。
                // 手动操作一次一个，弹窗不会刷屏；采集循环里绝不弹 —— 那是 500ms 一次。
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "读取失败：" + ex.Message);
                ShowDialogError(ex.Message, "通讯失败", LogManage.LogLevel.error);
            }
            finally
            {
                _busy = false;
                UpdateStatus();
            }
        }

        private async void BtnWrite_Click(object sender, RoutedEventArgs e)
        {
            ModbusRtuMaster? master = _master;
            PollingService? poller = _poller;
            if (master is null || poller is null)
            {
                AppendLog("请先打开串口", LogManage.LogLevel.warning);
                return;
            }

            if (_busy)
            {
                AppendLog("上一次操作还没结束", LogManage.LogLevel.warning);
                return;
            }

            if (!TryReadInputs(out byte slaveId, out byte functionCode, out ushort address, out ushort quantity))
                return;

            if (!ushort.TryParse(txtWriteValue.Text, out ushort value))
            {
                AppendLog("写入值必须是 0~65535 的整数", LogManage.LogLevel.warning);
                return;
            }

            _busy = true;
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
                        // 演示用：把「写入值」当起始值，连着写 quantity 个
                        ushort[] values = Enumerable.Range(0, quantity)
                            .Select(i => unchecked((ushort)(value + i)))
                            .ToArray();

                        await poller.WriteMultipleRegistersAsync(slaveId, address, values);
                        text = $"写入成功：{values.Length} 个寄存器 = {string.Join(", ", values)}";
                        break;
                    }

                    case 0x0F:
                    {
                        // 演示用：奇数位 ON、偶数位 OFF，位序错了立刻看得出来
                        bool[] coils = Enumerable.Range(0, quantity)
                            .Select(i => i % 2 == 1)
                            .ToArray();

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
                // 同 BtnRead_Click：从站拒绝是最有信息量的失败，必须弹出来
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "从站拒绝：" + ex.Message);
                ShowDialogError(ex.Message, "从站拒绝请求", LogManage.LogLevel.error);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                // 同 BtnRead_Click：参数错走弹窗，不混进通讯失败
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "参数错误：" + ex.Message);
                ShowInputError(ex.Message, "参数错误");
            }
            catch (Exception ex)
            {
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "写入失败：" + ex.Message);
                ShowDialogError(ex.Message, "通讯失败", LogManage.LogLevel.error);
            }
            finally
            {
                _busy = false;
                UpdateStatus();
            }
        }

        // ================= 轮询 =================

        private void BtnStartPolling_Click(object sender, RoutedEventArgs e)
        {
            PollingService? poller = _poller;
            if (poller is null) return;

            poller.Start(PollOnce, 500);

            btnStartPolling.IsEnabled = false;
            btnStopPolling.IsEnabled = true;
            AppendLog("开始采集：从站 1，保持寄存器 0~3，每 500ms 一次", LogManage.LogLevel.Info);
        }

        private async void BtnStopPolling_Click(object sender, RoutedEventArgs e)
        {
            PollingService? poller = _poller;
            if (poller is null) return;

            // 停止期间两个按钮都禁用：正在收尾的那一轮可能还要几百毫秒，
            // 这中间再点"开始"会让人以为停了又没停。
            btnStartPolling.IsEnabled = false;
            btnStopPolling.IsEnabled = false;
            AppendLog("正在停止采集…", LogManage.LogLevel.Info);

            try
            {
                await poller.StopAsync();
            }
            catch (Exception ex)
            {
                AppendLog("停止采集出错：" + ex.Message, LogManage.LogLevel.error);
            }

            // await 回来后 UI 线程还在（窗口没关的话），这里改控件是安全的
            btnStartPolling.IsEnabled = _master is not null;
            btnStopPolling.IsEnabled = false;
            AppendLog("已停止采集", LogManage.LogLevel.Info);
        }

        /// <summary>
        /// 一轮采样。由 PollingService 的循环调用，**已经在锁里、已经在后台线程上**，
        /// 所以这里直接调 master 的同步方法，不要 await、不要 Task.Run。
        /// 两条铁律：
        ///   ① 不能直接碰控件，必须 Dispatcher.BeginInvoke 回 UI 线程
        ///      （ObservableCollection 跨线程改会抛 NotSupportedException）
        ///   ② 异常必须自己接住 —— Task 里没人接的异常会静默消失，界面毫无反应
        /// </summary>
        private void PollOnce(IModbusMaster master)
        {
            try
            {
                if (_tags.Count == 0) return;

                // 按点表算读取范围：从最小地址连续读到最大地址。
                // 中间有空洞时会多读几个（无害），比"每个点位各发一帧"快一个数量级。
                // _tags 运行期只读（没有编辑点表的功能），后台线程遍历它是安全的。
                ushort start = _tags.Min(t => t.Address);
                ushort end = _tags.Max(t => t.Address);

                // 03 一次最多 125 个寄存器，超了从站回异常码 03
                int quantity = Math.Min(end - start + 1, 125);

                ushort[] regs = master.ReadHoldingRegisters(_config.SlaveId, start, (ushort)quantity);
                string requestHex = master.LastRequestHex;
                string responseHex = master.LastResponseHex;

                Dispatcher.BeginInvoke(() =>
                {
                    DateTime now = DateTime.Now;

                    // 按地址换算下标：配置里的地址不要求从 0 开始、也不要求连续
                    foreach (TagRow tag in _tags)
                    {
                        int index = tag.Address - start;
                        if (index >= 0 && index < regs.Length)
                            tag.Update(regs[index], now);
                    }

                    ShowFrames(requestHex, responseHex, $"采集正常：读到 {regs.Length} 个寄存器");
                    UpdateStatus();
                });
            }
            catch (Exception ex)
            {
                string message = ex.Message;

                Dispatcher.BeginInvoke(() =>
                {
                    foreach (TagRow tag in _tags) tag.MarkFailure("通讯失败");
                    AppendLog("采集失败：" + message, LogManage.LogLevel.error);
                    UpdateStatus();
                });
            }
        }

        // ================= 显示 =================

        /// <summary>
        /// 报文框显示。注意：LastRequestHex / LastResponseHex 在 Master 里已经是
        /// "01 03 00 00 00 04 44 09" 这种带空格的格式了，这里**不能**再按 2 字符切一遍。
        /// 再切一次会把空格也当数据：01 81 01 81 90 → "01  8 1 01  8 1 90"。
        /// </summary>
        private void ShowFrames(string send, string recv, string parseResult)
        {
            txtSendFrame.Text = string.IsNullOrEmpty(send) ? "—" : send;
            txtRecvFrame.Text = string.IsNullOrEmpty(recv) ? "—" : recv;
            txtParseResult.Text = parseResult;
        }

        private void UpdateStatus()
        {
            ModbusRtuMaster? master = _master;
            if (master is null)
            {
                txtStatusLeft.Text = "发送 0 帧   失败 0   成功率 —   平均 —";
                txtStatusRight.Text = "就绪";
                return;
            }

            int total = master.SuccessCount + master.FailCount;
            string rate = total == 0 ? "—" : (100.0 * master.SuccessCount / total).ToString("0") + "%";
            string avg = master.LastElapsedMs <= 0 ? "—" : master.LastElapsedMs.ToString("0") + " ms";

            txtStatusLeft.Text = $"发送 {total} 帧   失败 {master.FailCount}   成功率 {rate}   平均 {avg}";
            txtStatusRight.Text = master.FailCount > 0 && master.LastError.Length > 0 ? master.LastError : "就绪";
        }

        // ================= 日志 =================

        private void OnLogMessage(string message, LogManage.LogLevel level) =>
            Dispatcher.BeginInvoke(() => AppendLog(message, level));

        private void AppendLog(string message, LogManage.LogLevel level)
        {
            string tag = level switch
            {
                LogManage.LogLevel.error => "ERR",
                LogManage.LogLevel.warning => "WRN",
                _ => "INF"
            };

            txtLog.AppendText($"{DateTime.Now:HH:mm:ss.fff} [{tag}] {message}{Environment.NewLine}");

            if (txtLog.LineCount > MaxLogLines)
            {
                int cut = txtLog.GetCharacterIndexFromLineIndex(txtLog.LineCount - MaxLogLines);
                if (cut > 0) txtLog.Text = txtLog.Text.Substring(cut);
            }

            txtLog.ScrollToEnd();
        }

        // ================= 输入解析 =================

        /// <summary>进 05 之前用户填的数量，切走时原样还回去</summary>
        private string _quantityBackup = "2";

        /// <summary>
        /// 功能码切换。05 / 06 是"写单个"，数量只有 1 这一种可能，
        /// 留着可编辑会让人以为能写多个（实际发出去的仍是单点帧）。
        /// 注意：XAML 里 SelectedIndex="0" 会在 InitializeComponent 期间就触发一次，
        /// 那时 txtQuantity 还没创建出来，所以必须先判空。
        /// </summary>
        private void CmbFuncCode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (txtQuantity is null) return;      // InitializeComponent 期间的早期触发

            ApplyQuantityLock(GetSelectedTag(cmbFuncCode));
        }

        /// <summary>
        /// 单点写（05 线圈 / 06 寄存器）锁数量。
        /// 传功能码而不是 bool：锁不锁和提示文案都由同一处判断，
        /// 以后要加 07 读异常状态之类的特例，只改这里。
        /// </summary>
        private void ApplyQuantityLock(string functionCode)
        {
            bool locked = functionCode is "5" or "6";

            if (locked)
            {
                if (!txtQuantity.IsReadOnly) _quantityBackup = txtQuantity.Text;
                txtQuantity.Text = "1";
            }
            else if (txtQuantity.IsReadOnly)
            {
                txtQuantity.Text = _quantityBackup;
            }

            txtQuantity.IsReadOnly = locked;
            txtQuantity.Background = locked
                ? new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2))
                : Brushes.White;
            txtQuantity.ToolTip = locked
                ? $"{(functionCode == "5" ? "05 写单个线圈" : "06 写单个寄存器")}：数量固定为 1"
                : null;
        }

        /// <summary>
        /// 出错时"日志 + 弹窗"两处都写。分工：
        ///   日志 —— 现场出问题能回溯"他当时填了什么、设备回了什么"；
        ///   弹窗 —— 用户不一定会去看日志，不弹他就只会觉得"点了没反应"。
        /// 用 Warning 图标而不是 Error：这是给人看的提示，不是程序崩了。
        /// </summary>
        private void ShowDialogError(string message, string title, LogManage.LogLevel level)
        {
            AppendLog($"{title}：{message}", level);
            MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>输入不合法（用户填错）：日志记 warning，弹窗标题统一「参数错误」</summary>
        private void ShowInputError(string message, string title) =>
            ShowDialogError(message, title, LogManage.LogLevel.warning);

        private bool TryReadInputs(out byte slaveId, out byte functionCode, out ushort address, out ushort quantity)
        {
            slaveId = 0;
            functionCode = 0;
            address = 0;
            quantity = 1;

            if (!byte.TryParse(txtSlaveId.Text, out slaveId))
            {
                ShowInputError("从站地址必须是 1~247 的整数", "参数错误");
                return false;
            }

            if (!byte.TryParse(GetSelectedTag(cmbFuncCode), out functionCode))
            {
                ShowInputError("功能码没选中", "参数错误");
                return false;
            }

            if (!ushort.TryParse(txtStartAddress.Text, out address))
            {
                ShowInputError("起始地址必须是 0~65535 的整数", "参数错误");
                return false;
            }

            if (!ushort.TryParse(txtQuantity.Text, out quantity) || quantity == 0)
            {
                ShowInputError("数量必须是大于 0 的整数", "参数错误");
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
                ShowInputError($"功能码 0x{functionCode:X2} 一次最多 {maxQuantity} 个，当前填的是 {quantity}", "参数错误");
                return false;
            }

            return true;
        }

        private static string GetSelectedText(ComboBox combo) =>
            combo.SelectedItem is ComboBoxItem item
                ? item.Content?.ToString() ?? string.Empty
                : combo.SelectedItem?.ToString() ?? string.Empty;

        private static string GetSelectedTag(ComboBox combo) =>
            (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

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
    }
}
