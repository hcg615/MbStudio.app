using MbStudio.core.Interface;

namespace MbStudio.core.Service
{
    /// <summary>
    /// 串口业务调度：所有读写都从这层出去，锁和 Task 都在这里。
    /// 界面只负责 await 和显示结果，不出现 lock，也不出现 Task.Run。
    ///
    /// 结构：
    ///   ① 8 个 XxxAsync：给界面用，一行转发
    ///   ② Execute（同步核心）/ RunAsync（异步外壳）：唯一把锁和 Task 拼在一起的地方
    ///   ③ Start / StopAsync：定时轮询，循环里复用 ② 的同步核心
    ///
    /// 两把锁的分工，获取顺序从外到内，反了会死锁：
    ///   PollingService._ioLock → ModbusRtuMaster._sync
    ///   外层：一次业务操作（含重试、含报文快照）不被打断 ——
    ///         LastRequestHex / LastResponseHex 是两个独立字段，并发写会让报文框
    ///         出现"A 的请求 + B 的应答"这种线上根本不存在过的帧。
    ///   内层：总线上"一问一答"不交错。
    /// </summary>
    public sealed class PollingService : IAsyncDisposable
    {
        private readonly IModbusMaster _master;

        /// <summary>保护"一次完整请求"。里面有阻塞 IO，所以持锁期间不能 await。</summary>
        private readonly object _ioLock = new object();

        private CancellationTokenSource? _cts;
        private Task? _loop;

        public PollingService(IModbusMaster master)
        {
            _master = master ?? throw new ArgumentNullException(nameof(master));
        }

        // ================= ① 同步核心 =================

        // 为什么还要有同步版本：轮询循环本来就在后台线程上，再套一层 Task.Run 等于白占
        // 一个线程池线程，而且"排队等线程池"的时间会被算进通讯耗时，看着像设备变慢了。

        private T Execute<T>(Func<IModbusMaster, T> work)
        {
            lock (_ioLock)
            {
                return work(_master);
            }
        }

        private void Execute(Action<IModbusMaster> work)
        {
            lock (_ioLock)
            {
                work(_master);
            }
        }

        // ================= ② 异步外壳 =================

        // 全类唯一把 lock 和 Task.Run 拼在一起的地方。
        //
        // 顺序：Task.Run 在外层包住 lock，不能反过来。
        //   反写 lock (_ioLock) { return Task.Run(...); } 的后果是：锁只保护了"创建任务"
        //   那一瞬，任务真正跑起来时锁早释放了 —— 看着加了锁，实际一行都没锁住。
        //   这种写法不报错，只偶发乱帧。
        //
        // 也不在 lock 里 await：编译器直接拦（CS1996）。await 会把线程还回去，
        // 锁却还攥在手上，别的线程拿到锁就是死锁。

        private Task<T> RunAsync<T>(Func<IModbusMaster, T> work)
        {
            return Task.Run(() => Execute(work));
        }

        private Task RunAsync(Action<IModbusMaster> work)
        {
            return Task.Run(() => Execute(work));
        }

        // ================= ② 读写方法（界面直接 await 这些） =================
        //
        // 不接收 CancellationToken：串口的 Read 阻塞在驱动里，取消信号到不了内核，
        // 传进来只会给人"能取消"的错觉。超时由 SerialPort.ReadTimeout 负责，
        // Master 会把它翻译成 TimeoutException。

        /// <summary>03 读保持寄存器</summary>
        public Task<ushort[]> ReadHoldingRegistersAsync(byte slaveId, ushort startAddress, ushort quantity)
            => RunAsync(m => m.ReadHoldingRegisters(slaveId, startAddress, quantity));

        /// <summary>04 读输入寄存器</summary>
        public Task<ushort[]> ReadInputRegistersAsync(byte slaveId, ushort startAddress, ushort quantity)
            => RunAsync(m => m.ReadInputRegisters(slaveId, startAddress, quantity));

        /// <summary>01 读线圈</summary>
        public Task<bool[]> ReadCoilsAsync(byte slaveId, ushort startAddress, ushort quantity)
            => RunAsync(m => m.ReadCoils(slaveId, startAddress, quantity));

        /// <summary>02 读离散输入</summary>
        public Task<bool[]> ReadDiscreteInputsAsync(byte slaveId, ushort startAddress, ushort quantity)
            => RunAsync(m => m.ReadDiscreteInputs(slaveId, startAddress, quantity));

        /// <summary>06 写单个寄存器</summary>
        public Task WriteSingleRegisterAsync(byte slaveId, ushort address, ushort value)
            => RunAsync(m => m.WriteSingleRegister(slaveId, address, value));

