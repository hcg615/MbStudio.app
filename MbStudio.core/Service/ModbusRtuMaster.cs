using MbStudio.core.Interface;
using System.Diagnostics;
using System.IO;

namespace MbStudio.core.Service
{
    /// <summary>
    /// RTU 主站。一次业务请求 = 组帧 + 写出去 + 收一帧 + 校验 + 重试。
    ///
    /// 三个关键设计都在这个文件里：
    ///   1. 一把 lock 包住整个重试循环 —— RS485 是半双工，界面手动读和后台轮询会并发调用，
    ///      不加锁两帧会叠在总线上，从站收到的就是一堆乱字节。
    ///   2. 收帧先读 2 字节再算长度 —— 异常应答只有 5 字节，按正常长度等必然超时，
    ///      界面上还看不出是从站拒绝了请求。
    ///   3. 重试只针对可恢复的错误 —— 从站回了异常码说明它活着且明确拒绝，重试没意义；
    ///      超时、CRC 错、IO 错才值得重试。
    /// </summary>
    public sealed class ModbusRtuMaster : IModbusMaster
    {
        private const int RetryIntervalMs = 30;    // 重试前等多久（别为 0，给从站一点恢复时间）

        private readonly IModbusTransport _transport;
        private readonly IModbusFrameCodec _codec;
        private readonly object _sync = new object();   // 注意：不能用 lock(this)，外部能拿到 this
        private readonly int _retries;

        // 接收缓冲：Read 回来的字节先进这里，业务层按"这一帧要多少"来取。
        // 半包（一次没读够）和多读（这次多了几个字节）都由它兜住。
        private readonly RtuReceiveBuffer _rx = new RtuReceiveBuffer();

        // 一次 Read 的落点。必须和 _rx 分开：Read 往这里写，Append 再拷进 _rx，
        // 共用一个数组会自己覆盖自己。
        private readonly byte[] _scratch = new byte[256];

        public ModbusRtuMaster(IModbusTransport transport, IModbusFrameCodec codec, int retries = 1)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _codec = codec ?? throw new ArgumentNullException(nameof(codec));
            _retries = Math.Max(0, retries);
        }

        // ---- 统计与诊断：MainWindow 的状态栏和报文框读的就是这几个属性 ----
        // 在每次请求结束时更新，否则界面永远是 0。
        public int SuccessCount { get; private set; }
        public int FailCount { get; private set; }
        public double LastElapsedMs { get; private set; }
        public string LastRequestHex { get; private set; } = string.Empty;
        public string LastResponseHex { get; private set; } = string.Empty;
        public string LastError { get; private set; } = string.Empty;

        // ================= 读 =================
        // 这 4 个方法都只有一两行：定功能码 → 交给一个共用的 ReadRegisters。
        // 不要在这里写收发逻辑，四个方法各写一遍收发，等于把“重试/超时”抄四份。
        
        public ushort[] ReadHoldingRegisters(byte slaveId, ushort startAddress, ushort quantity)
            => ReadRegisters(slaveId, 0x03, startAddress, quantity);

        public ushort[] ReadInputRegisters(byte slaveId, ushort startAddress, ushort quantity)
            => ReadRegisters(slaveId, 0x04, startAddress, quantity);

        public bool[] ReadCoils(byte slaveId, ushort startAddress, ushort quantity)
            => ReadCoilsOrDiscreteInputs(slaveId, 0x01, startAddress, quantity);

        public bool[] ReadDiscreteInputs(byte slaveId, ushort startAddress, ushort quantity)
            => ReadCoilsOrDiscreteInputs(slaveId, 0x02, startAddress, quantity);

