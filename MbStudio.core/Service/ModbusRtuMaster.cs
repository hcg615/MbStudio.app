using MbStudio.core.Interface;
using System.Diagnostics;
using System.IO;

namespace MbStudio.core.Service
{
    /// <summary>
    /// 【你要手搓的文件 ①】RTU 主站：一次业务请求 = 组帧 + 写出去 + 收一帧 + 校验 + 重试。
    ///
    /// 面试必问的三个点，全在这个文件里：
    ///   1. 为什么必须 lock？  —— RS485 半双工，UI 手动读和后台轮询会并发调，不加锁两帧会叠在线上。
    ///   2. 为什么收帧要“先读 2 字节”？ —— 异常应答只有 5 字节，按正常长度等必然超时。
    ///   3. 什么样的错该重试，什么样的不该？ —— 从站回了异常码（它活着）不该重试；超时/CRC 错该重试。
    ///
    /// 验收标准（写完跑 Playgroud 里的验证段）：
    ///   - 读 4 个寄存器，能拿到 4 个值，SuccessCount 递增
    ///   - 读越界地址，抛 ModbusSlaveException，异常码 02，且 FailCount 只加 1（不重试）
    ///   - 用一个“故意不回话”的 transport，能抛 TimeoutException，且重试了 retries 次
    ///
    /// 实现时不要照抄 _参考/ModbusRtuMaster_参考实现.txt，先自己写，卡住再看。
    /// </summary>
    public sealed class ModbusRtuMaster : IModbusMaster
    {
        private const int MaxAduLength = 260;      // RTU 一帧最长 256，多留几个字节防越界
        private const int RetryIntervalMs = 30;    // 重试前等多久（别为 0，给从站一点恢复时间）

        private readonly IModbusTransport _transport;
        private readonly IModbusFrameCodec _codec;
        private readonly object _sync = new object();   // 注意：不能用 lock(this)，外部能拿到 this
        private readonly int _retries;

        public ModbusRtuMaster(IModbusTransport transport, IModbusFrameCodec codec, int retries = 1)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _codec = codec ?? throw new ArgumentNullException(nameof(codec));
            _retries = Math.Max(0, retries);
        }

        // ---- 统计与诊断：MainWindow 的状态栏和报文框读的就是这几个属性 ----
        // 你自己实现时，要在“每次请求结束”时更新它们，否则界面永远是 0。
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
        {
            // TODO 你写：调 ReadRegisters(slaveId, 0x03, startAddress, quantity)
            return ReadRegisters(slaveId, 0x03, startAddress, quantity);
        }

        public ushort[] ReadInputRegisters(byte slaveId, ushort startAddress, ushort quantity)
        {
            // TODO 你写：同上，功能码换 0x04
            return ReadRegisters(slaveId,0x04, startAddress, quantity);
        }

        public bool[] ReadCoils(byte slaveId, ushort startAddress, ushort quantity)
        {
            // TODO 先放着：等 codec.Parse 支持 01/02 的位打包，再从这里取 frame.Coils
            return ReadCoilsOrDiscreteInputs(slaveId, 0x01, startAddress, quantity);
        }

        public bool[] ReadDiscreteInputs(byte slaveId, ushort startAddress, ushort quantity)
        {
            // TODO 先放着：等 codec.Parse 支持 01/02 的位打包，再从这里取 frame.DiscreteInputs
            return ReadCoilsOrDiscreteInputs(slaveId, 0x02, startAddress, quantity);
        }

