using MbStudio.core.Interface;
using System.IO.Ports;

namespace MbStudio.core.Service
{
    /// <summary>
    /// 【你要手搓的文件 ②】真实串口传输层。
    ///
    /// 定位：只干“把字节发出去 / 把字节收回来”，不认识 Modbus。
    /// 它不知道什么叫功能码、什么叫 CRC —— 一旦这里出现 Modbus 的概念，分层就破了。
    ///
    /// 面试会问的三个点：
    ///   1. ReadTimeout 设多少、为什么？
    ///   2. 发请求前为什么要 DiscardInBuffer？
    ///   3. 为什么这里不需要“分帧状态机”？（答：一问一答，长度可算，见 Master.ReadResponse）
    ///
    /// 验收：接真实设备或 USB 转 485，打开 COM 口，读一台从站的 4 个保持寄存器能出数。
    /// 没有硬件就先用 SimulatedSlave，只需保证构造和生命周期不错。
    ///
    /// 参考实现在 _参考/SerialRtuTransport_参考实现.txt，先自己写。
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
            // 构造函数已经给你了，但每一项都得知道为什么这么配：
            //   ReadTimeout = 500ms —— 一问一答的容忍上限。太小（如 50ms）低速总线会假超时；
            //                          太大（如 3000ms）设备掉线时界面会卡住不动。
            //   Handshake.None      —— 485 转换器一般不做流控，开了反而收不到数据。
            //   DtrEnable/RtsEnable —— 某些 USB 转 485 靠 RTS 供电，若你的转换器不发数据，
            //                          把 RtsEnable 试成 true。这是现场最常见的“玄学”问题。
            _port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
            {
                ReadTimeout = readTimeoutMs,
                WriteTimeout = readTimeoutMs,
                Handshake = Handshake.None,
                DtrEnable = false,
                RtsEnable = false
            };
        }

        public string PortName
        {
            get { return _port.PortName; }
        }

        public bool IsOpen
        {
            get { return _port.IsOpen; }
        }

        public void Open()
        {
            // TODO 你写：没打开才打开。注意：端口被占用时 Open() 会抛 UnauthorizedAccessException，
            //            让异常直接冒到 UI，由界面提示“串口被占用”，不要在这里吞掉。
            if (_port.IsOpen) return;
            _port.Open();
        }

        public void Close()
        {
            // TODO 你写：打开着才关闭
            if (_port.IsOpen) _port.Close();
        }

        public void Write(ReadOnlySpan<byte> bytes)
        {
            // TODO 你写，顺序很重要：
            //   ① 没打开就抛 InvalidOperationException（带端口名，方便查）
            //   ② DiscardInBuffer()  ← 必须在 Write 之前，不能放在 Read 之前
            //        清的是“上一轮的残留”：迟到应答、半帧。不清，它会和这次的应答粘在一起，
            //        现象是“CRC 永远错”或“值偶尔跳成上一轮的”，而且没有任何报错。
            //        放在 Write 之后清就错了 —— 会把刚回来的正常应答一起清掉。
            //   ③ SerialPort.Write 只收 byte[]，所以要 bytes.ToArray() 转一次
            //
            //   面试可讲：串口的“粘包”本质是迟到帧残留，不是 TCP 那种合并写入。
            if(_port.IsOpen == false)
                throw new InvalidOperationException($"串口 {_port.PortName} 未打开");
            _port.DiscardInBuffer();
            _port.Write(bytes.ToArray(), 0, bytes.Length);
        }

        public int Read(Span<byte> datas)
        {
            // TODO 你写：
            //   SerialPort.Read 至少要拿到 1 个字节才返回，拿不到就抛 TimeoutException ——
            //   这个语义正好就是我们要的“一问一答超时”，不用自己计时。
            //   步骤：读进 _readBuffer → 拷到 datas → 返回实际字节数 n。
            //   注意 min(datas.Length, _readBuffer.Length)：调用方可能要的比缓冲还多。
            if(_port.IsOpen == false)
                throw new InvalidOperationException($"串口 {_port.PortName} 未打开");

            int n = _port.Read(_readBuffer, 0, Math.Min(datas.Length, _readBuffer.Length));
            _readBuffer.AsSpan(0, n).CopyTo(datas);
            return n;
        }

        public void Dispose()
        {
            // TODO 你写：打开就先 Close，再 _port.Dispose()。
            // 坑：不 Dispose 的话，进程退出前这个 COM 口一直被占，下次打开报“拒绝访问”。
            if(_port.IsOpen)
            {
                _port.Close(); 
            }
            _port.Dispose();
        }
    }
}
