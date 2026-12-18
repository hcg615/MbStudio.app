using MbStudio.core.Interface;
using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Service
{
    public class ModbusRtuCodec : IModbusFrameCodec
    {
        
        public int HeadLength => 2;

        //读取
        public byte[] BuildReadHoldingRegisters(byte slaveId, byte functionCode, ushort startAddress, ushort quantity)
        {
            byte[] frame = new byte[8];
            frame[0] = slaveId;
            frame[1] = functionCode;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xff);
            frame[4] = (byte)(quantity >> 8);
            frame[5] = (byte)(quantity & 0xff);
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length-2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }
        //写入多个线圈状态
        public byte[] BuildWriteMultipleCoilsRequest(byte slaveId, ushort startAddress, bool[] values)
        {
            if (values.Length < 1 || values.Length > 1968) //1968/8= 246。8位最多(0~255)个字节 还有9个是其他
            {
                //因为字节数是1个字节，而一个字节有8位，一个线圈状态占1位，1个帧最多255个字节，9个是其他字节。
                //所以最多有246个字节放线圈，也就是最多246x8=1968个线圈状态
                LogManage.Log("0x0F 单次最多写 1968 个线圈", LogManage.LogLevel.error);
                throw new ArgumentOutOfRangeException(nameof(values), "0x0F 单次最多写 1968 个线圈");
            }
            int byteCount = (values.Length + 7) / 8; //向上取整,打包的字节数
            byte[] frame = new byte[9 + byteCount]; //9:从站地址+功能码+2个字节起始地址+2个字节线圈数量+1个字节字节数+CRC
            frame[0] = slaveId;
            frame[1] = 0x0f;
            frame[2] = (byte)(startAddress >> 8);   //拿到地址前8位
            frame[3] = (byte)(startAddress & 0xff); //因为地址是ushort(16位)所以0xff前8位全为0
            frame[4] = (byte)(values.Length >> 8);
            frame[5] = (byte)(values.Length & 0xff);
            frame[6] = (byte)byteCount; //字节数
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i])//不为0时进入
                    frame[7 + i/8] |= (byte)(1 << (i % 8)); //1<<(i%8) 表示第i个线圈在第几个字节
                //1 << 0 = 00000001 = 0x01
                //1 << 1 = 00000010 = 0x02
                //1 << 2 = 00000100 = 0x04
                //1 << 3 = 00001000 = 0x08
                //1 << 4 = 00010000 = 0x10
                //1 << 5 = 00100000 = 0x20
                //1 << 6 = 01000000 = 0x40
                //1 << 7 = 10000000 = 0x80
            }
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[frame.Length - 2] = (byte)(crc & 0xff);
            frame[frame.Length - 1] = (byte)(crc >> 8);
            return frame;
        }
        //向保持型寄存器中写入多个
        public byte[] BuildWriteMultipleRequest(byte slaveId, ushort startAddress, ushort[] value)
        {
            //从站编号+功能码+起始地址(2)+寄存器数量(2)+字节数+校验位(2)=9,所以有最多255-9=246个字节放数据
            if (value.Length < 1 || value.Length > 123) //ushort是16位,所以最多有123个寄存器放数据,每个寄存器2字节
            {
                LogManage.Log("0x10 单次最多写 123 个寄存器", LogManage.LogLevel.error);
                throw new ArgumentOutOfRangeException(nameof(value), "0x10 单次最多写 123 个寄存器");
            }
            byte[] frame = new byte[9+value.Length*2];
            frame[0] = slaveId;
            frame[1] = 0x10;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xff);
            frame[4] = (byte)(value.Length >> 8);//寄存器数量
            frame[5] = (byte)(value.Length & 0xff);
            frame[6] = (byte)(value.Length * 2); //字节数
            for(int i = 0;i < value.Length; i++)
            {
                frame[7 + i * 2] = (byte)(value[i] >> 8);
                frame[8 + i * 2] = (byte)(value[i] & 0xff);
            }
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[frame.Length - 2] = (byte)(crc & 0xff);
            frame[frame.Length - 1] = (byte)(crc >> 8);
            return frame;
        }
        //写入单个线圈
        public byte[] BuildWriteSingleCoilsRequest(byte slaveId, ushort startAddress, bool isOn)
        {
            byte[] frame = new byte[8];
            frame[0] = slaveId;                 
            frame[1] = 0x05;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xff);
            frame[4] = isOn? (byte)0xff : (byte)0x00;
            frame[5] = 0x00;
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }

        //向保持型寄存器中写入单个
        public byte[] BuildWriteSingleRequest(byte slaveId, ushort startAddress, ushort value)
        {
            byte[] frame = new byte[8];
            frame[0] = slaveId;
            frame[1] = 0x06;
            frame[2] = (byte)(startAddress >> 8);
            frame[3] = (byte)(startAddress & 0xff);
            frame[4] = (byte)(value >> 8);
            frame[5] = (byte)(value & 0xff);
            Span<byte> frameSpan = frame.AsSpan(0, frame.Length - 2);
            ushort crc = GetCrc.Compute(frameSpan);
            frame[6] = (byte)(crc & 0xff);
            frame[7] = (byte)(crc >> 8);
            return frame;
        }

        public int GetTotalLength(ReadOnlySpan<byte> head, ushort quantity)
        {
            if ((head[1] & 0x80) != 0) return 5;
            byte functionCode = (byte)(head[1] & 0x7f);
            return functionCode switch
            {
                0x01 or 0x02 => 5 + (quantity + 7) / 8,
                0x03 or 0x04 => 5 + quantity * 2,
                0x05 or 0x06 or 0x0F or 0x10 => 8,
                _ => throw new ArgumentOutOfRangeException(nameof(functionCode), $"不认识的功能码 0x{functionCode:X2}")
            };
        }

        public ModbusFrame Parse(byte[] frame, byte slaveId, byte functionCode)
        {
            //先判断帧长度是否足够
            if (frame.Length < 5)
            {
                LogManage.Log("Modbus RTU 帧长度不足", LogManage.LogLevel.error);
                // 用 InvalidDataException 而不是 ArgumentException：半帧是可以重试的，
                // IsRetryable 的白名单里只有 Timeout / IO / InvalidData 三类。
                throw new InvalidDataException("Modbus RTU 帧长度不足");
            }
            //校验crc
            ushort expect = GetCrc.Compute(frame.AsSpan(0, frame.Length - 2));
            ushort frameCrc = (ushort)(frame[frame.Length - 2] | frame[frame.Length - 1] << 8);
            //或者用BitConverter.ToUInt16(frame, frame.Length - 2) 也可以
            //ushort frameCrc2 = BitConverter.ToUInt16(frame,frame.Length - 2);
            if(expect != frameCrc)
            {
                LogManage.Log("Modbus RTU CRC 校验失败", LogManage.LogLevel.error);
                throw new InvalidDataException("Modbus RTU CRC 校验失败");
            }
            if(frame[0] != slaveId) throw new InvalidDataException("从站地址不匹配");
            if ((frame[1] & 0x7f) != functionCode) throw new InvalidDataException("功能码不匹配");
            if ((frame[1] & 0x80) != 0)
            {
                if(frame.Length !=5 ) throw new InvalidDataException("异常帧长度不正确");
                return new ModbusFrame(true, frame[2], Array.Empty<ushort>());
            }
            if (5 + frame[2] != frame.Length) throw new InvalidDataException("数据长度不正确");
            //分流01/02
            byte func = (byte)(frame[1] & 0x7f);
            if(func == 1 || func == 2)
            {
                //收到字节数
                int byteCount = frame[2];
                ReadOnlySpan<byte> dataSpan = frame.AsSpan(3, byteCount);
                BitArray bitArray = new BitArray(dataSpan.ToArray());
                //线圈按位
                bool[] coils = new bool[byteCount * 8];
                for(int i = 0; i < coils.Length; i++)
                {   
                    // 第 i 个线圈 = 第 i / 8 个数据字节的第 i% 8 位（LSB 优先，和组帧时的写法对称）
                    // coils[i] = (frame[3 + i / 8] & (1 << (i % 8))) != 0;
                    coils[i] = bitArray[i];
                }
                return new ModbusFrame(false, 0,Array.Empty<ushort>(), coils);
            }
            int count = frame[2] / 2;//寄存器数量
            ushort[] regs = new ushort[count];
            for(int i = 0; i < count; i++)
            {
                regs[i] = (ushort)(frame[3+i*2] << 8 | frame[3+i*2+1]);
            }
            return new ModbusFrame(false, 0, regs);
        }

        public void ValidateWriteResponse(byte[] response, byte slaveId, byte functionCode)
        {
            if(response.Length <5)
                throw new InvalidDataException($"写应答长度不够：{response.Length}.");
            //校验CRC
            ushort expect = GetCrc.Compute(response.AsSpan(0, response.Length - 2));
            ushort actual = (ushort)(response[response.Length - 2] | response[response.Length - 1] << 8);
            if (expect != actual)
                throw new InvalidDataException($"写类应答 CRC 错：算 0x{expect:X4}，帧里 0x{actual:X4}");
            if (response[0] != slaveId)
                throw new InvalidDataException($"写类应答从站不对：要 {slaveId}，回 {response[0]}");
            if ((response[1] & 0x7f) != functionCode)
                throw new InvalidDataException($"写类应答功能码不对：要 {functionCode}，回 {response[1]}");
            if ((response[1] & 0x80)!=0)
                throw new ModbusSlaveException(slaveId, functionCode,response[2]);
            if(response.Length != 8)
                throw new InvalidDataException($"写类应答长度不对：要 8，回 {response.Length}");

        }
    }
}