        /// <summary>
        /// 03/04 共用的读流程：
        ///   ① 校验 quantity（上限 125，超了从站会回异常码 03）
        ///   ② 组请求帧
        ///   ③ ExecuteRead 拿回 ModbusFrame
        ///   ④ 核对数量 —— frame[2] 声称的字节数是照从站说的，
        ///      它回了 3 个而你要 4 个时，不核对就会少一个值还照常返回。
        /// </summary>
        private ushort[] ReadRegisters(byte slaveId, byte functionCode, ushort startAddress, ushort quantity)
        {
            //判断长度是否在 1~125 之间
            if (quantity <1 || quantity > 125)
                throw new ArgumentOutOfRangeException(nameof(quantity), "03/04 一次最多 125 个寄存器");
            byte[] request = _codec.BuildReadHoldingRegisters(slaveId,functionCode,startAddress, quantity);
            ModbusFrame frame = ExecuteRead(request, slaveId, functionCode, quantity);//已经存了完整的帧
            if(frame.Register.Length != quantity)
                throw new InvalidDataException($"寄存器数量不符：要 {quantity}，回 {frame.Register.Length}");
            return frame.Register;
        }
        //校验 quantity (01/02)
        private bool[] ReadCoilsOrDiscreteInputs(byte slaveId, byte functionCode, ushort startAddress, ushort quantity)
        {
            if(quantity <1 || quantity > 2000)
                throw new ArgumentOutOfRangeException(nameof(quantity), "01/02 一次最多 2000 个");
            byte[] request = _codec.BuildReadHoldingRegisters(slaveId,functionCode,startAddress, quantity);
            ModbusFrame frame = ExecuteRead(request,slaveId, functionCode, quantity);
            if(frame.Coils.Length < quantity)
                throw new InvalidDataException($"位数量不够：要 {quantity}，回 {frame.Coils.Length}");
            return frame.Coils.Take(quantity).ToArray();
        }

        // ================= 写 =================

        public void WriteSingleRegister(byte slaveId, ushort address, ushort value)
        {
            byte[] write = _codec.BuildWriteSingleRequest(slaveId, address, value);
            ExecuteWrite(write, slaveId, 0x06);
        }

        public void WriteMultipleRegisters(byte slaveId, ushort startAddress, ushort[] values)
        {
            // 上限 123 而不是 125：0x10 的帧还要多带 1 个"字节数"字节，数据区装不下 125 个。
            if (values.Length < 1 || values.Length > 123)
                throw new ArgumentOutOfRangeException(nameof(values), "10 一次最多写 123 个寄存器");

            byte[] write = _codec.BuildWriteMultipleRequest(slaveId, startAddress, values);
            ExecuteWrite(write, slaveId, 0x10);
        }

        public void WriteSingleCoil(byte slaveId, ushort address, bool on)
        {
            // 05 的“开”不是 1，是 0xFF00；写 1 从站会回异常码 03（非法数据值）。
            // bool → 0xFF00 / 0x0000 的转换已经在 codec 里做掉了，这里只传 bool。
            byte[] write = _codec.BuildWriteSingleCoilsRequest(slaveId, address, on);
            ExecuteWrite(write, slaveId, 0x05);
        }

        public void WriteMultipleCoils(byte slaveId, ushort startAddress, bool[] values)
        {
            // 上限 1968 而不是 2000：位打包后数据区是 (N+7)/8 字节，1968 个正好 246 字节。
            if (values.Length < 1 || values.Length > 1968)
                throw new ArgumentOutOfRangeException(nameof(values), "0F 一次最多写 1968 个线圈");

            byte[] write = _codec.BuildWriteMultipleCoilsRequest(slaveId, startAddress, values);
            ExecuteWrite(write, slaveId, 0x0F);
        }

        // ================= 一问一答（文件的核心） =================
        //
        // 流程：
        //
        //   lock {
        //      for attempt = 0 .. retries {
        //        开秒表 → transport.Write(请求) → ReadResponse() → 停秒表
        //        记录报文（RecordFrame）
        //        Parse → 是异常帧就抛 ModbusSlaveException
        //        成功 → SuccessCount++ → return
        //        失败 → FailCount++ / LastError=... / 判断该不该重试 / Thread.Sleep
        //      }
        //   }
        //
        // 三个判断点，错一个就出问题：
        //   · lock 的范围要盖住"写 + 收"整段，只包 Write 等于没加锁。
        //   · ModbusSlaveException 不重试 —— 从站活着并且明确拒绝了，重试是白问一遍。
        //   · 重试次数 = _retries，循环最多跑 _retries + 1 次（首次 + N 次重试）。

