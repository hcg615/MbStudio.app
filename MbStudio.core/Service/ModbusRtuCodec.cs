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
            {
                LogManage.Log("0x0F 单次最多写 1968 个线圈", LogManage.LogLevel.error);
                throw new ArgumentOutOfRangeException(nameof(values), "0x0F 单次最多写 1968 个线圈");
            }
                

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
            if (value.Length < 1 || value.Length > 123)
            {
                LogManage.Log("0x10 单次最多写 123 个寄存器", LogManage.LogLevel.error);
                throw new ArgumentOutOfRangeException(nameof(value), "0x10 单次最多写 123 个寄存器");
            }
                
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

        public ModbusFrame Parse(byte[] frame, byte slaveId, byte functionCode)
        {
            //先判断帧长度是否小于5,小于5则返回异常码01
            if (frame.Length < 5)
            {
                LogManage.Log("帧长度小于5", LogManage.LogLevel.error);
                throw new InvalidOperationException("帧长度小于5");
            }
            //判断CRC是否正确
            int len = frame.Length - 2;
            byte[] crcBytes = new byte[len];
            Array.Copy(frame, 0, crcBytes, 0, len);
            ushort crc = GetCrc.Compute(crcBytes);
            //获取帧中的CRC
            ushort frameCrc = (ushort)(frame[len] | (frame[len + 1] << 8));
            if (crc != frameCrc)
            {
                LogManage.Log("CRC不正确", LogManage.LogLevel.error);
                throw new InvalidOperationException("CRC不正确");
            }
            if (frame[0] != slaveId)
            {
                LogManage.Log("从站地址不正确", LogManage.LogLevel.error);
                throw new InvalidOperationException("从站地址不正确");
            }
            //先不判断异常响应，判断功能码是否正确
            if ((frame[1] & 0x7f) != functionCode)
            {
                LogManage.Log("功能码不正确", LogManage.LogLevel.error);
                throw new InvalidOperationException("功能码不正确");
            }
            //异常响应
            if ((frame[1] & 0x80) != 0)
            {
                if(frame.Length !=5)
                {
                    LogManage.Log("异常响应帧长度不为5", LogManage.LogLevel.error);
                    throw new InvalidOperationException("异常响应帧长度小于5");
                }
                LogManage.Log("接收到异常响应", LogManage.LogLevel.error);
                return new ModbusFrame(true, frame[2], Array.Empty<ushort>());
            }
            if(frame.Length != 5 + frame[2])
            {
                LogManage.Log("帧长度不正确", LogManage.LogLevel.error);
                throw new InvalidOperationException("帧长度不正确");
            }

            // ========== 功能码分流 ==========
            // 同一个 frame[2]，含义随功能码变：
            //   03/04 → 字节数 2N（每寄存器 2 字节）
            //   01/02 → 字节数 ceil(N/8)（位打包，一字节 8 个线圈）
            // 所以不能只写一套拆法，必须先看功能码。
            byte func = (byte)(frame[1] & 0x7F);

            if (func == 0x01 || func == 0x02)
            {
                int byteCount = frame[2];                  // 字节数，不是线圈个数
                bool[] coils = new bool[byteCount * 8];   // 拆出来的位数一定是 8 的整数倍

                for (int i = 0; i < coils.Length; i++)
                {
                    // 第 i 个线圈 = 第 i/8 个数据字节的第 i%8 位（LSB 优先，和组帧时的写法对称）
                    coils[i] = (frame[3 + i / 8] & (1 << (i % 8))) != 0;
                }

                return new ModbusFrame(false, 0, Array.Empty<ushort>(), coils);
            }

            // 以下是 03/04：每寄存器 2 字节、大端
            int count = frame[2] / 2;                 // 字节数 / 2 = 寄存器个数
            ushort[] regs = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                int p = 3 + i * 2;                    // 数据从 frame[3] 开始，每个 2 字节
                regs[i] = (ushort)((frame[p] << 8) | frame[p + 1]);   // 大端：高字节在前
            }
            return new ModbusFrame(false, 0, regs);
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