        /// <summary>10 写多个寄存器</summary>
        public Task WriteMultipleRegistersAsync(byte slaveId, ushort startAddress, ushort[] values)
            => RunAsync(m => m.WriteMultipleRegisters(slaveId, startAddress, values));

        /// <summary>05 写单个线圈</summary>
        public Task WriteSingleCoilAsync(byte slaveId, ushort address, bool on)
            => RunAsync(m => m.WriteSingleCoil(slaveId, address, on));

        /// <summary>0F 写多个线圈</summary>
        public Task WriteMultipleCoilsAsync(byte slaveId, ushort startAddress, bool[] values)
            => RunAsync(m => m.WriteMultipleCoils(slaveId, startAddress, values));

        // ================= ③ 定时轮询 =================

        public bool IsRunning => _loop is { IsCompleted: false };

        /// <summary>
        /// 启动轮询。
        /// </summary>
        /// <param name="body">
        /// 必须是同步方法（锁里不能有 await）。它跑在后台线程上，所以：
        ///   ① 更新控件要自己回到 UI 线程（WPF 用 Dispatcher.BeginInvoke），
        ///      ObservableCollection 跨线程修改会抛 NotSupportedException；
        ///   ② 异常要在 body 内部 catch —— Task 里没人接的异常会静默消失；
        ///   ③ 用参数传进来的 master，别在闭包里捕获字段，那样关串口后手里是个僵尸对象。
        /// </param>
        /// <param name="intervalMs">两次采样的间隔（"上一次结束后再等"，不是固定节拍）</param>
        public void Start(Action<IModbusMaster> body, int intervalMs)
        {
            lock (_ioLock)
            {
                // 用 _cts 判重而不是 IsRunning：上一轮正在停止（loop 还没跑完）时
                // IsRunning 可能已经是 false，这时再起一个新循环会和旧的那轮撞车。
                if (_cts is not null) return;

                CancellationTokenSource cts = new CancellationTokenSource();
                _cts = cts;

                _loop = Task.Run(async () =>
                {
                    while (!cts.IsCancellationRequested)
                    {
                        try
                        {
                            Execute(m => body(m));   // 锁在 Execute 里，循环本身不持锁
                        }
                        catch (Exception ex)
                        {
                            // 兜底，而不是"顺手加个 try"。
                            //
                            // 不加会怎样：body 一旦抛出去，这个 Task 就变成 faulted，循环直接结束，
                            // 采集静默停止 —— 界面上没有任何提示，用户以为还在采，其实早就断了。
                            // 这种故障最难查，因为日志里一条都没有。
                            //
                            // 加在这里的原则是"记录 + 继续"，不是"吞掉"：
                            // 采集中断一次不应该让整个采集任务死掉，但必须留下线索。
                            LogManage.Log("采集异常：" + ex.Message, LogManage.LogLevel.error);
                        }

                        try
                        {
                            await Task.Delay(intervalMs, cts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }, cts.Token);
            }
        }

        /// <summary>
        /// 停止轮询。异步等待循环退出，所以 UI 线程不会被卡住。
        ///
        /// 为什么"异步"还要"等"：取消信号只能打断 Task.Delay，打断不了正在进行的串口读。
        /// 不等就返回，调用方紧接着 Dispose 串口，正在读的那一轮会撞上已释放的对象
        /// （ObjectDisposedException，位置随机，极难复现）。await 等的是同一段时间，
        /// 但等待期间界面照常响应、照常重绘。
        ///
        /// 可重复、可并发调用：字段在锁内一次置空，后到的调用者看到 null 直接返回。
        /// </summary>
        public async Task StopAsync()
        {
            CancellationTokenSource? cts;
            Task? loop;

            lock (_ioLock)
            {
                cts = _cts;
                loop = _loop;
                _cts = null;
                _loop = null;
            }

            if (cts is null) return;   // 没启动过，或已被另一次 StopAsync 处理完

            cts.Cancel();              // 让 Task.Delay 立刻抛，循环跳出

            if (loop is not null)
            {
                try
                {
                    // 等的是"当前这一轮 IO 收尾"，最长一次 ReadTimeout × 重试次数。
                    await loop;
                }
                catch (OperationCanceledException)
                {
                    // Task.Delay 被取消，正常退出路径
                }
                catch (AggregateException)
                {
                    // body 该自己处理异常；这里只保证循环能停
                }
            }

            cts.Dispose();
        }

        public ValueTask DisposeAsync() => new ValueTask(StopAsync());
    }
}