        private ModbusFrame ExecuteRead(byte[] request, byte slaveId, byte functionCode, ushort quantity)
        {
            lock (_sync)
            {
                for(int atemp = 0; atemp <= _retries; atemp++)
                {
                    // 每次尝试都从空缓冲开始。
                    // 不清的话，上一轮失败留下的残字节会压在开头，这一轮的帧长和 CRC 全在垃圾上算。
                    // 现象是"重试 N 次全失败，但手动再点一次又好了"。
                    _rx.Clear();
                    try
                    {
                        // 开始计时,
                        var sw = Stopwatch.StartNew();
                        //发送请求
                        _transport.Write(request);
                        byte[] response = ReadResponse(functionCode, quantity);
                        sw.Stop();
                        RecordFrame(request,response, sw.Elapsed.TotalMilliseconds);//保存报文和耗时
                        ModbusFrame frame = _codec.Parse(response, slaveId, functionCode);    //校验并且保存
                        if (frame.IsException)
                        {
                            throw new ModbusSlaveException(slaveId, functionCode, frame.ExceptionCode);
                        }
                        SuccessCount++;
                        return frame;
                    }
                    catch (Exception ex)
                    {
                        // 参数类错误（数量越界、功能码不认识）不是通讯故障：
                        // 算进 FailCount 会让成功率骗人 —— "我填错了"和"设备没回"是两件事。
                        if (ex is not ArgumentException) FailCount++;
                        LastError = ex.Message;
                        if(!IsRetryable(ex) || atemp == _retries)
                        {
                            throw;
                        }
                        Thread.Sleep(RetryIntervalMs);
                    }
                }
                throw new InvalidOperationException("重试循环未执行（_retries 被改坏？）");
            }
        }

        private void ExecuteWrite(byte[] request, byte slaveId, byte functionCode)
        {
            // 和 ExecuteRead 几乎一样，只是不返回数据、校验方式不同。
            // 提示：写类应答“长度恒 8”，且不含字节数字段，所以不能直接丢给 Parse
            //       （你 Parse 里那句 frame.Length != 5 + frame[2] 只对读类成立）。
            lock (_sync)
            {
                for(int atemp = 0; atemp <= _retries; atemp++)
                {
                    // 同 ExecuteRead：每轮从空缓冲开始，避免上一轮残字节污染
                    _rx.Clear();
                    try
                    {
                        // 开始计时
                        var sw = Stopwatch.StartNew();
                        //把请求帧推上总线（"问"），从站才会回话
                        _transport.Write(request);
                        //读操作在ReadResponse里
                        byte[] response = ReadResponse(functionCode, 0);//写完后从站会回显请求，读到的就是应答帧
                        //为了不污染内存和下一次的请求，清空缓冲区
                        sw.Stop();
                        //保存
                        RecordFrame(request,response,sw.Elapsed.TotalMilliseconds);
                        //写操作不用校验
                        ValidateWriteResponse(response, slaveId, functionCode);
                        SuccessCount++;
                        return;

                    }
                    catch (Exception ex)
                    {
                        // 参数类错误（数量越界、功能码不认识）不是通讯故障：
                        // 算进 FailCount 会让成功率骗人 —— "我填错了"和"设备没回"是两件事。
                        if (ex is not ArgumentException) FailCount++;
                        LastError = ex.Message;
                        if (!IsRetryable(ex) || atemp == _retries) throw;
                        Thread.Sleep(RetryIntervalMs);
                    }
                }
            }
        }

        /// <summary>
        /// 收一帧 —— 整个 Master 的核心时序。
        ///
        /// 分两步，因为必须先算出长度才知道"多少算够"：
        ///   ① 保证缓冲里至少 2 字节（从站 + 功能码），看 frame[1] & 0x80
        ///        为 1 → 异常帧，恒 5 字节
        ///        为 0 → 正常帧，按 ExpectedResponseLength 算
        ///   ② 保证缓冲里凑够整帧，然后整段取走
        ///
        /// 为什么不能"一次按正常长度读"：
        ///   从站回异常帧时只发 5 个字节，你还在等 9 个 → 一直等到 ReadTimeout。
        ///   现象是从站明明回了"非法地址"，你却只看到"超时"，然后去查波特率。
        ///
        /// 半包靠 EnsureBytes 的循环解决：一次 Read 只回来 3 个字节也没关系，
        /// 缓冲里不够就继续读，够了才往下走。
        /// </summary>
        private byte[] ReadResponse(byte functionCode, ushort quantity)
        {
            // ① 先凑够 2 字节，才能算总长
            EnsureBytes(2);
            int total = (_rx[1] & 0x80) != 0 ? 5 : ExpectedResponseLength(functionCode, quantity);

            // ② 再凑够整帧
            EnsureBytes(total);

            // ③ 取走。到这一步 _rx.Count >= total 已经成立，TryTake 不该失败
            if (!_rx.TryTake(total, out byte[] frame))
                throw new InvalidOperationException($"刚凑满 {total} 字节却取不出整帧（缓冲状态异常）");

            return frame;
        }

