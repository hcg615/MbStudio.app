using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MbStudio.core.Interface;

namespace MbStudio.core.Service
{
    public class ModbusRtuCodec : IModbusFrameCodec
    {
        //读取
        public byte[] BuildReadHoldingRegisters(byte slaceId, byte functionCode, ushort startAddress, ushort quantity)
        {
            byte[] frame = new byte[8];
            frame[0] = slaceId;
            frame[1] = functionCode;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xff);
            frame[4] = (byte)(quantity >> 8);
            frame[5] = (byte)(quantity & 0xff);
            ushort crc = Crc(frame);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }
        //写入多个线圈状态
        public byte[] BuildWriteMultipleCoilsRequest(byte slaveId, ushort startAddress, bool[] values)
        {
            if (values.Length is < 1 or > 1968)
                throw new ArgumentOutOfRangeException(nameof(values), "0x0F 单次最多写 1968 个线圈");

            int byteCount = (values.Length + 7) / 8;    // 向上取整：9 个线圈 → 2 字节
            var frame = new byte[9 + byteCount];

            frame[0] = slaveId;
            frame[1] = 0x0F;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xFF);
            frame[4] = (byte)(values.Length >> 8);      // 线圈数量 N
            frame[5] = (byte)(values.Length & 0xFF);
            frame[6] = (byte)byteCount;                 // 字节数，不是 N 也不是 2N

            for (int i = 0; i < values.Length; i++)
                if (values[i])
                    frame[7 + i / 8] |= (byte)(1 << (i % 8));   // 必须是 |=，必须 LSB 优先
                                                                //使用span,不用额外创建
            int len = frame.Length - 2;
            ushort crc = GetCrc.Compute(frame.AsSpan(0, len));
            frame[len] = (byte)(crc & 0xff);
            frame[len + 1] = (byte)(crc >> 8);
            return frame;
        }
        //向保持型寄存器中写入多个
        public byte[] BuildWriteMultipleRequest(byte slave, ushort startAddress, ushort[] value)
        {
            byte[] frame = new byte[9 + value.Length * 2];
            if (value.Length < 1 || value.Length > 123) throw new ArgumentOutOfRangeException(nameof(value), "0x10 单次最多写 123 个寄存器");
            frame[0] = slave;
            frame[1] = 0x10;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xff);
            //寄存器数量
            frame[4] = (byte)(value.Length >> 8);
            frame[5] = (byte)(value.Length & 0xff);
            //字节数量
            frame[6] = (byte)(value.Length * 2);
            for(int i = 0; i < value.Length; i++)
            {
                frame[7 + i * 2] = (byte)(value[i] >> 8);
                frame[8 + i * 2] = (byte)(value[i] & 0xff);
            }
            ushort crc = Crc(frame);
            frame[frame.Length - 2] = (byte)(crc & 0xff);
            frame[frame.Length - 1] = (byte)(crc >> 8);
            return frame;
        }
        //写入单个
        public byte[] BuildWriteSingleRequest(byte slave, byte functionCode, ushort startAddress, ushort value)
        {
            byte[] frame = new byte[8];
            frame[0] = slave;
            frame[1] = functionCode;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xff);
            frame[4] = (byte)(value >> 8);
            frame[5] = (byte)(value & 0xff);
            ushort crc = Crc(frame);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }
        //传给GetCrc
        private ushort Crc(byte[] bytes)
        {
            byte[] crc = new byte[bytes.Length - 2];
            Array.Copy(bytes, 0, crc, 0, crc.Length);
            return GetCrc.Compute(crc);
        }
    }
}
