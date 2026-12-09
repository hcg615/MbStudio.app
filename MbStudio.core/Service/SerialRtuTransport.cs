using MbStudio.core.Interface;
using System.IO.Ports;

namespace MbStudio.core.Service
{
    /// <summary>
    /// 真实串口传输层。只负责"把字节发出去 / 把字节收回来"，不认识 Modbus。
    /// 这里一旦出现功能码或 CRC 的概念，就说明分层破了。
    ///
    /// 三处设计取舍：
    ///   ReadTimeout —— 一问一答的容忍上限。太小低速总线会假超时，太大设备掉线时界面会僵住。
    ///   DiscardInBuffer —— 发请求前清一次，清的是上一轮的迟到应答和半帧，理由见 Write。
    ///   不做分帧状态机 —— 一问一答、帧长可算，收帧逻辑在 ModbusRtuMaster.ReadResponse。
    /// </summary>
    public sealed class SerialRtuTransport : IModbusTransport
    {
        private readonly SerialPort _port;
        private readonly byte[] _readBuffer = new byte[512];   // 中转缓冲，Read 一次最多搬这么多

        public SerialRtuTransport(
            string portName,
            int baudRate = 9600,
            Parity parity = Parity.None,
            int dataBits = 8,
            StopBits stopBits = StopBits.Two,
            int readTimeoutMs = 500)
        {
            // 每一项都得知道为什么这么配：
            //   ReadTimeout = 500ms —— 一问一答的容忍上限。太小（如 50ms）低速总线会假超时；
            //                          太大（如 3000ms）设备掉线时界面会僵住。
            //   Handshake.None      —— 485 转换器一般不做流控，开了反而收不到数据。
            //   DtrEnable/RtsEnable —— 某些 USB 转 485 靠 RTS 供电，若转换器不发数据，
            //                          把 RtsEnable 试成 true。这是现场最常见的一类问题。
            _port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
            {
                ReadTimeout = readTimeoutMs,
                WriteTimeout = readTimeoutMs,
                Handshake = Handshake.None,
                DtrEnable = false,
                RtsEnable = false
            };
        }

        public string PortName => _port.PortName;

        public bool IsOpen => _port.IsOpen;

        public void Open()
        {
            // 端口被占用时 Open() 抛 UnauthorizedAccessException，直接冒到 UI 由界面提示，
            // 这里不吞 —— 吞掉的话界面上只会看到一个没有任何原因的"打开失败"。
            if (_port.IsOpen) return;
            _port.Open();
        }

        public void Close()
        {
            if (_port.IsOpen) _port.Close();
        }

        public void Write(ReadOnlySpan<byte> bytes)
        {
            // 三步，顺序不能换：
            //   ① 没打开就抛，带端口名，方便看日志时定位是哪个口
            //   ② DiscardInBuffer() 必须在 Write 之前
            //        清的是上一轮的残留：迟到应答、半帧。不清的话它会和这次的应答连在一起，
            //        现象是"CRC 永远错"或"值偶尔跳成上一轮的"，而且不报任何错。
            //        放在 Write 之后清就错了 —— 会把刚回来的正常应答一起清掉。
            //   ③ SerialPort.Write 只收 byte[]，所以要 ToArray() 转一次
            if (_port.IsOpen == false)
                throw new InvalidOperationException($"串口 {_port.PortName} 未打开");

            _port.DiscardInBuffer();
            _port.Write(bytes.ToArray(), 0, bytes.Length);
        }

        public int Read(Span<byte> datas)
        {
            // SerialPort.Read 拿到至少 1 个字节才返回，拿不到就抛 TimeoutException ——
            // 这个语义正好就是"一问一答超时"，不用自己计时。
            //
            // 为什么不用 BaseStream.Read(Span<byte>)：那个重载存在，但 ReadTimeout 对它不生效，
            // 超时保护会直接失效。所以老老实实读进 byte[] 再拷出来。
            //
            // Math.Min 是因为调用方要的可能比中转缓冲还多。
            if (_port.IsOpen == false)
                throw new InvalidOperationException($"串口 {_port.PortName} 未打开");

            int n = _port.Read(_readBuffer, 0, Math.Min(datas.Length, _readBuffer.Length));
            _readBuffer.AsSpan(0, n).CopyTo(datas);
            return n;
        }

        public void Dispose()
        {
            // 不 Dispose 的话进程退出前 COM 口一直被占，下次打开报"拒绝访问"。
            //
            // 为什么要包 try：USB 转 485 拔掉之后 IsOpen 还是 true，但 Close() 会抛
            // （句柄已失效）。不接住的话 _port.Dispose() 永远执行不到，句柄一直泄漏到进程结束。
            // Dispose 的约定是"不向外抛异常"，所以这里用 finally 保证释放，异常本身不往上送。
            try
            {
                if (_port.IsOpen) _port.Close();
            }
            catch (Exception)
            {
                // 设备已经不在了，关不关都无所谓，重点是下面的 Dispose 一定要执行
            }
            finally
            {
                _port.Dispose();
            }
        }
    }
}
