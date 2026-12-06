using MbStudio.core.Interface;

namespace MbStudio.core.Service
{
    /// <summary>
    /// 模拟从站：接在 IModbusTransport 的位置上，充当“一根接了一台设备的线”。
    /// 收到请求字节 → 按协议生成合法应答 → 供 Read 取走。
    /// 用途有两个：没有硬件时演示界面；写单元测试时构造各种异常应答。
    /// </summary>
    public sealed class SimulatedSlave : IModbusTransport
    {
        private readonly ushort[] _registers;
        private readonly bool[] _coils;

        private byte[] _reply = Array.Empty<byte>();
        private int _cursor;
        private bool _open;
        private int _tick;

        public SimulatedSlave(byte slaveId = 1, int registerCount = 64, int coilCount = 64)
        {
            SlaveId = slaveId;
            _registers = new ushort[registerCount];
            _coils = new bool[coilCount];

            // 模拟一台温湿度变送器：温度 23.5℃、湿度 56.8%、气压 1013hPa、露点 25.0℃
            // 值都是“放大 10 倍后的整数”，上位机收到再乘 0.1 —— 这就是工程里的“缩放因子”
            _registers[0] = 235;
            _registers[1] = 568;
            _registers[2] = 1013;
            _registers[3] = 25;

            _coils[0] = true;
        }

        public byte SlaveId { get; }

        /// <summary>模拟设备的“当前值”，方便调试时直接看</summary>
        public ushort[] Registers => _registers;
        public bool[] Coils => _coils;

        public bool IsOpen => _open;

        public void Open()
        {
            _open = true;
            _cursor = 0;
            _reply = Array.Empty<byte>();
        }

        public void Close()
        {
            _open = false;
            _cursor = 0;
            _reply = Array.Empty<byte>();
        }

        public void Dispose() => Close();

        public void Write(ReadOnlySpan<byte> request)
        {
            if (!_open) throw new InvalidOperationException("模拟从站未打开");

            _reply = BuildReply(request);
            _cursor = 0;
        }

        public int Read(Span<byte> datas)
        {
            if (!_open) throw new InvalidOperationException("模拟从站未打开");

            int n = Math.Min(_reply.Length - _cursor, datas.Length);
            if (n <= 0) return 0;      // 没有应答 → 主站会按“超时”处理

            _reply.AsSpan(_cursor, n).CopyTo(datas);
            _cursor += n;
            return n;
        }

        // ================= 从站行为 =================

        private byte[] BuildReply(ReadOnlySpan<byte> request)
        {
            if (request.Length < 8) return Array.Empty<byte>();

            byte slave = request[0];
            byte function = request[1];
            ushort address = ReadUInt16(request, 2);
            ushort quantity = ReadUInt16(request, 4);

            // 地址不是自己 → 装死。这正是 RS485 上“一主多从”的真实行为：不该应你的绝不开口。
            if (slave != SlaveId) return Array.Empty<byte>();

            return function switch
            {
                0x03 or 0x04 => ReadRegistersReply(function, address, quantity),
                0x06 => WriteSingleRegisterReply(address, request),
                0x10 => WriteMultipleRegistersReply(address, quantity, request),
                0x01 => ReadCoilsReply(function, address, quantity),
                0x05 => WriteSingleCoilReply(address, request),
                0x0F => WriteMultipleCoilsReply(address, quantity, request),
                _ => ExceptionReply(function, 0x01),      // 不支持的功能码 → 异常码 01
            };
        }

        private byte[] ReadRegistersReply(byte function, ushort address, ushort quantity)
        {
            if (quantity is < 1 or > 125) return ExceptionReply(function, 0x03);
            if (address + quantity > _registers.Length) return ExceptionReply(function, 0x02);

            Drift();

            byte[] reply = new byte[3 + quantity * 2];
            reply[0] = SlaveId;
            reply[1] = function;
            reply[2] = (byte)(quantity * 2);

            for (int i = 0; i < quantity; i++)
                WriteUInt16(reply, 3 + i * 2, _registers[address + i]);

            return WithCrc(reply);
        }