        /// <summary>
        /// 读寄存器共用流程。你要做的事，按顺序：
        ///   ① 校验 quantity（03/04 上限 125，超了从站回异常码 03）
        ///   ② _codec.BuildReadHoldingRegisters(...) 组请求帧
        ///   ③ 交给 ExecuteRead 拿回 ModbusFrame
        ///   ④ 核对 frame.Register.Length == quantity
        ///      —— 为什么要核？因为 frame[2] 声称的字节数是抄从站说的，
        ///         它要是回了 3 个寄存器而你要 4 个，不核对就会少一个值还照常返回。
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
            if(frame.Coils.Length != quantity)
                throw new InvalidDataException($"位数量不够：要 {quantity}，回 {frame.Coils.Length}");
            return frame.Coils;
        }

        // ================= 写 =================

        public void WriteSingleRegister(byte slaveId, ushort address, ushort value)
        {
            // TODO 你写：组 06 帧 → ExecuteWrite
            byte[] write = _codec.BuildWriteSingleRequest(slaveId,0x06,address,value);
            ExecuteWrite(write, slaveId, 0x06);
        }

        public void WriteMultipleRegisters(byte slaveId, ushort startAddress, ushort[] values)
        {
            // TODO 你写：校验 1~123（10 帧上限）→ 组 10 帧 → ExecuteWrite
            byte[] write = _codec.BuildWriteMultipleRequest(slaveId, startAddress, values);
            ExecuteWrite(write, slaveId, 0x10);
        }

        public void WriteSingleCoil(byte slaveId, ushort address, bool on)
        {
            // TODO 你写：on ? 0xFF00 : 0x0000，用 0x05 组帧（codec 的 BuildWriteSingleRequest 收 funcCode）
            // 坑：线圈的“开”不是 1，是 0xFF00。写 1 从站会回异常码 03。
            byte[] write = _codec.BuildWriteSingleRequest(slaveId,0x05,address,on ? (ushort)0xFF00 : (ushort)0x0000);
            ExecuteWrite(write, slaveId, 0x05);
        }

        public void WriteMultipleCoils(byte slaveId, ushort startAddress, bool[] values)
        {
            // TODO 你写：校验 1~1968 → 组 0x0F 帧 → ExecuteWrite
            byte[] write = _codec.BuildWriteMultipleCoilsRequest(slaveId, startAddress, values);
            ExecuteWrite(write, slaveId, 0x0F);
        }

        // ================= 一问一答（这是整个文件的骨头）=================
        //
        // 建议你先画一遍流程再动手：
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
        //   · lock 的范围要盖住“写 + 收”整段，不能只包 Write（只包 Write 等于没加锁）。
        //   · ModbusSlaveException 不要重试 —— 从站活着并且明确拒绝了，重试是白问一遍。
        //   · 重试次数 = _retries，所以循环最多跑 _retries + 1 次（首次 + N 次重试）。

        private ModbusFrame ExecuteRead(byte[] request, byte slaveId, byte functionCode, ushort quantity)
        {
            lock (_sync)
            {
                for(int atemp = 0; atemp <= _retries; atemp++)
                {
                    try
                    {
                        // 开始计时,
                        var sw = Stopwatch.StartNew();
                        //执行写操作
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
                        FailCount++;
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
                    try
                    {
                        // 开始计时
                        var sw = Stopwatch.StartNew();
                        //执行写操作
                        _transport.Write(request);
                        //读操作在ReadResponse里
                        byte[] response = ReadResponse(functionCode, 0);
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
                        FailCount++;
                        LastError = ex.Message;
                        if (!IsRetryable(ex) || atemp == _retries) throw;
                        Thread.Sleep(RetryIntervalMs);
                    }
                }
            }
        }

        /// <summary>
        /// 【核心】收一帧。这是本项目最值钱的十行。
        ///
        /// 必须分两步读：
        ///   第一步：只读 2 个字节（从站 + 功能码）
        ///   第二步：看 frame[1] & 0x80
        ///           为 1 → 异常帧，总长恒 5，再收 3 字节就够
        ///           为 0 → 正常帧，按 ExpectedResponseLength 算出的总长，收剩下的
        ///
        /// 为什么不能“一次按正常长度读”：
        ///   从站回异常帧时只发 5 个字节，你还在等 9 个 → 一直等到 ReadTimeout → 超时。
        ///   现象是从站明明回了“非法地址”，你却只看到“超时”，然后去查波特率。
        ///
        /// 读够的策略见下面的 Fill：一次 Read 可能只回来 3 个字节，要循环累加。
        /// 凑不满就抛 TimeoutException，整帧丢弃 —— 不能“攒着等下一轮补齐”，
        /// RTU 没有序列号，你无法确认后来的字节属于这一帧还是下一帧。
        /// </summary>
        private byte[] ReadResponse(byte functionCode, ushort quantity)
        {
            byte[] head = new byte[2];
            Fill(head, 0, 2);
            int total = (head[1] & 0x80) != 0 ? 5 : ExpectedResponseLength(functionCode, quantity);
            byte[] frame = new byte[total];
            frame[0] = head[0];
            frame[1] = head[1];
            Fill(frame, 2, total - 2);
            return frame;
        }

        /// <summary>填满 count 个字节，读不满就抛 TimeoutException</summary>,半包/粘包处理
        private void Fill(byte[] buffer, int offset, int count)
        {
            int fills = 0;  //定义一个变量，记录已经填充的字节数
            while (fills < count)
            {
                // 读取
                int n = _transport.Read(buffer.AsSpan(offset + fills, count - fills));
                if (n <= 0)
                {
                    throw new TimeoutException($"收帧超时：只收了 {fills}，还差 {count - fills}");
                }
                //加上已经读取到的的n个字节，下次从累加开始
                fills += n;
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
        /// 【留给你判断的事】这段逻辑和 Parse 有重叠。理想形态是把 Parse 改成按功能码分支
        /// （读类 5+数据、写类固定 8），然后这里直接删掉、统一调 Parse。
        /// 要不要现在就重构，你自己决定 —— 但面试被问到“写操作的应答怎么校验”，
        /// 你得能说清为什么它和读不一样。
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
            if(response.Length != 8)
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