        /// <summary>
        /// 缓冲里不够 need 个字节，就一直从串口读，直到够为止。
        /// 名字就是它的全部逻辑：不够 → 读 → 追加。
        ///
        /// 超时由串口自己的 ReadTimeout 抛（Read 读不到会抛 TimeoutException），
        /// 这里只兜 n &lt;= 0 这种不该发生的情况。
        /// </summary>
        private void EnsureBytes(int need)
        {
            while (_rx.Count < need)
            {
                int n = _transport.Read(_scratch);
                if (n <= 0)
                    throw new TimeoutException($"收帧超时：已经收到 {_rx.Count}，还差 {need - _rx.Count}");

                _rx.Append(_scratch.AsSpan(0, n));
            }
        }

        /// <summary>
        /// 应答总长度 —— 就是组帧公式的镜像：
        ///   01/02 → 5 + (N+7)/8   （位打包，ceil(N/8) 个数据字节）
        ///   03/04 → 5 + 2N
        ///   05/06/0F/10 → 8       （写类不回数据）
        /// 注意 5 = 从站1 + 功能码1 + 字节数1 + CRC2。
        /// </summary>
        private static int ExpectedResponseLength(byte functionCode, ushort quantity) => functionCode switch
        {
            0x01 or 0x02 => 5 + (quantity + 7) / 8,  // 位打包：ceil(N/8) 个数据字节
            0x03 or 0x04 => 5 + quantity * 2,         // 每寄存器 2 字节
            0x05 or 0x06 or 0x0F or 0x10 => 8,        // 写类：回显请求，无数据区
            _ => throw new ArgumentOutOfRangeException(nameof(functionCode), $"不认识的功能码 0x{functionCode:X2}")
        };

        /// <summary>
        /// 写类应答校验：长度必须 8、CRC 对、从站对、功能码对；功能码最高位为 1 就是异常帧。
        ///
        /// 这段逻辑和 Parse 有重叠。理想形态是把 Parse 改成按功能码分支
        /// （读类 5+数据、写类固定 8），然后这里直接删掉、统一调 Parse。
        /// 暂时保留分开的实现：写类应答不带数据区，多走一遍位解包没有意义。
        /// </summary>
        private static void ValidateWriteResponse(byte[] response, byte slaveId, byte functionCode)
        {
            if(response.Length < 5)
                throw new InvalidDataException($"写类应答长度不够：{response.Length}");
            //校验CRC
            ushort expect = GetCrc.Compute(response.AsSpan(0, response.Length - 2));
            ushort actual = (ushort)(response[response.Length - 2] | response[response.Length - 1] << 8);
            if(expect != actual)
                throw new InvalidDataException($"写类应答 CRC 错：算 0x{expect:X4}，帧里 0x{actual:X4}");
            if(response[0] != slaveId)
                throw new InvalidDataException($"写类应答从站不对：要 {slaveId}，回 {response[0]}");
            if((response[1] & 0x7f) != functionCode)
                throw new InvalidDataException($"写类应答功能码不对：要 {functionCode}，回 {response[1]}");
            if ((response[1] & 0x80) !=0)
                throw new ModbusSlaveException(slaveId, functionCode, response[2]);
            if(response.Length != 8)//写类应答恒 8 字节，帧不带数据区
                throw new InvalidDataException($"写类应答长度不对：要 8，回 {response.Length}");
        }

        /// <summary>把这一轮的报文和耗时记下来，给状态栏/报文框用</summary>
        private void RecordFrame(byte[] request, byte[] response, double elapsedMs)
        {
            LastRequestHex = string.Join(' ', request.Select(b => b.ToString("X2")));
            LastResponseHex = string.Join(' ', response.Select(b => b.ToString("X2")));
            LastElapsedMs = elapsedMs;
        }

        /// <summary>
        /// 哪些异常值得重试？
        ///   该重试：TimeoutException（可能丢了一帧）、IOException（线路抖）、
        ///           InvalidDataException / InvalidOperationException（CRC 错、半帧 —— 再问一次可能就好了）
        ///   不该重试：ModbusSlaveException（从站明确拒绝，重试答案一样）、
        ///            ArgumentException（参数写错，重试一万次也一样）
        /// </summary>
        private static bool IsRetryable(Exception ex) => ex switch
        {
            TimeoutException => true,   // 帧丢了、从站慢了 —— 再问一次真可能回来
            IOException => true,   // 线路抖动、USB 转 485 瞬时错误
            InvalidDataException => true, // CRC 错、半帧、地址不符 —— 数据被污染，重发就好
            _ => false   // 其余一律不重试;
        };
    }
}
