using MbStudio.core.Interface;
using MbStudio.core.Service;
using System.Collections.ObjectModel;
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
        private readonly DispatcherTimer _pollTimer;

        private IModbusTransport? _transport;
        private ModbusRtuMaster? _master;
        private bool _busy;

        public MainWindow()
        {
            InitializeComponent();

            dgTags.ItemsSource = _tags;
            InitTags();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _pollTimer.Tick += PollTimer_Tick;

            btnOpenClose.Click += BtnOpenClose_Click;
            btnRead.Click += BtnRead_Click;
            btnWrite.Click += BtnWrite_Click;
            btnStartPolling.Click += BtnStartPolling_Click;
            btnStopPolling.Click += BtnStopPolling_Click;
            btnClearLog.Click += (_, _) => txtLog.Clear();

            LogManage.LogMessage += OnLogMessage;
            Closed += (_, _) =>
            {
                _pollTimer.Stop();
                CloseTransport();
                LogManage.LogMessage -= OnLogMessage;
            };

            SetConnectedState(false);
            UpdateStatus();
            AppendLog("就绪：选一个 COM 口，或选「模拟设备(SIM)」后点「打开串口」。", LogManage.LogLevel.Info);
        }

        private void InitTags()
        {
            _tags.Add(new TagRow { Address = 0, Name = "温度", Unit = "℃", Scale = 0.1 });
            _tags.Add(new TagRow { Address = 1, Name = "湿度", Unit = "%RH", Scale = 0.1 });
            _tags.Add(new TagRow { Address = 2, Name = "气压", Unit = "hPa", Scale = 1 });
            _tags.Add(new TagRow { Address = 3, Name = "露点", Unit = "℃", Scale = 0.1 });
        }

        // ================= 连接 =================

        private void BtnOpenClose_Click(object sender, RoutedEventArgs e)
        {
            if (_transport?.IsOpen == true)
            {
                CloseTransport();
                return;
            }

            try
            {
                string portName = GetSelectedText(cmbPort);

                IModbusTransport transport = portName.StartsWith("模拟")
                    ? new SimulatedSlave(1)
                    : new SerialRtuTransport(
                        portName,
                        int.Parse(GetSelectedText(cmbBaudRate)),
                        ToParity(GetSelectedText(cmbParity)),
                        int.Parse(GetSelectedText(cmbDataBits)),
                        ToStopBits(GetSelectedText(cmbStopBits)));

                transport.Open();

                _transport = transport;
                _master = new ModbusRtuMaster(transport, _codec);

                SetConnectedState(true);
                AppendLog($"已打开：{portName}", LogManage.LogLevel.Info);
                UpdateStatus();
            }
            catch (Exception ex)
            {
                AppendLog($"打开失败：{ex.Message}", LogManage.LogLevel.error);
                _transport = null;
                _master = null;
                SetConnectedState(false);
            }
        }

        private void CloseTransport()
        {
            _pollTimer.Stop();
            _transport?.Dispose();
            _transport = null;
            _master = null;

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
            if (master is null)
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
                (string send, string recv, string text) = await Task.Run(() =>
                {
                    string text;

                    switch (functionCode)
                    {
                        case 0x03:
                        case 0x04:
                        {
                            ushort[] regs = functionCode == 0x03
                                ? master.ReadHoldingRegisters(slaveId, address, quantity)
                                : master.ReadInputRegisters(slaveId, address, quantity);

                            text = $"读取成功：{regs.Length} 个寄存器" + Environment.NewLine +
                                   string.Join("  ", regs.Select((v, i) => $"[{address + i}]={v}"));
                            break;
                        }
                        case 0x01:
                        case 0x02:
                        {
                            bool[] coils = functionCode == 0x01
                                ? master.ReadCoils(slaveId, address, quantity)
                                : master.ReadDiscreteInputs(slaveId, address, quantity);

                            text = $"读取成功：{coils.Length} 个线圈" + Environment.NewLine +
                                   string.Join("  ", coils.Select((v, i) => $"[{address + i}]={(v ? 1 : 0)}"));
                            break;
                        }
                        default:
                            throw new InvalidOperationException($"功能码 0x{functionCode:X2} 不是读操作");
                    }

                    return (master.LastRequestHex, master.LastResponseHex, text);
                });

                ShowFrames(send, recv, text);
            }
            catch (Exception ex)
            {
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "读取失败：" + ex.Message);
                AppendLog("读取失败：" + ex.Message, LogManage.LogLevel.error);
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
            if (master is null)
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
                (string send, string recv, string text) = await Task.Run(() =>
                {
                    switch (functionCode)
                    {
                        case 0x06:
                            master.WriteSingleRegister(slaveId, address, value);
                            return (master.LastRequestHex, master.LastResponseHex,
                                    $"写入成功：寄存器 [{address}] = {value}");

                        case 0x05:
                            master.WriteSingleCoil(slaveId, address, value != 0);
                            return (master.LastRequestHex, master.LastResponseHex,
                                    $"写入成功：线圈 [{address}] = {(value != 0 ? "ON(0xFF00)" : "OFF(0x0000)")}");

                        case 0x10:
                        {
                            // 演示用：把「写入值」当起始值，连着写 quantity 个
                            ushort[] values = Enumerable.Range(0, quantity)
                                .Select(i => unchecked((ushort)(value + i)))
                                .ToArray();

                            master.WriteMultipleRegisters(slaveId, address, values);
                            return (master.LastRequestHex, master.LastResponseHex,
                                    $"写入成功：{values.Length} 个寄存器 = {string.Join(", ", values)}");
                        }

                        case 0x0F:
                        {
                            // 演示用：奇数位 ON、偶数位 OFF，位序错了立刻看得出来
                            bool[] coils = Enumerable.Range(0, quantity)
                                .Select(i => i % 2 == 1)
                                .ToArray();

                            master.WriteMultipleCoils(slaveId, address, coils);
                            return (master.LastRequestHex, master.LastResponseHex,
                                    $"写入成功：{coils.Length} 个线圈 = {string.Join(",", coils.Select(c => c ? 1 : 0))}");
                        }

                        default:
                            throw new InvalidOperationException($"功能码 0x{functionCode:X2} 不是写操作");
                    }
                });

                ShowFrames(send, recv, text);
            }
            catch (Exception ex)
            {
                ShowFrames(master.LastRequestHex, master.LastResponseHex, "写入失败：" + ex.Message);
                AppendLog("写入失败：" + ex.Message, LogManage.LogLevel.error);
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
            if (_master is null) return;

            _pollTimer.Start();
            btnStartPolling.IsEnabled = false;
            btnStopPolling.IsEnabled = true;
            AppendLog("开始轮询：从站 1，保持寄存器 0~3，每 500ms 一次", LogManage.LogLevel.Info);
        }

        private void BtnStopPolling_Click(object sender, RoutedEventArgs e)
        {
            _pollTimer.Stop();
            btnStartPolling.IsEnabled = _master is not null;
            btnStopPolling.IsEnabled = false;
            AppendLog("已停止轮询", LogManage.LogLevel.Info);
        }

        private async void PollTimer_Tick(object? sender, EventArgs e)
        {
            ModbusRtuMaster? master = _master;
            if (master is null || _busy) return;

            _busy = true;
            try
            {
                ushort[] regs = await Task.Run(() => master.ReadHoldingRegisters(1, 0, 4));
                DateTime now = DateTime.Now;

                for (int i = 0; i < _tags.Count && i < regs.Length; i++)
                    _tags[i].Update(regs[i], now);

                ShowFrames(master.LastRequestHex, master.LastResponseHex, "轮询正常");
            }
            catch (Exception ex)
            {
                foreach (TagRow tag in _tags) tag.MarkFailure("通讯失败");
                AppendLog("轮询失败：" + ex.Message, LogManage.LogLevel.error);
            }
            finally
            {
                _busy = false;
                UpdateStatus();
            }
        }

        // ================= 显示 =================

        private void ShowFrames(string send, string recv, string parseResult)
        {
            txtSendFrame.Text = string.IsNullOrEmpty(send) ? "—" : SpaceHex(send);
            txtRecvFrame.Text = string.IsNullOrEmpty(recv) ? "—" : SpaceHex(recv);
            txtParseResult.Text = parseResult;
        }

        private static string SpaceHex(string hex) =>
            string.Join(" ", Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));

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

        private bool TryReadInputs(out byte slaveId, out byte functionCode, out ushort address, out ushort quantity)
        {
            slaveId = 0;
            functionCode = 0;
            address = 0;
            quantity = 1;

            if (!byte.TryParse(txtSlaveId.Text, out slaveId))
            {
                AppendLog("从站地址必须是 1~247 的整数", LogManage.LogLevel.warning);
                return false;
            }

            if (!byte.TryParse(GetSelectedTag(cmbFuncCode), out functionCode))
            {
                AppendLog("功能码没选中", LogManage.LogLevel.warning);
                return false;
            }

            if (!ushort.TryParse(txtStartAddress.Text, out address))
            {
                AppendLog("起始地址必须是 0~65535 的整数", LogManage.LogLevel.warning);
                return false;
            }

            if (!ushort.TryParse(txtQuantity.Text, out quantity) || quantity == 0)
            {
                AppendLog("数量必须是大于 0 的整数", LogManage.LogLevel.warning);
                return false;
            }

            return true;
        }

        private static string GetSelectedText(ComboBox combo) =>
            (combo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;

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
