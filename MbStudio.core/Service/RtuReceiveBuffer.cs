using System;

namespace MbStudio.core.Service
{
    /// <summary>
    /// 接收缓冲区：只管"存字节"和"按长度取走"，不认识 Modbus，也不认识串口。
    ///
    /// 为什么要它：
    ///   串口一次 Read 回来多少字节是不确定的 —— 可能一次全到，也可能 3 个 3 个地来。
    ///   反正先存着，业务层要多少取多少，多的留在里面等下一次。
    ///
    /// 它故意不知道协议：
    ///   帧长多少、CRC 对不对，全在 ModbusRtuMaster 里判断。
    ///   这样换个串口设备，这个类一行都不用改。
    /// </summary>


    internal sealed class RtuReceiveBuffer
    {
        private readonly byte[] _buf = new byte[512];   // RTU 一帧最长 256，512 足够放下"一帧 + 残留"
        private int _count;                              // 当前存了多少字节
        /// <summary>
        /// 窥视缓冲最前面 length 个字节，不取走。
        /// 注意：返回的 span 指向内部数组，只在本次调用内有效（Append 会往尾部写，不会重分配，但别存下来）。
        /// </summary>
        public ReadOnlySpan<byte> Peek(int length) => _buf.AsSpan(0, Math.Min(length, _count));

        /// <summary>缓冲里还有多少字节（ReadResponse 靠它判断够不够一帧）</summary>
        public int Count => _count;

        /// <summary>窥视第 index 个字节，不取出（收帧要先看前 2 字节才能算出长度）</summary>
        public byte this[int index] => _buf[index];

        /// <summary>
        /// 把这次从串口读到的字节追加到缓冲末尾。
        ///
        /// 要做的事：data 写到 _count 处往后，_count 跟着增加。
        /// 要求：装不下时必须抛异常，不要静默截断 ——
        ///       静默截断会让后面每一帧都错位，而现象只是"偶尔读不到"，现场很难查。
        /// </summary>
        public void Append(ReadOnlySpan<byte> data)
        {
            // _count + data.Length > _buf.Length 时抛异常.
            if (_count + data.Length > _buf.Length)
                throw new InvalidOperationException("接收缓冲区不足");
            // 把 data 拷到 _buf[_count] 处
            data.CopyTo(_buf.AsSpan(_count));
            _count += data.Length;
        }

        /// <summary>
        /// 够 length 个字节就整段取走；不够返回 false，缓冲区一个字节都不要动。
        /// 返回 false 不是错误，意思是"再给我点字节"。
        /// </summary>
        public bool TryTake(int length, out byte[] frame)
        {
            // 不够：一个字节都不动，告诉调用方"再给我点字节"。
            // 这里千万不能"有多少先给多少" —— 半帧交给 Parse 只会得到 CRC 错，
            // 而且真正的数据已经被你取走了，重试也补不回来。
            if (_count < length)//length就是前面算的total
            {
                frame = Array.Empty<byte>();
                return false;
            }

            // 拷最前面 length 个字节出去。
            // ToArray 是必要的：frame 要给 Parse 用，不能指向 _buf 的视图（后面会被覆盖）。
            frame = _buf.AsSpan(0, length).ToArray();

            // 剩下的往前挪到开头。这一行是 TryTake 的全部难点。
            // 不挪：_count 减了但数据留在原位，下次 Append 接在旧的 _count 后面，
            //       而读取又从头开始 —— 中间那一段永远读不到，
            //       现象就是"第一帧正常，第二帧开始永远解析失败"。
            // Span.CopyTo 内部用 memmove，源和目标重叠（目标在前）是安全的，不会自己盖自己。
            _buf.AsSpan(length, _count - length).CopyTo(_buf);

            _count -= length;
            return true;
        }

        /// <summary>
        /// 清空。ExecuteRead / ExecuteWrite 每次重试前都会调它。
        /// 方法体只有一行，但它是"重试不复用上一轮残字节"的唯一保证。
        /// 不写它的表现：第一次失败之后所有重试必然失败，手动再点一次又好了。
        /// </summary>
        public void Clear()
        {
            // 只把长度归零，不清 _buf 的内容。
            // 因为"有效数据"由 _count 定义，后面 Append 会覆盖那些旧字节；
            // 清 512 字节的数组只是白花时间，一行 memset 换不来任何正确性。
            _count = 0;
        }
    }
}