        private byte[] WriteSingleRegisterReply(ushort address, ReadOnlySpan<byte> request)
        {
            if (address >= _registers.Length) return ExceptionReply(0x06, 0x02);

            _registers[address] = ReadUInt16(request, 4);

            // 05/06 的应答就是“原样回显请求的前 6 字节”，再补 CRC
            return WithCrc(request.Slice(0, 6).ToArray());
        }

        private byte[] WriteMultipleRegistersReply(ushort address, ushort quantity, ReadOnlySpan<byte> request)
        {
            if (quantity is < 1 or > 123) return ExceptionReply(0x10, 0x03);
            if (address + quantity > _registers.Length) return ExceptionReply(0x10, 0x02);
            if (request.Length < 9 + quantity * 2) return ExceptionReply(0x10, 0x03);

            for (int i = 0; i < quantity; i++)
                _registers[address + i] = ReadUInt16(request, 7 + i * 2);

            byte[] reply = new byte[6];
            reply[0] = SlaveId;
            reply[1] = 0x10;
            WriteUInt16(reply, 2, address);
            WriteUInt16(reply, 4, quantity);
            return WithCrc(reply);
        }

        private byte[] ReadCoilsReply(byte function, ushort address, ushort quantity)
        {
            if (quantity is < 1 or > 2000) return ExceptionReply(function, 0x03);
            if (address + quantity > _coils.Length) return ExceptionReply(function, 0x02);

            int byteCount = (quantity + 7) / 8;
            byte[] reply = new byte[3 + byteCount];
            reply[0] = SlaveId;
            reply[1] = function;
            reply[2] = (byte)byteCount;

            for (int i = 0; i < quantity; i++)
                if (_coils[address + i])
                    reply[3 + i / 8] |= (byte)(1 << (i % 8));   // LSB 优先，和组帧时同一套下标

            return WithCrc(reply);
        }

        private byte[] WriteSingleCoilReply(ushort address, ReadOnlySpan<byte> request)
        {
            if (address >= _coils.Length) return ExceptionReply(0x05, 0x02);

            ushort value = ReadUInt16(request, 4);
            if (value != 0xFF00 && value != 0x0000) return ExceptionReply(0x05, 0x03);   // 只有两个合法值

            _coils[address] = value == 0xFF00;
            return WithCrc(request.Slice(0, 6).ToArray());
        }

        private byte[] WriteMultipleCoilsReply(ushort address, ushort quantity, ReadOnlySpan<byte> request)
        {
            if (quantity is < 1 or > 1968) return ExceptionReply(0x0F, 0x03);
            if (address + quantity > _coils.Length) return ExceptionReply(0x0F, 0x02);

            for (int i = 0; i < quantity; i++)
            {
                byte b = request[7 + i / 8];
                _coils[address + i] = (b & (1 << (i % 8))) != 0;
            }

            byte[] reply = new byte[6];
            reply[0] = SlaveId;
            reply[1] = 0x0F;
            WriteUInt16(reply, 2, address);
            WriteUInt16(reply, 4, quantity);
            return WithCrc(reply);
        }

        /// <summary>让温度缓慢变化，界面上能看出“值在动”，而不是一个死数</summary>
        private void Drift()
        {
            _tick++;
            _registers[0] = (ushort)(230 + _tick % 15);
        }

        private byte[] ExceptionReply(byte function, byte code)
        {
            byte[] reply = { SlaveId, (byte)(function | 0x80), code };
            return WithCrc(reply);
        }

        // ================= 字节工具 =================

        private static byte[] WithCrc(byte[] payload)
        {
            byte[] frame = new byte[payload.Length + 2];
            payload.CopyTo(frame, 0);

            ushort crc = GetCrc.Compute(frame.AsSpan(0, payload.Length));
            frame[payload.Length] = (byte)(crc & 0xFF);
            frame[payload.Length + 1] = (byte)(crc >> 8);
            return frame;
        }

        private static ushort ReadUInt16(ReadOnlySpan<byte> source, int offset) =>
            (ushort)((source[offset] << 8) | source[offset + 1]);

        private static void WriteUInt16(byte[] target, int offset, ushort value)
        {
            target[offset] = (byte)(value >> 8);
            target[offset + 1] = (byte)(value & 0xFF);
        }
    }
}
